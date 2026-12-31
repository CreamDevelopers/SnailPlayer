using SnailPlayer.Core.Kt3;
using SnailPlayer.Core.Library;
using SnailPlayer.Core.Lyrics;
using SnailPlayer.Interop;

namespace SnailPlayer.Core.Playback;

/// <summary>Everything the UI shows about the track that is audible now.</summary>
public sealed record NowPlaying(Track Track, Kt3File? Kt3, Kt3Timing Timing, LyricsDocument Lyrics);

/// <summary>
/// Drives the engine from the queue: gapless preloading of the next track, ReplayGain, KT3 loops,
/// play history. Events are raised on the SynchronizationContext captured at construction (the UI thread).
/// </summary>
public sealed class PlaybackService : IDisposable
{
    private readonly Player _player;
    private readonly LibraryService? _library;
    private readonly AppSettings _settings;
    private readonly SynchronizationContext? _ui;
    private readonly Dictionary<long, Track> _tokens = [];
    private long _nextToken = 1;
    private long _currentToken;
    private long _preloadedToken;
    private int _preloadedIndex = -1;

    /// <summary>Why the chosen output could not be used at startup (shown once by the app), or null.</summary>
    public string? OutputWarning { get; private set; }

    /// <summary>
    /// The chosen device may be busy (another app holds it in exclusive mode) or gone. Fall back to the default
    /// device in shared mode, then to silence, so the player still opens and can switch outputs later.
    /// </summary>
    private Player CreatePlayer(OutputOptions wanted)
    {
        try
        {
            return new Player(wanted);
        }
        catch (EngineException first)
        {
            OutputWarning = "選んだ出力デバイスを開けませんでした（ほかのアプリが使用中かもしれません）: " + first.Message;
        }
        try
        {
            return new Player(new OutputOptions(OutputMode.Shared));
        }
        catch (EngineException)
        {
            OutputWarning = "音声デバイスを開けないため、音を出さずに起動しました。設定から出力デバイスを選び直してください。";
            return new Player(new OutputOptions(OutputMode.Null));
        }
    }

    public PlaybackService(AppSettings settings, LibraryService? library, OutputOptions? output = null)
    {
        _settings = settings;
        _library = library;
        _ui = SynchronizationContext.Current;
        Queue = new PlayQueue { Repeat = settings.Repeat };
        Queue.SetShuffle(settings.Shuffle);
        _player = CreatePlayer(output ?? new OutputOptions(settings.ExclusiveMode ? OutputMode.Exclusive : OutputMode.Shared, settings.OutputDeviceId));
        Volume = settings.Volume;
        _player.Crossfade = TimeSpan.FromMilliseconds(settings.CrossfadeMs);
        ApplyEqualizer();
        _player.TrackStarted += (_, e) => Post(() => OnTrackStarted(e.TrackId));
        _player.NextTrackNeeded += (_, _) => Post(Preload);
        _player.TrackFailed += (_, e) => Post(() => OnFailed(e.TrackId, e.Message));
        _player.StateChanged += (_, s) => Post(() => StateChanged?.Invoke(this, s));
        _player.Looped += (_, _) => Post(() => Looped?.Invoke(this, EventArgs.Empty));
        Queue.Changed += (_, _) => Preload();
    }

    /// <summary>Asked for LRC when a track has no lyrics of its own (extension lyrics providers). May return null.</summary>
    public Func<Track, CancellationToken, Task<string?>>? LyricsProvider { get; set; }

    /// <summary>
    /// Asked once per track that has no cover or no title (e.g. streams): returns the track with what was found
    /// (a new ArtworkKey, names), or null.
    /// </summary>
    public Func<Track, CancellationToken, Task<Track?>>? MetadataProvider { get; set; }

    public PlayQueue Queue { get; }
    public NowPlaying? Current { get; private set; }
    public PlaybackState State => _player.State;
    public Player Engine => _player;

    public event EventHandler<NowPlaying?>? TrackChanged;
    public event EventHandler<PlaybackState>? StateChanged;
    public event EventHandler<string>? Error;
    public event EventHandler? Looped;

    /// <summary>Position of the audible track (zero while another track's data is still playing out).</summary>
    public TimeSpan Position
    {
        get
        {
            var p = _player.Position;
            if (_currentToken == 0) return _resumeAt;
            return p.TrackId == _currentToken ? p.Position : TimeSpan.Zero;
        }
    }

    public TimeSpan Duration => Current?.Track.Duration ?? TimeSpan.Zero;

    // ---------------------------------------------------------------- commands

    public void PlayTracks(IReadOnlyList<Track> tracks, int startIndex = 0)
    {
        if (tracks.Count == 0) return;
        Queue.Replace(tracks, startIndex);
        StartCurrent(TimeSpan.Zero);
    }

