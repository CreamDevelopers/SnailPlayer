using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using SnailPlayer.Core;
using SnailPlayer.Core.Lyrics;
using SnailPlayer.Core.Playback;
using SnailPlayer.Core.Theme;
using SnailPlayer.Interop;
using Windows.Foundation;
using Windows.UI;

namespace SnailPlayer.App.Stage;

/// <summary>
/// Everything behind the controls, drawn on its own thread at the screen's rate: the video or the rainy window, the
/// cover, the lyrics, and the hill of the song's loudness that the snail climbs (the seek bar). The UI thread only
/// hands over what to show; <see cref="_lock"/> guards that.
/// </summary>
public sealed partial class Scene : UserControl
{
    private readonly CanvasAnimatedControl _canvas = new() { ClearColor = Color.FromArgb(255, 0x23, 0x26, 0x2D), IsFixedTimeStep = false };
    private readonly Lock _lock = new();
    private readonly PlaybackService _pb;
    private readonly AppSettings _settings;

    // ---- handed over by the UI thread
    private NowPlaying? _np;
    private string? _artPath;
    private bool _artChanged;
    private VideoLayer? _video;
    private Palette _palette = Palette.Default;
    private float[]? _wave;
    private float _chromeTarget = 1;
    private double? _hover;
    private (double? A, double? B) _repeat;
    private bool _lyricsChanged, _clean;
    private TaskCompletionSource<CanvasRenderTarget>? _card;

    // ---- the scene's thread
    private readonly MusicClock _clock = new();
    private readonly Rain _rain = new();
    private readonly float[] _bins = new float[24];
    private CanvasBitmap? _art, _oldBack, _back, _lens;
    private float _backFade = 1, _chrome = 1, _hide = 1, _pulse, _energy, _cardLife, _waveGrow, _cleanFade, _presence;
    private Vector3 _accent = Rgb3(Palette.Default.Accent), _glow = Rgb3(Palette.Default.Glow), _ground = Rgb3(Palette.Default.Background);
    private double _time, _lastPos;
    private CanvasTextLayout[] _lines = [];
    private float[] _lineY = [], _emph = [];
    private float _linesHeight, _scroll, _scrollV, _linesFor;
    private readonly List<(Rect Box, TimeSpan At)> _hits = [];
    private readonly List<Mote> _motes = [];
    private readonly Random _rng = new();

    private struct Mote
    {
        public Vector2 P, V;
        public float Life, Max, R;
    }

    public Scene(PlaybackService pb, AppSettings settings)
    {
        _pb = pb;
        _settings = settings;
        Content = _canvas;
        _canvas.CreateResources += (_, _) => DropDeviceResources();
        _canvas.Draw += OnDraw;
    }

    /// <summary>Something went wrong while drawing (the scene's thread).</summary>
    public event Action<Exception>? Failed;
    /// <summary>The colours of the video now (any thread).</summary>
    public event Action<Palette>? VideoColors;

    public bool HasVideo
    {
        get { lock (_lock) return _video is not null; }
    }

    // ================================================================ UI thread

    public void Show(NowPlaying? np, string? artPath)
    {
        // The same song told again (its cover or lyrics were found): keep the video running.
        VideoLayer? video = null, old = null;
        var same = false;
        lock (_lock) same = _np is not null && np is not null && _np.Track.Path == np.Track.Path;
        if (!same && np is not null && Core.Library.MetadataReader.VideoOf(np.Track.Path, np.Kt3?.Video) is { } v)
        {
            video = VideoLayer.Open(v);
            if (video is not null) video.ColorsRead = p => VideoColors?.Invoke(p);
        }
        lock (_lock)
        {
            _artChanged |= artPath != _artPath;
            _artPath = artPath;
            _np = np;
            _lyricsChanged = true;
            if (same) return;
            old = _video;
            _video = video;
            _wave = null;
            _waveGrow = 0;
            _cardLife = 7;
        }
        old?.Dispose();
    }

    public void SetPalette(Palette p) { lock (_lock) _palette = p; }
    public void SetWave(string path, float[] wave) { lock (_lock) if (_np?.Track.Path == path) _wave = wave; }
    /// <summary>The controls are shown (1) or resting (0): the hill makes room for them.</summary>
    public void SetChrome(bool shown) { lock (_lock) _chromeTarget = shown ? 1 : 0; }
    /// <summary>Room taken by the drawer on the right.</summary>
    public void SetInset(double width) { lock (_lock) _insetTarget = (float)width; }
    public void SetHover(double? seconds) { lock (_lock) _hover = seconds; }
    public void SetRepeat(double? a, double? b) { lock (_lock) _repeat = (a, b); }
    /// <summary>Only the picture: no lyrics, no hill, no cover.</summary>
    public void SetClean(bool on) { lock (_lock) _clean = on; }

    public TimeSpan? LyricAt(Point p)
    {
        lock (_lock)
            foreach (var (box, at) in _hits)
                if (box.Contains(p)) return at;
        return null;
    }