    public void PlayAt(int itemIndex)
    {
        Queue.JumpTo(itemIndex);
        StartCurrent(TimeSpan.Zero);
    }

    /// <summary>
    /// The hand takes the record. Works playing or paused; when nothing is loaded yet (e.g. the session restored
    /// at startup), the current track is loaded paused first so the scratch has music under it.
    /// </summary>
    public void BeginScratch()
    {
        if (_player.State == PlaybackState.Stopped)
        {
            if (Queue.Current is null) return;
            StartCurrent(TimeSpan.Zero);
            _player.Pause();
        }
        _player.ScratchBegin();
    }

    /// <summary>The hand turned the record by this much music (seconds; 200° is one second at 33⅓ rpm).</summary>
    public void ScratchMove(double seconds) => _player.ScratchMove(seconds);

    public void EndScratch() => _player.ScratchEnd();

    /// <summary>Record mode: pause brakes the record to a stop and play spins it up.</summary>
    public void SetTurntable(bool on) => _player.SetTurntable(on);

    public void TogglePlayPause()
    {
        switch (_player.State)
        {
            case PlaybackState.Playing:
                // A held record would start again by itself when let go; a seek to where it is takes the hand off at once.
                if (_held)
                {
                    var here = Position;
                    _held = false;
                    _player.Seek(here);
                }
                _holdAt = 0;
                _player.Pause();
                break;
            case PlaybackState.Paused:
                _player.Resume();
                HoldSpeedIn(150);
                break;
            default:
                if (Queue.Current is not null) StartCurrent(_resumeAt);
                break;
        }
    }

    public void Next()
    {
        if (Queue.Next()) StartCurrent(TimeSpan.Zero);
    }

    /// <summary>Restarts the track when more than 3 s in, otherwise goes to the previous one.</summary>
    public void Previous()
    {
        if (Position > TimeSpan.FromSeconds(3) || !Queue.Previous()) Seek(TimeSpan.Zero);
        else StartCurrent(TimeSpan.Zero);
    }

    public void Seek(TimeSpan t)
    {
        if (_player.State == PlaybackState.Stopped)
        {
            _resumeAt = t;  // restored session: start from here
            return;
        }
        ReleaseSpeed();
        _player.Seek(t);
        if (_player.State == PlaybackState.Playing) HoldSpeedIn(250);
    }

    // ---- speed: the record held at a steady rate, so the pitch follows it ("slowed")

    private double _speed = 1;
    private bool _held;
    private TimeSpan _resumeAt;
    private TimeSpan _stillAt;
    private long _stillSince;

    /// <summary>Playback speed, 0.5 to 1.5; the pitch moves with it, like a record.</summary>
    public double Speed
    {
        get => _speed;
        set
        {
            _speed = Math.Clamp(value, 0.5, 1.5);
            if (_player.State != PlaybackState.Playing) return;
            if (Math.Abs(_speed - 1) < 0.005) ReleaseSpeed();
            else HoldSpeed();
        }
    }

    private void HoldSpeed()
    {
        if (Math.Abs(_speed - 1) < 0.005) return;
        if (!_held) _player.ScratchBegin();
        _held = true;
        _stillSince = Environment.TickCount64;
        _player.ScratchRate((float)_speed);
    }

    /// <summary>
    /// The engine lets go of the record when it carries out a seek or starts a track, a moment after it was asked to:
    /// take hold once that is done (<see cref="Tick"/>).
    /// </summary>
    private void HoldSpeedIn(int ms) => _holdAt = Math.Abs(_speed - 1) < 0.005 ? 0 : Environment.TickCount64 + ms;

    private long _holdAt;

    private void ReleaseSpeed()
    {
        _holdAt = 0;
        if (!_held) return;
        _held = false;
        _player.ScratchEnd();
    }

    /// <summary>
    /// Call a few times a second. A held record stops at the end of its track instead of going on to the next one:
    /// let go there, and the engine moves on by itself.
    /// </summary>
    public void Tick()
    {
        if (_player.State != PlaybackState.Playing) return;
        var now = Environment.TickCount64;
        if (_holdAt != 0 && now >= _holdAt)
        {
            _holdAt = 0;
            _held = false;
            HoldSpeed();
        }
        if (!_held) return;
        var p = Position;
        if (p != _stillAt) (_stillAt, _stillSince) = (p, now);
        else if (now - _stillSince > 400)
        {
            ReleaseSpeed();
            if (Duration - p > TimeSpan.FromSeconds(1)) HoldSpeedIn(300);  // stuck, not at the end: try again
        }
    }

    private bool _stopAfterCurrent;

    /// <summary>Stop when the current track ends (the sleep timer's "end of this song").</summary>
    public bool StopAfterCurrent
    {
        get => _stopAfterCurrent;
        set
        {
            _stopAfterCurrent = value;
            _preloadedIndex = -2;  // decide again
            Preload();
        }
    }

    /// <summary>A gain on top of the volume, not saved (the sleep timer's fade).</summary>
    public void Fade(double gain) => _player.Volume = (float)(Math.Pow(_settings.Volume, 2.0) * Math.Clamp(gain, 0, 1));

    public void Stop() => _player.Stop();

    public double Volume
    {
        get => _settings.Volume;
        set
        {
            _settings.Volume = Math.Clamp(value, 0, 1);
            // Perceptual curve: the slider feels linear in loudness.
            _player.Volume = (float)Math.Pow(_settings.Volume, 2.0);
        }
    }

    public bool Shuffle
    {
        get => Queue.Shuffle;
        set
        {
            _settings.Shuffle = value;
            Queue.SetShuffle(value);
        }
    }

    public RepeatMode Repeat
    {
        get => Queue.Repeat;
        set
        {
            _settings.Repeat = value;
            Queue.Repeat = value;
            ApplyLoop();
            Preload();
        }
    }

    public void ApplyEqualizer()
    {
        if (_settings.EqualizerEnabled) _player.SetEqualizer(AppSettings.EqualizerFrequencies, _settings.EqualizerGains);
        else _player.SetEqualizer([], []);
    }

    public void SetCrossfade(int ms)
    {
        _settings.CrossfadeMs = ms;
        _player.Crossfade = TimeSpan.FromMilliseconds(ms);
    }

    public void SetOutput(bool exclusive, string? deviceId)
    {
        _settings.ExclusiveMode = exclusive;
        _settings.OutputDeviceId = deviceId;
        _player.SetOutput(new OutputOptions(exclusive ? OutputMode.Exclusive : OutputMode.Shared, deviceId));
    }

    /// <summary>KT3: pick a loop (index into <see cref="Kt3File.Loops"/>), keeping the repeat setting.</summary>
    public void SelectLoop(int index) => _player.SetLoop(index, LoopRepeat());

    public void SetStemGains(float vocal, float inst) => _player.SetStemGains(vocal, inst);

    public void Dispose()
    {
        _settings.LastQueue = Queue.Items.Select(t => t.Path).ToList();
        _settings.LastQueueIndex = Queue.CurrentIndex;
        _settings.LastPositionSeconds = Position.TotalSeconds;
        _player.Dispose();
    }

    /// <summary>Restores the queue saved at the last exit, paused at the saved position.</summary>
    public void RestoreLastSession(Func<string, Track?> resolve)
    {
        var tracks = _settings.LastQueue.Select(resolve).OfType<Track>().ToList();
        if (tracks.Count == 0) return;
        Queue.Replace(tracks, Math.Clamp(_settings.LastQueueIndex, 0, tracks.Count - 1));
        var t = Queue.Current;
        _resumeAt = TimeSpan.FromSeconds(Math.Max(0, _settings.LastPositionSeconds));
        if (t is not null) _ = LoadNowPlayingAsync(t, 0);
    }

    // ---------------------------------------------------------------- internals

    private void StartCurrent(TimeSpan start)
    {
        var t = Queue.Current;
        if (t is null) return;
        ApplyLoop();
        var token = Register(t);
        _currentToken = token;
        _preloadedToken = 0;
        _preloadedIndex = -1;
        _resumeAt = TimeSpan.Zero;
        ReleaseSpeed();
        _player.Play(t.Path, token, start);
    }

    private long Register(Track t)
    {
        var token = _nextToken++;
        _tokens[token] = t;
        var gain = _settings.ReplayGain switch
        {
            ReplayGainMode.Track => t.TrackGain,
            ReplayGainMode.Album => t.AlbumGain ?? t.TrackGain,
            _ => null,
        };
        if (gain is not null) _player.SetTrackGain(token, gain.Value + _settings.ReplayGainPreamp);
        return token;
    }

    /// <summary>Hands the engine the track that follows, so the join is gapless.</summary>
    private void Preload()
    {
        if (_currentToken == 0 || Queue.Current is null) return;
        var next = Queue.PeekNext();
        if (_stopAfterCurrent) next = -1;
        if (next == _preloadedIndex && _preloadedToken != 0) return;
        _preloadedIndex = next;
        if (next < 0)
        {
            _preloadedToken = 0;
            _player.SetNext(null);
            return;
        }
        _preloadedToken = Register(Queue.Items[next]);
        _player.SetNext(Queue.Items[next].Path, _preloadedToken);
    }