    /// <summary>A picture to keep: this moment's lyric over the scene, 1080 x 1350.</summary>
    public Task<CanvasRenderTarget> TakeCardAsync()
    {
        var t = new TaskCompletionSource<CanvasRenderTarget>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) _card = t;
        return t.Task;
    }

    public void Sleep(bool on) => _canvas.Paused = on;

    public void Close()
    {
        _canvas.Paused = true;
        lock (_lock)
        {
            _video?.Dispose();
            _video = null;
            _np = null;
        }
        _canvas.RemoveFromVisualTree();
    }

    // ================================================================ the scene's thread

    private void DropDeviceResources()
    {
        lock (_lock)
        {
            ForgetText(true);
            _line = _body = null;
            _art = _oldBack = _back = _lens = null;
            _lines = [];
            _artChanged = _lyricsChanged = true;
        }
    }

    private void OnDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs e)
    {
        try
        {
            lock (_lock) Draw(e.DrawingSession, sender.Size.ToVector2(), (float)Math.Clamp(e.Timing.ElapsedTime.TotalSeconds, 0, 0.1));
        }
        catch (ObjectDisposedException)
        {
            // the player is closing
        }
        catch (Exception x) when (!sender.Device.IsDeviceLost(x.HResult))
        {
            Failed?.Invoke(x);
        }
    }

    private void Draw(CanvasDrawingSession ds, Vector2 size, float dt)
    {
        if (size.X < 10 || size.Y < 10) return;
        _time += dt;
        ForgetText(false);
        var playing = _pb.State == PlaybackState.Playing;
        var pos = _clock.Now(_pb.Position.TotalSeconds, Stopwatch.GetTimestamp(), _pb.Speed);
        Follow(dt, playing, pos);
        if (_artChanged) LoadArt(ds);

        var mini = size.Y < 330;
        var hasVideo = _video is not null;
        DrawBackdrop(ds, size, dt, pos, hasVideo);
        DrawMotes(ds, size, dt);
        var seen = 1 - _cleanFade;
        _hits.Clear();
        _inset += (_insetTarget - _inset) * (1 - MathF.Exp(-dt * 11));
        // The words and the hill step aside for the drawer. Words are laid out once, for where it will end up.
        if (Math.Abs(_insetTarget - _inset) < 0.5f) _inset = _insetTarget;
        _laidX = Math.Max(200, size.X - _insetTarget);
        size.X -= _inset;
        if (_np is { } np && seen > 0.01f)
        {
            using (ds.CreateLayer(seen))
            {
                var ground = size.Y - Mix(30, mini ? 62 : 112, _chrome);
                if (mini) DrawMini(ds, size, np, pos, ground);
                else if (hasVideo) DrawOverVideo(ds, size, np, pos, ground);
                else
                {
                    var before = ds.Transform;
                    ds.Transform = Matrix3x2.CreateScale(size.X / _laidX, new Vector2(0, ground / 2)) * before;
                    DrawStill(ds, new(_laidX, size.Y), np, pos, ground, dt);
                    ds.Transform = before;
                }
                DrawHill(ds, size, np, pos, ground, dt, playing, mini);
            }
        }
        _lastPos = pos;

        if (_card is { } card)
        {
            _card = null;
            try { card.SetResult(MakeCard(ds, pos)); }
            catch (Exception x) { card.SetException(x); }
        }
    }

    private void Follow(float dt, bool playing, double pos)
    {
        float Ease(float speed) => 1 - MathF.Exp(-dt * speed);
        _chrome += (_chromeTarget - _chrome) * Ease(9);
        _cleanFade += ((_clean ? 1 : 0) - _cleanFade) * Ease(7);
        _hide += ((playing ? 0 : 1) - _hide) * Ease(playing ? 5 : 8);
        _presence += ((_np is null ? 0 : 1) - _presence) * Ease(2);
        if (playing) _cardLife = Math.Max(0, _cardLife - dt);
        _accent = Vector3.Lerp(_accent, Rgb3(_palette.Accent), Ease(1.6f));
        _glow = Vector3.Lerp(_glow, Rgb3(_palette.Glow), Ease(1.6f));
        _ground = Vector3.Lerp(_ground, Rgb3(_palette.Background), Ease(1.6f));

        float beat = 0, energy = 0;
        if (playing && _np is { } np)
        {
            _pb.Engine.GetSpectrum(_bins);
            float low = 0, all = 0;
            for (var i = 0; i < _bins.Length; i++)
            {
                all += _bins[i];
                if (i < 7) low += _bins[i];
            }
            energy = Math.Clamp(all / _bins.Length * 1.5f, 0, 1);
            var at = TimeSpan.FromSeconds(pos);
            if (np.Timing.HasTempo)
            {
                var b = np.Timing.BeatAt(at);
                beat = MathF.Pow(1 - (float)b.Phase, 3) * (b.IsDownbeat ? 1 : 0.6f);
                if (np.Timing.ChorusAt(at) is not null) energy = Math.Min(1, energy + 0.25f);
            }
            else beat = Math.Clamp((low / 7 - 0.35f) * 1.6f, 0, 1);
            if (pos > _lastPos && pos - _lastPos < 1)
                foreach (var _ in np.Timing.SparksBetween(TimeSpan.FromSeconds(_lastPos), at)) _sparkle = 1;
        }
        _pulse += (beat - _pulse) * Ease(beat > _pulse ? 30 : 6);
        _energy += (energy - _energy) * Ease(3);
    }

    private CanvasGeometry? _line, _body;
    private (Vector2, float, float, float, float[]?, bool) _shape;
    private float _sparkle, _spin, _inset, _insetTarget, _laidX;

    private float Intensity => (float)_settings.EffectIntensity;

    // ---------------------------------------------------------------- backdrop

    private void LoadArt(ICanvasResourceCreator device)
    {
        _artChanged = false;
        _oldBack = _back;
        _backFade = 0;
        _art = _back = _lens = null;
        if (_artPath is null) return;
        try
        {
            _art = CanvasBitmap.LoadAsync(device, _artPath).AsTask().GetAwaiter().GetResult();
            _back = Blurred(device, _art, 26);
            _lens = Blurred(device, _art, 3);
        }
        catch (Exception x) when (x is IOException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException)
        {
            _art = null;  // a picture Windows cannot read: the plain backdrop
        }
    }

    private static CanvasRenderTarget Blurred(ICanvasResourceCreator device, CanvasBitmap art, float blur)
    {
        var t = new CanvasRenderTarget(device, 480, 270, 96);
        using var ds = t.CreateDrawingSession();
        using var small = new CanvasRenderTarget(device, 480, 270, 96);
        using (var d2 = small.CreateDrawingSession()) Cover(d2, art, new Rect(0, 0, 480, 270), 1);
        using var fx = new GaussianBlurEffect { Source = small, BlurAmount = blur, BorderMode = EffectBorderMode.Hard };
        using var sat = new SaturationEffect { Source = fx, Saturation = 1.25f };
        ds.DrawImage(sat);
        return t;
    }

    /// <summary>Fills the box with the picture, cropped, never stretched.</summary>
    private static void Cover(CanvasDrawingSession ds, CanvasBitmap b, Rect box, float opacity)
    {
        double w = b.Size.Width, h = b.Size.Height, s = Math.Max(box.Width / w, box.Height / h);
        double sw = box.Width / s, sh = box.Height / s;
        ds.DrawImage(b, box, new Rect((w - sw) / 2, (h - sh) / 2, sw, sh), opacity, CanvasImageInterpolation.Linear);
    }

    private void DrawBackdrop(CanvasDrawingSession ds, Vector2 size, float dt, double pos, bool hasVideo)
    {
        var full = new Rect(0, 0, size.X, size.Y);
        ds.FillRectangle(full, C(_ground, 1));
        _backFade = Math.Min(1, _backFade + dt / 1.4f);
        if (hasVideo && _video!.Picture(ds, pos + 1 / 60.0) is { } picture)
        {
            Cover(ds, picture, full, 1);
            var dim = (float)_settings.VideoDim * (1 - _cleanFade);
            if (dim > 0.01f) ds.FillRectangle(full, A(Colors.Black, dim));
            // room for the words and the hill
            Shade(ds, new Rect(0, size.Y * 0.5, size.X, size.Y * 0.5), 0, 0.72f * (1 - _cleanFade) * (0.55f + 0.45f * Math.Max(_chrome, Math.Min(1, _cardLife))));
            return;
        }
        if (_np is null)
        {
            // nothing yet: the snail itself, large
            var tall = Math.Min(size.Y * 0.84f, size.X * 0.43f);
            Snail.Draw(ds, new(size.X - tall * 0.86f, size.Y + tall * 0.02f), tall, 0, C(_accent, 1), new(0, MathF.Sin((float)_time * 0.9f) * 0.6f, 0, (float)_time * 0.5f));
            return;
        }
        // The cover, out of focus, drifting slowly behind the glass.
        var t = (float)_time;
        var grow = 1.12f + 0.03f * MathF.Sin(t * 0.07f) + 0.02f * _pulse * Intensity;
        float w = size.X * grow, h = size.Y * grow;
        var box = new Rect((size.X - w) / 2 + MathF.Sin(t * 0.05f) * size.X * 0.02f, (size.Y - h) / 2 + MathF.Cos(t * 0.043f) * size.Y * 0.02f, w, h);
        if (_oldBack is not null && _backFade < 1) Cover(ds, _oldBack, box, 1);
        if (_back is not null) Cover(ds, _back, box, _backFade);
        ds.FillRectangle(full, A(Colors.Black, _back is null ? 0 : 0.36f));
        if (_settings.Rain && _lens is not null)
        {
            _rain.Step(size, dt, _energy);
            _rain.Draw(ds, _lens, 0.85f * _backFade);
        }
        Shade(ds, new Rect(0, size.Y * 0.62, size.X, size.Y * 0.38), 0, 0.45f * (1 - _cleanFade));
    }

    private static void Shade(CanvasDrawingSession ds, Rect r, float from, float to)
    {
        using var b = new CanvasLinearGradientBrush(ds, A(Colors.Black, from), A(Colors.Black, to))
        {
            StartPoint = new((float)r.X, (float)r.Y), EndPoint = new((float)r.X, (float)r.Bottom),
        };
        ds.FillRectangle(r, b);
    }

    /// <summary>A KT3 spark sends up a swarm of sparks.</summary>
    private void DrawMotes(CanvasDrawingSession ds, Vector2 size, float dt)
    {
        if (_sparkle > 0)
        {
            _sparkle = 0;
            for (var i = 0; i < 26 * Intensity; i++) Add(3);
        }
        void Add(float speed)
        {
            var life = 3 + (float)_rng.NextDouble() * 5;
            _motes.Add(new Mote
            {
                P = new((float)_rng.NextDouble() * size.X, size.Y * (0.7f + 0.3f * (float)_rng.NextDouble())),
                V = new(((float)_rng.NextDouble() - 0.5f) * 20 * speed, -(12 + (float)_rng.NextDouble() * 26) * speed), Life = life, Max = life,
                R = 1.2f + (float)_rng.NextDouble() * 2.2f,
            });
        }
        for (var i = _motes.Count - 1; i >= 0; i--)
        {
            var m = _motes[i];
            m.Life -= dt;
            if (m.Life <= 0)
            {
                _motes.RemoveAt(i);
                continue;
            }
            m.V.X += MathF.Sin((float)_time * 1.3f + i) * 8 * dt;
            m.P += m.V * dt;
            _motes[i] = m;
            var a = MathF.Sin(MathF.PI * m.Life / m.Max) * (0.55f + 0.3f * _pulse) * (1 - _cleanFade * 0.5f);
            ds.FillCircle(m.P, m.R, C(_glow, a));
        }
    }

    // ---------------------------------------------------------------- words

    private static readonly string Face = FindFace();

    /// <summary>The bundled Noto Sans JP by its place on disk; Windows' own gothic if it cannot be read there.</summary>
    private static string FindFace()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "NotoSansJP.ttf");
        foreach (var name in new[] { file + "#Noto Sans JP", new Uri(file).AbsoluteUri + "#Noto Sans JP", "Assets/Fonts/NotoSansJP.ttf#Noto Sans JP" })
        {
            try
            {
                using var f = new CanvasTextFormat { FontFamily = name };
                using var t = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), "あ", f, 100, 100);
                return name;
            }
            catch (Exception e) when (e is ArgumentException or IOException or System.Runtime.InteropServices.COMException)
            {
            }
        }
        App.Log("Noto Sans JP could not be loaded for the scene");
        return "Yu Gothic UI";
    }

    private sealed class Laid(CanvasTextLayout text)
    {
        public readonly CanvasTextLayout Text = text;
        public CanvasRenderTarget? Shadow;
        public double Used;
    }

    private readonly Dictionary<(string, float, float, bool, int, CanvasHorizontalAlignment), Laid> _laid = [];
    private readonly Dictionary<CanvasTextLayout, Laid> _laidBy = [];

    /// <summary>Words laid out once and kept while they are on screen; not to be disposed by the caller.</summary>
    private CanvasTextLayout Text(ICanvasResourceCreator d, string s, float size, float width, bool bold = true, int lines = 2,
        CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left)
    {
        var key = (s, size, width, bold, lines, align);
        if (!_laid.TryGetValue(key, out var l))
        {
            _laid[key] = l = new Laid(NewText(d, s, size, width, bold, lines, align));
            _laidBy[l.Text] = l;
        }
        l.Used = _time;
        return l.Text;
    }

    /// <summary>Between two frames: words not shown for a second, or all of them.</summary>
    private void ForgetText(bool all)
    {
        if (!all && _laid.Count < 24) return;
        foreach (var (key, l) in _laid.Where(l => all || _time - l.Value.Used > 1).ToList())
        {
            _laid.Remove(key);
            _laidBy.Remove(l.Text);
            l.Text.Dispose();
            l.Shadow?.Dispose();
        }
    }

    private readonly Dictionary<(float, bool, int, CanvasHorizontalAlignment), CanvasTextFormat> _formats = [];

    private CanvasTextLayout NewText(ICanvasResourceCreator d, string s, float size, float width, bool bold = true, int lines = 2,
        CanvasHorizontalAlignment align = CanvasHorizontalAlignment.Left)
    {
        // kept: opening the font file for each one takes longer than a frame
        var kind = (size, bold, lines, align);
        if (_formats.Count > 200) _formats.Clear();
        if (!_formats.TryGetValue(kind, out var f)) _formats[kind] = f = new CanvasTextFormat
        {
            FontFamily = Face, FontSize = size, FontWeight = bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium,
            WordWrapping = lines == 1 ? CanvasWordWrapping.NoWrap : CanvasWordWrapping.EmergencyBreak, HorizontalAlignment = align,
            TrimmingGranularity = CanvasTextTrimmingGranularity.Character, TrimmingSign = CanvasTrimmingSign.Ellipsis,
            LineSpacing = size * 1.42f, LineSpacingBaseline = size * 1.1f,
        };
        return new CanvasTextLayout(d, s, f, Math.Max(20, width), size * 1.42f * lines + 1);
    }

    private static string Byline(Track t) =>
        string.Join("  ·  ", new[] { t.DisplayArtist, t.Album }.Where(s => !string.IsNullOrWhiteSpace(s) && s != "Unknown artist"));

    private void DrawStill(CanvasDrawingSession ds, Vector2 size, NowPlaying np, double pos, float ground, float dt)
    {
        var room = ground - 60 - 50;
        var words = !np.Lyrics.IsEmpty;
        var beside = words && size.X > 760;
        var margin = Math.Clamp(size.X * 0.065f, 32, 110);
        var side = Math.Min((size.Y - 112 - 110) * 0.62f, size.X * (beside ? 0.29f : 0.6f));
        side = Math.Clamp(side, 90, 460);
        if (!words || beside)
        {
            var column = beside ? side : Math.Min(size.X - 2 * margin, 760);
            var x = beside ? margin : (size.X - side) / 2;
            var title = Text(ds, np.Track.DisplayTitle, Math.Clamp(side * 0.088f, 19, 34), column, align: beside ? CanvasHorizontalAlignment.Left : CanvasHorizontalAlignment.Center);
            var by = Text(ds, Byline(np.Track), 14, column, false, 1, beside ? CanvasHorizontalAlignment.Left : CanvasHorizontalAlignment.Center);
            var th = (float)title.LayoutBounds.Height;
            var y = 50 + (room - (side + 26 + th + 26)) / 2;
            DrawCover(ds, new Vector2(x, y), side);
            var tx = beside ? x : (size.X - column) / 2;
            ds.DrawTextLayout(title, tx, y + side + 24, Colors.White);
            ds.DrawTextLayout(by, tx, y + side + 28 + th, A(Colors.White, 0.66f));
        }
        if (words)
        {
            var left = beside ? margin + side + Math.Clamp(size.X * 0.06f, 40, 110) : margin;
            DrawLyrics(ds, np, pos, new Rect(left, 48, Math.Max(100, size.X - left - margin), ground - 48 - 40), dt);
        }
    }

    private void DrawCover(CanvasDrawingSession ds, Vector2 at, float side)
    {
        const float r = 3;
        var lift = 1 + 0.008f * _pulse * Intensity;
        var before = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(lift, at + new Vector2(side / 2)) * before;
        for (var i = 5; i > 0; i--)
            ds.FillRoundedRectangle(at.X - i * 3, at.Y - i * 3 + 14, side + i * 6, side + i * 6, r + i * 4, r + i * 4, A(Colors.Black, 0.055f));
        if (_art is { } art)
        {
            using var clip = CanvasGeometry.CreateRoundedRectangle(ds, at.X, at.Y, side, side, r, r);
            using (ds.CreateLayer(1, clip))
            {
                double w = art.Size.Width, h = art.Size.Height, s = Math.Min(w, h);
                ds.DrawImage(art, new Rect(at.X, at.Y, side, side), new Rect((w - s) / 2, (h - s) / 2, s, s), 1, CanvasImageInterpolation.HighQualityCubic);
            }
        }
        else
        {
            ds.FillRoundedRectangle(at.X, at.Y, side, side, r, r, Color.FromArgb(255, 0x2B, 0x2F, 0x38));
            Snail.Draw(ds, at + new Vector2(side / 2, side * 0.68f), side * 0.42f, 0, C(_accent, 1), new(_hide, 0, 0, _spin));
        }
        ds.DrawRoundedRectangle(at.X + 0.5f, at.Y + 0.5f, side - 1, side - 1, r, r, A(Colors.White, 0.12f), 1);
        ds.Transform = before;
    }

    private void LayLines(ICanvasResourceCreator d, LyricsDocument doc, float width, float fontSize)
    {
        if (!_lyricsChanged && _lines.Length == doc.Primary.Count && Math.Abs(_linesFor - width) < 1) return;
        foreach (var l in _lines) l.Dispose();
        _lyricsChanged = false;
        _linesFor = width;
        _lines = doc.Primary.Select(l => NewText(d, l.Text.Trim().Length == 0 ? "♪" : l.Text.Trim(), fontSize, width, true, 3)).ToArray();
        _lineY = new float[_lines.Length];
        _emph = new float[_lines.Length];
        var y = 0f;
        var gap = fontSize * (doc.Secondary.Count > 0 ? 1.15f : 0.55f);
        for (var i = 0; i < _lines.Length; i++)
        {
            var h = (float)_lines[i].LayoutBounds.Height;
            _lineY[i] = y + h / 2;
            y += h + gap;
        }
        _linesHeight = y;
        _scroll = float.NaN;
    }

    private void DrawLyrics(CanvasDrawingSession ds, NowPlaying np, double pos, Rect box, float dt)
    {
        var doc = np.Lyrics;
        var fontSize = (float)Math.Clamp(box.Width * 0.056, 20, 40);
        LayLines(ds, doc, (float)box.Width, fontSize);
        var at = TimeSpan.FromSeconds(pos);
        var current = doc.IsSynced ? doc.IndexAt(at) : -1;
        var dur = Math.Max(1, np.Track.Duration.TotalSeconds);
        var target = doc.IsSynced ? _lineY[Math.Max(0, current)] : (float)(pos / dur) * _linesHeight;
        if (float.IsNaN(_scroll)) (_scroll, _scrollV) = (target, 0);
        // a soft spring: the lines settle like something with weight
        for (var n = 0; n < 2; n++)
        {
            _scrollV += ((target - _scroll) * 46 - _scrollV * 12.5f) * dt / 2;
            _scroll += _scrollV * dt / 2;
        }
        var mid = (float)(box.Y + box.Height * 0.46);
        using var clip = new CanvasLinearGradientBrush(ds,
        [
            new CanvasGradientStop { Position = 0, Color = A(Colors.White, 0) }, new CanvasGradientStop { Position = 0.18f, Color = Colors.White },
            new CanvasGradientStop { Position = 0.8f, Color = Colors.White }, new CanvasGradientStop { Position = 1, Color = A(Colors.White, 0) },
        ]) { StartPoint = new(0, (float)box.Y), EndPoint = new(0, (float)box.Bottom) };
        using var layer = ds.CreateLayer(clip);
        var before = ds.Transform;
        for (var i = 0; i < _lines.Length; i++)
        {
            var goal = !doc.IsSynced ? 0.75f : i == current ? 1f : 0f;
            _emph[i] += (goal - _emph[i]) * (1 - MathF.Exp(-dt * 8));
            var y = mid + _lineY[i] - _scroll;
            var h = (float)_lines[i].LayoutBounds.Height;
            if (y + h < box.Y || y - h > box.Bottom) continue;
            var e = _emph[i];
            var away = doc.IsSynced ? Math.Abs(i - Math.Max(0, current)) : 0;
            var alpha = Mix(Math.Max(0.13f, 0.5f - 0.075f * away), 1, e);
            var scale = Mix(0.8f, 1, e);
            var x = (float)box.X;
            ds.Transform = Matrix3x2.CreateScale(scale, new Vector2(x, y)) * before;
            var top = new Vector2(x, y - h / 2);
            ds.DrawTextLayout(_lines[i], top, A(Colors.White, alpha));
            ds.Transform = before;
            if (doc.IsSynced) _hits.Add((new Rect(box.X, y - h / 2, box.Width, h), doc.Primary[i].Time));
            if (i == current && doc.SecondaryAt(at) is { } second)
            {
                var l2 = Text(ds, second, fontSize * 0.56f, (float)box.Width, false, 1);
                ds.DrawTextLayout(l2, x, y + h / 2 + 2, C(_glow, 0.9f * e));
            }
        }
    }

    /// <summary>Over a video: the title as a film shows it, then only the line being sung, as a subtitle.</summary>
    private void DrawOverVideo(CanvasDrawingSession ds, Vector2 size, NowPlaying np, double pos, float ground)
    {
        var margin = 44f;
        var show = Math.Max(Math.Clamp(_cardLife, 0, 1), _chrome);
        var bottom = ground - 58;
        if (show > 0.01f)
        {
            var width = _laidX * 0.4f;
            var title = Text(ds, np.Track.DisplayTitle, Math.Clamp(_laidX * 0.024f, 20, 38), width);
            var by = Text(ds, Byline(np.Track), 14, width, false, 1);
            var th = (float)title.LayoutBounds.Height;
            Shadowed(ds, title, new(margin, bottom - 26 - th), Colors.White, show);
            Shadowed(ds, by, new(margin, bottom - 20), A(Colors.White, 0.75f), show);
        }
        if (!_settings.LyricsOnVideo || np.Lyrics.IsEmpty || !np.Lyrics.IsSynced) return;
        var at = TimeSpan.FromSeconds(pos);
        var i = np.Lyrics.IndexAt(at);
        if (i < 0) return;
        var line = np.Lyrics.Primary[i];
        if (line.Text.Trim().Length == 0) return;
        var next = i + 1 < np.Lyrics.Primary.Count ? np.Lyrics.Primary[i + 1].Time.TotalSeconds : line.Time.TotalSeconds + 8;
        var a = (float)Math.Clamp(Math.Min((pos - line.Time.TotalSeconds) / 0.25 + 0.15, (next - pos) / 0.18), 0, 1);
        // while the title is there the words step to the right of it
        var w = _laidX * (_chromeTarget > 0.5f || _cardLife > 1 ? 0.48f : 0.8f);
        var left = size.X * Mix(0.5f, 0.72f, show) - w / 2;
        var t = Text(ds, line.Text.Trim(), Math.Clamp(_laidX * 0.027f, 20, 42), w, true, 2, CanvasHorizontalAlignment.Center);
        var y = bottom - (float)t.LayoutBounds.Height;
        if (np.Lyrics.SecondaryAt(at) is { } second)
        {
            var t2 = Text(ds, second, Math.Clamp(_laidX * 0.016f, 14, 24), w, false, 1, CanvasHorizontalAlignment.Center);
            Shadowed(ds, t2, new(left, bottom - 24), C(_glow, 1), a);
            y -= 28;
        }
        Shadowed(ds, t, new(left, y), Colors.White, a);
    }

    private void Shadowed(CanvasDrawingSession ds, CanvasTextLayout t, Vector2 at, Color c, float opacity)
    {
        var laid = _laidBy[t];
        if (laid.Shadow is null || Math.Abs(laid.Shadow.Dpi - ds.Dpi) > 0.5f)
        {
            laid.Shadow?.Dispose();
            laid.Shadow = new CanvasRenderTarget(ds, (float)t.RequestedSize.Width + 40, (float)t.LayoutBounds.Height + 40, ds.Dpi);
            using var list = new CanvasCommandList(ds);
            using (var g = list.CreateDrawingSession()) g.DrawTextLayout(t, 20, 20, Colors.Black);
            using var blur = new GaussianBlurEffect { Source = list, BlurAmount = 6 };
            using var into = laid.Shadow.CreateDrawingSession();
            into.Clear(Colors.Transparent);
            into.DrawImage(blur);
        }
        ds.DrawImage(laid.Shadow, at.X - 20, at.Y - 20, laid.Shadow.Bounds, opacity * 0.9f);
        ds.DrawTextLayout(t, at, A(c, opacity * c.A / 255f));
    }

    private void DrawMini(CanvasDrawingSession ds, Vector2 size, NowPlaying np, double pos, float ground)
    {
        ds.FillRectangle(0, 0, size.X, size.Y, A(Colors.Black, 0.25f));
        var at = TimeSpan.FromSeconds(pos);
        var i = np.Lyrics.IsSynced ? np.Lyrics.IndexAt(at) : -1;
        var words = i >= 0 ? np.Lyrics.Primary[i].Text.Trim() : "";
        var main = words.Length > 0 ? words : np.Track.DisplayTitle;
        var under = words.Length > 0 ? np.Track.DisplayTitle : Byline(np.Track);
        var t = Text(ds, main, 21, size.X - 40, true, 2, CanvasHorizontalAlignment.Center);
        var u = Text(ds, under, 12, size.X - 40, false, 1, CanvasHorizontalAlignment.Center);
        var h = (float)t.LayoutBounds.Height;
        var y = 30 + Math.Max(0, (ground - 74 - h - 20) / 2);
        Shadowed(ds, t, new(20, y), Colors.White, 1);
        Shadowed(ds, u, new(20, y + h + 2), A(Colors.White, 0.7f), 1);
    }

    // ---------------------------------------------------------------- the hill and the snail

    public const float HillMargin = 44;

    private float HillAt(float u, float amp)
    {
        // resting ground: a slow roll, so there is a hill before the song has been read
        var idle = 0.16f + 0.08f * MathF.Sin(u * 9) + 0.05f * MathF.Sin(u * 23 + 1);
        if (_wave is not { Length: > 1 } w) return idle * amp;
        var f = Math.Clamp(u, 0, 1) * (w.Length - 1);
        var i = (int)f;
        var v = i + 1 < w.Length ? Mix(w[i], w[i + 1], f - i) : w[i];
        return Mix(idle, 0.08f + 0.92f * v, _waveGrow) * amp;
    }

    private void DrawHill(CanvasDrawingSession ds, Vector2 size, NowPlaying np, double pos, float ground, float dt, bool playing, bool mini)
    {
        if (_wave is not null) _waveGrow = Math.Min(1, _waveGrow + dt * 1.2f);
        var ease = _waveGrow * _waveGrow * (3 - 2 * _waveGrow);
        (var keep, _waveGrow) = (_waveGrow, ease);
        var margin = mini ? 20 : HillMargin;
        var width = size.X - 2 * margin;
        var amp = mini ? 14 : Mix(20, 32, _chrome);
        var dur = Math.Max(1, np.Track.Duration.TotalSeconds);
        var u = (float)Math.Clamp(pos / dur, 0, 1);
        var x = margin + u * width;
        var step = Math.Max(3, width / 130);

        CanvasGeometry Ridge(bool closed)
        {
            float from = 0, to = size.X;
            using var p = new CanvasPathBuilder(ds);
            Vector2 At(float px) => new(px, ground - HillAt((px - margin) / width, amp));
            var last = At(from);
            p.BeginFigure(closed ? new Vector2(from, size.Y) : last);
            p.AddLine(last);
            for (var px = from + step; px < to; px += step)
            {
                var next = At(px);
                p.AddQuadraticBezier(last, (last + next) / 2);  // through the middles: no corners
                last = next;
            }
            p.AddLine(At(to));
            if (closed) p.AddLine(to, size.Y);
            p.EndFigure(closed ? CanvasFigureLoop.Closed : CanvasFigureLoop.Open);
            return CanvasGeometry.CreatePath(p);
        }

        // built again only while something moves
        var shape = (size, ground, amp, _waveGrow, _wave, mini);
        if (_line is null || _body is null || shape != _shape)
        {
            _line?.Dispose();
            _body?.Dispose();
            (_line, _body, _shape) = (Ridge(false), Ridge(true), shape);
        }
        var line = _line;
        ds.FillGeometry(_body, A(Colors.Black, 0.22f));
        ds.DrawGeometry(line, A(Colors.White, 0.5f), 1.4f);

        // A-B repeat, KT3 loops and the chorus, marked on the ground
        void Mark(double from, double to, Color c)
        {
            float a = margin + (float)(from / dur) * width, z = margin + (float)(Math.Min(to, dur) / dur) * width;
            ds.FillRoundedRectangle(a, ground + 9, Math.Max(3, z - a), 2.5f, 1.2f, 1.2f, c);
        }
        if (_chrome > 0.05f)
        {
            foreach (var c in np.Timing.Chorus) Mark(c.Start.TotalSeconds, c.End.TotalSeconds, C(_glow, 0.45f * _chrome));
            if (_repeat.A is { } ra) Mark(ra, _repeat.B ?? ra, A(Colors.White, 0.95f * _chrome));
        }

        if (x - margin > 1)
        {
            // the trail it leaves
            using var played = ds.CreateLayer(1, new Rect(margin, 0, x - margin, size.Y));
            ds.DrawGeometry(line, C(_glow, 1), 3.2f);
        }

        // the snail, on the slope
        var snail = mini ? 24f : Mix(32, 40, _chrome);
        var d = snail * 0.45f;
        float ha = HillAt((x - d - margin) / width, amp), hb = HillAt((x + d - margin) / width, amp);
        var angle = Math.Clamp(-MathF.Atan2(hb - ha, 2 * d), -0.6f, 0.6f);
        var foot = new Vector2(x, ground - Math.Max(HillAt(u, amp), (ha + hb) / 2) - 1);
        var crawl = playing ? MathF.Sin((float)_time * 4.2f) : 0;
        if (playing) _spin += dt * 3.49f * (float)_pb.Speed;  // 33 1/3 rpm
        Snail.Draw(ds, foot, snail, angle, C(_accent, 1), new(_hide, crawl, -5 * _pulse, _spin));

        if (!mini)
        {
            var left = Text(ds, Clock(pos), 12, 80, false, 1);
            var right = Text(ds, Clock(dur), 12, 80, false, 1, CanvasHorizontalAlignment.Right);
            ds.DrawTextLayout(left, margin, ground + 14, A(Colors.White, 0.72f * _chrome));
            ds.DrawTextLayout(right, margin + width - 80, ground + 14, A(Colors.White, 0.72f * _chrome));
        }
        if (_hover is { } hover)
        {
            var hx = margin + (float)Math.Clamp(hover / dur, 0, 1) * width;
            var hy = ground - HillAt((hx - margin) / width, amp);
            ds.FillCircle(hx, hy, 4, Colors.White);
            var t = Text(ds, Clock(hover), 12, 60, true, 1, CanvasHorizontalAlignment.Center);
            ds.FillRoundedRectangle(hx - 24, hy - 62, 48, 22, 11, 11, A(Colors.Black, 0.6f));
            ds.DrawTextLayout(t, hx - 30, hy - 60, Colors.White);
        }
        _waveGrow = keep;
    }

    private static string Clock(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, s));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    // ---------------------------------------------------------------- the card

    private CanvasRenderTarget MakeCard(ICanvasResourceCreator device, double pos)
    {
        const float W = 1080, H = 1350;
        var target = new CanvasRenderTarget(device, W, H, 96);
        using var ds = target.CreateDrawingSession();
        var full = new Rect(0, 0, W, H);
        ds.FillRectangle(full, C(_ground, 1));
        if (_video?.Picture(device, pos) is { } frame) Cover(ds, frame, full, 1);
        else if (_back is not null)
        {
            Cover(ds, _back, full, 1);
            if (_settings.Rain && _lens is not null)
            {
                var rain = new Rain();
                rain.Step(new(W, H), 0.01f, 0);
                rain.Draw(ds, _lens, 0.9f);
            }
        }
        ds.FillRectangle(full, A(Colors.Black, 0.3f));
        Shade(ds, new Rect(0, H * 0.55, W, H * 0.45), 0, 0.7f);
        if (_np is { } np)
        {
            var i = np.Lyrics.IsSynced ? np.Lyrics.IndexAt(TimeSpan.FromSeconds(pos)) : -1;
            var words = i >= 0 ? np.Lyrics.Primary[i].Text.Trim() : "";
            var big = Text(ds, words.Length > 0 ? words : np.Track.DisplayTitle, 74, W - 180, true, 5, CanvasHorizontalAlignment.Center);
            Shadowed(ds, big, new(90, (H - (float)big.LayoutBounds.Height) / 2 - 40), Colors.White, 1);
            if (_art is { } art) Cover(ds, art, new Rect(90, H - 210, 120, 120), 1);
            var x = _art is null ? 90 : 240;
            var title = Text(ds, np.Track.DisplayTitle, 36, W - x - 200, true, 1);
            var by = Text(ds, Byline(np.Track), 25, W - x - 200, false, 1);
            ds.DrawTextLayout(title, x, H - 200, Colors.White);
            ds.DrawTextLayout(by, x, H - 140, A(Colors.White, 0.75f));
        }
        Snail.Draw(ds, new(W - 140, H - 92), 84, 0, C(_accent, 1), new(0, 0, 0, -0.7f));
        return target;
    }

    // ---------------------------------------------------------------- small things

    private static float Mix(float a, float b, float t) => a + (b - a) * t;
    private static Vector3 Rgb3(Rgb c) => new(c.R, c.G, c.B);
    private static Color C(Vector3 c, float a) => Color.FromArgb((byte)(Math.Clamp(a, 0, 1) * 255), (byte)c.X, (byte)c.Y, (byte)c.Z);
    private static Color A(Color c, float a) => Color.FromArgb((byte)(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
}