    private void OnTrackStarted(long token)
    {
        if (!_tokens.TryGetValue(token, out var track)) return;
        if (token == _preloadedToken)
        {
            // The engine moved on by itself (gapless): follow in the queue.
            // After a held record it still stands at the end of the song before: put it at the start.
            if (Math.Abs(_speed - 1) >= 0.005) _player.Seek(TimeSpan.Zero);
            Queue.AdvanceNatural();
            _preloadedToken = 0;
            _preloadedIndex = -1;
        }
        _currentToken = token;
        foreach (var old in _tokens.Keys.Where(k => k < token - 4).ToList()) _tokens.Remove(old);
        _held = false;
        HoldSpeedIn(400);
        _library?.RecordPlay(track);
        _ = LoadNowPlayingAsync(track, token);
        Preload();
    }

    /// <summary>The picture of the song playing, read again from the library (one was chosen): shown anew, the playback untouched.</summary>
    public void RefreshCurrent()
    {
        if (Current is not { } np || np.Track.Id == 0 || _library?.FindById(np.Track.Id) is not { } t ||
            (t.ArtworkKey == np.Track.ArtworkKey && t.CustomArtworkKey == np.Track.CustomArtworkKey)) return;
        Current = np with { Track = np.Track with { ArtworkKey = t.ArtworkKey, CustomArtworkKey = t.CustomArtworkKey } };
        TrackChanged?.Invoke(this, Current);
    }

    private async Task LoadNowPlayingAsync(Track track, long token)
    {
        var np = await Task.Run(() =>
        {
            Kt3File? kt3 = null;
            if (track.IsKt3)
            {
                try
                {
                    kt3 = Kt3File.Open(track.Path);
                }
                catch (EngineException)
                {
                }
            }
            var timing = kt3 is null ? Kt3Timing.None : new Kt3Timing(kt3.MetaJson, kt3.Sparks);
            return new NowPlaying(track, kt3, timing, LyricsLoader.Load(track, kt3));
        });
        if (token != 0 && token != _currentToken) return;  // a newer track started meanwhile
        Current = np;
        TrackChanged?.Invoke(this, np);
        // A video without a picture, read before stills were taken: a still from it, from now on its picture.
        if (track.ArtworkKey.Length == 0 && _library is { } library)
        {
            var still = await Task.Run(() => library.TakeStill(track, np.Kt3?.Video));
            if (still.Length > 0 && token == _currentToken && ReferenceEquals(Current, np))
            {
                track = track with { ArtworkKey = still };
                Current = np = np with { Track = track };
                TrackChanged?.Invoke(this, np);
            }
        }
        if ((track.ArtworkKey.Length == 0 || string.IsNullOrWhiteSpace(track.Title)) && MetadataProvider is { } meta)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                if (await meta(track, cts.Token) is { } better && token == _currentToken && Current?.Track == track)
                {
                    Current = Current with { Track = better };
                    np = Current;
                    TrackChanged?.Invoke(this, Current);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or InvalidOperationException)
            {
            }
        }
        if (np.Lyrics.IsEmpty && LyricsProvider is { } provider)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                var lrc = await provider(track, cts.Token);
                if (!string.IsNullOrWhiteSpace(lrc) && token == _currentToken && ReferenceEquals(Current, np))
                {
                    Current = np with { Lyrics = LyricsLoader.ParseLrc(lrc, "Extension") };
                    TrackChanged?.Invoke(this, Current);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or InvalidOperationException)
            {
                // Lyrics from an extension are a bonus; never let one disturb playback.
            }
        }
    }

    private void OnFailed(long token, string message)
    {
        _tokens.TryGetValue(token, out var t);
        var name = t?.DisplayTitle ?? "?";
        if (t is not null && !t.Path.Contains("://") && !File.Exists(t.Path))
        {
            // The file is gone (moved or deleted): out of the library, the playlists and the queue; on with the next.
            _library?.Forget(t);
            Error?.Invoke(this, $"{name}: ファイルが見つからないため、ライブラリから削除しました");
            var moved = token == _currentToken && Queue.Next();
            _preloadedToken = 0;
            _preloadedIndex = -1;
            for (var i = Queue.Items.Count - 1; i >= 0; i--)
                if (string.Equals(Queue.Items[i].Path, t.Path, StringComparison.OrdinalIgnoreCase)) Queue.RemoveAt(i);
            if (moved && Queue.Current is not null) StartCurrent(TimeSpan.Zero);
            return;
        }
        Error?.Invoke(this, $"{name}: {message}");
        // Skip a broken track instead of stopping the whole queue.
        if (token == _currentToken && Queue.Next()) StartCurrent(TimeSpan.Zero);
    }

    private int LoopRepeat() => Queue.Repeat == RepeatMode.One ? -1 : _settings.Kt3LoopRepeat;

    private void ApplyLoop() => _player.SetLoop(0, LoopRepeat());

    private void Post(Action a)
    {
        if (_ui is null) a();
        else _ui.Post(_ => a(), null);
    }
}
