using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SnailPlayer.App.Services;
using SnailPlayer.App.Stage;
using SnailPlayer.Core;
using SnailPlayer.Core.Library;
using SnailPlayer.Core.Playback;
using SnailPlayer.Core.Theme;
using SnailPlayer.Interop;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using VirtualKey = Windows.System.VirtualKey;

namespace SnailPlayer.App;

/// <summary>The one window: the scene, a bar that rests when nobody is there, and one drawer.</summary>
public sealed partial class MainWindow : Window
{
    private readonly SettingsStore _store = new(App.Paths.Settings);
    private readonly AppSettings _settings;
    private readonly LibraryService _library;
    private readonly PlaybackService _pb;
    private readonly Scene _scene;
    private readonly SmtcService _smtc;
    private readonly DispatcherQueueTimer _tick;
    private DateTime _lastMove = DateTime.UtcNow;
    private Windows.Foundation.Point _lastPoint;
    private bool _chrome = true, _clean, _mini, _closing, _ready;
    private CancellationTokenSource? _waving;
    private Palette _coverPalette = Palette.Default;

    public MainWindow()
    {
        _settings = _store.Load();
        InitializeComponent();
        _library = new LibraryService(App.Paths);
        Row.Store = _library.Artwork;
        _pb = new PlaybackService(_settings, _library);
        _scene = new Scene(_pb, _settings);
        SceneHost.Children.Add(_scene);
        _smtc = new SmtcService(_pb, _library.Artwork);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Snail.ico"));
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var s = Dpi();
        int w = (int)Math.Min(_settings.WindowWidth * s, work.Width * 0.94), h = (int)Math.Min(_settings.WindowHeight * s, work.Height * 0.94);
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter op) (op.PreferredMinimumWidth, op.PreferredMinimumHeight) = ((int)(720 * s), (int)(480 * s));

        _pb.TrackChanged += (_, np) => OnTrack(np);
        _pb.StateChanged += (_, _) => ShowState();
        _pb.Error += (_, m) => Say(m);
        _pb.Queue.Changed += (_, _) => FillQueue();
        _library.Changed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            FillList();
            ShowWelcome();
        });
        _scene.VideoColors += p => DispatcherQueue.TryEnqueue(() => _scene.SetPalette(p));
        var told = false;
        _scene.Failed += x =>
        {
            if (told) return;
            told = true;
            App.Log(x);
        };
        MusicPath.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        SetUpLibrary();
        SetUpSound();
        SetUpSettings();
        ShowModes();
        ShowState();
        Volume.Value = _settings.Volume * 100;
        _ready = true;

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(100);
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        Closed += (_, _) => Shut();
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPresenterChange || e.DidSizeChange) Relayout();
        };
        _pb.RestoreLastSession(p => File.Exists(p) ? _library.Find(p) : null);
        ShowWelcome();
        if (_pb.OutputWarning is { } warning) Say(warning);
        if (_settings.LibraryFolders.Count > 0) _ = ScanAsync(quiet: true);
        Root.Loaded += (_, _) => PlayButton.Focus(FocusState.Programmatic);
    }

    private double Dpi() => GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    private void Shut()
    {
        _closing = true;
        _tick.Stop();
        _waving?.Cancel();
        _scene.Close();
        _smtc.Dispose();
        _pb.Dispose();
        try
        {
            _store.Save(_settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
        }
        _library.Dispose();
    }

    // ================================================================ what is playing

    private async void OnTrack(NowPlaying? np)
    {
        _repeatA = _repeatB = null;
        ShowRepeatAB();
        ShowWelcome();
        FillQueue();
        ShowKt3(np);
        ShowHeart();
        MarkPlaying();
        if (np is null)
        {
            _scene.Show(null, null);
            return;
        }
        Title = $"{np.Track.DisplayTitle} - SnailPlayer";
        var key = np.Track.ShownArtworkKey;
        var art = await Task.Run(() => _library.Artwork.Path(key));
        if (_closing || !ReferenceEquals(_pb.Current, np)) return;
        _scene.Show(np, art);
        _coverPalette = await PaletteAsync(art);
        if (_closing || !ReferenceEquals(_pb.Current, np)) return;
        _scene.SetPalette(_coverPalette);

        _waving?.Cancel();
        var cts = _waving = new CancellationTokenSource();
        try
        {
            if (await Waveform.ReadAsync(np.Track.Path, np.Track.Duration, cts.Token) is { } wave) _scene.SetWave(np.Track.Path, wave);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<Palette> PaletteAsync(string? path)
    {
        if (path is null) return Palette.Default;
        try
        {
            using var stream = await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var to = new BitmapTransform { ScaledWidth = 96, ScaledHeight = 96, InterpolationMode = BitmapInterpolationMode.Fant };
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, to, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var pixels = data.DetachPixelData();
            return await Task.Run(() => ColorExtractor.Extract(pixels, 96, 96));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return Palette.Default;
        }
    }

    private void ShowState()
    {
        var on = _pb.State == PlaybackState.Playing;
        PlayIcon.Glyph = on ? "\uE769" : "\uE768";
        Wake();
        if (_pb.State == PlaybackState.Stopped && _pb.StopAfterCurrent) EndSleep();
    }

    private void ShowWelcome()
    {
        var empty = _pb.Current is null && _library.Tracks.Count == 0;
        Welcome.Visibility = empty && !_scanning ? Visibility.Visible : Visibility.Collapsed;
        TopButtons.Visibility = Bar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Tick()
    {
        if (_closing) return;
        _pb.Tick();
        TickRepeatAB();
        TickSleep();
        var idle = (DateTime.UtcNow - _lastMove).TotalSeconds > 2.8;
        if (idle && _chrome && _pb.State == PlaybackState.Playing && Drawer.Visibility == Visibility.Collapsed && !_seeking) SetChrome(false);
    }

    // ================================================================ the bar comes and goes

    private void Wake()
    {
        _lastMove = DateTime.UtcNow;
        if (!_chrome && !_clean) SetChrome(true);
    }

    private void SetChrome(bool on)
    {
        _chrome = on;
        Bar.Opacity = TopButtons.Opacity = on ? 1 : 0;
        Bar.IsHitTestVisible = TopButtons.IsHitTestVisible = on;
        Seek.Margin = new Thickness(0, 0, 0, on ? (_mini ? 46 : 84) : 0);
        _scene.SetChrome(on);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var p = e.GetCurrentPoint(Root).Position;
        if (Math.Abs(p.X - _lastPoint.X) + Math.Abs(p.Y - _lastPoint.Y) < 2) return;  // the pointer lies still: the layout moved
        _lastPoint = p;
        Wake();
    }

    private void OnPointerLeft(object sender, PointerRoutedEventArgs e)
    {
        if (!_closing && _pb.State == PlaybackState.Playing) _lastMove = DateTime.UtcNow.AddSeconds(-2);
    }

    private void OnTap(object sender, TappedRoutedEventArgs e)
    {
        if (_closing) return;
        if (_clean) SetClean(false);
        else if (Drawer.Visibility == Visibility.Visible) CloseDrawer();
        else if (_scene.LyricAt(e.GetPosition(_scene)) is { } t) _pb.Seek(t);
    }

    private void OnDoubleTap(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_scene.LyricAt(e.GetPosition(_scene)) is null) ToggleFull();
    }

    private void SetClean(bool on)
    {
        _clean = on;
        if (on)
        {
            CloseDrawer();
            SetChrome(false);
        }
        _scene.SetClean(on);
        if (!on) Wake();
    }

    private void OnClean(object sender, RoutedEventArgs e) => SetClean(true);
    private void OnFull(object sender, RoutedEventArgs e) => ToggleFull();
    private void OnMini(object sender, RoutedEventArgs e) => ToggleMini();

    private void ToggleFull()
    {
        var full = AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        AppWindow.SetPresenter(full ? AppWindowPresenterKind.Overlapped : AppWindowPresenterKind.FullScreen);
    }

    private void ToggleMini()
    {
        if (AppWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            return;
        }
        CloseDrawer();
        AppWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
        AppWindow.ResizeClient(new SizeInt32((int)(400 * Dpi()), (int)(225 * Dpi())));
    }

    /// <summary>What the drawer takes from the scene; on a narrow window it lies over it.</summary>
    private double Inset => Drawer.Visibility == Visibility.Visible && Root.ActualWidth >= 1080 ? Drawer.Width : 0;

    private void Relayout()
    {
        _scene.SetInset(Inset);
        var kind = AppWindow.Presenter.Kind;
        _mini = kind == AppWindowPresenterKind.CompactOverlay;
        var side = _mini ? Visibility.Collapsed : Visibility.Visible;
        BarLeft.Visibility = BarRight.Visibility = side;
        ShuffleButton.Visibility = RepeatButton.Visibility = side;
        foreach (var b in TopButtons.Children.OfType<Button>()) b.Visibility = _mini && b != MiniButton ? Visibility.Collapsed : Visibility.Visible;
        Bar.Margin = _mini ? new Thickness(10, 0, 10, 0) : new Thickness(34, 0, 34 + Inset, 16);
        TopButtons.Margin = new Thickness(0, 0, kind == AppWindowPresenterKind.Overlapped ? 146 : _mini ? 50 : 8, 0);
        TitleBar.Margin = new Thickness(0, 0, _mini ? 100 : 280, 0);
        Seek.Height = _mini ? 36 : 72;
        Volume.Visibility = Root.ActualWidth - Inset is > 0 and < 900 ? Visibility.Collapsed : Visibility.Visible;
        SetChrome(_chrome);
    }

    // ================================================================ transport

    private void OnPlay(object sender, RoutedEventArgs e) => PlayPause();

    private void PlayPause()
    {
        if (_pb.Queue.Current is null && _library.Tracks.Count > 0) _pb.PlayTracks([.. _library.Tracks]);
        else if (_pb.Queue.Current is null) OpenDrawer(TabSettings);
        else _pb.TogglePlayPause();
    }

    private void OnNext(object sender, RoutedEventArgs e) => _pb.Next();
    private void OnPrevious(object sender, RoutedEventArgs e) => _pb.Previous();

    private void OnShuffle(object sender, RoutedEventArgs e)
    {
        _pb.Shuffle = !_pb.Shuffle;
        ShowModes();
        FillQueue();
    }

    private void OnRepeat(object sender, RoutedEventArgs e)
    {
        _pb.Repeat = _pb.Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        ShowModes();
    }

    private void ShowModes()
    {
        ShuffleButton.Opacity = _pb.Shuffle ? 1 : 0.45;
        RepeatButton.Opacity = _pb.Repeat == RepeatMode.Off ? 0.45 : 1;
        RepeatIcon.Glyph = _pb.Repeat == RepeatMode.One ? "\uE8ED" : "\uE8EE";
        ToolTipService.SetToolTip(ShuffleButton, _pb.Shuffle ? "シャッフル: オン" : "シャッフル: オフ");
        ToolTipService.SetToolTip(RepeatButton, _pb.Repeat switch { RepeatMode.Off => "リピート: オフ", RepeatMode.All => "リピート: 全曲", _ => "リピート: 1曲" });
    }

    private double _unmuted = 60;

    private void OnMute(object sender, RoutedEventArgs e)
    {
        if (Volume.Value > 0) (_unmuted, Volume.Value) = (Volume.Value, 0);
        else Volume.Value = _unmuted;
    }

    private void OnVolume(object sender, RangeBaseValueChangedEventArgs e)
    {
        VolumeIcon.Glyph = e.NewValue < 1 ? "\uE74F" : e.NewValue < 34 ? "\uE993" : e.NewValue < 67 ? "\uE994" : "\uE767";
        if (_ready) _pb.Volume = e.NewValue / 100;
    }

    // ---------------------------------------------------------------- the hill

    private bool _seeking;

    private double SecondsAt(PointerRoutedEventArgs e)
    {
        var margin = _mini ? 20 : Scene.HillMargin;
        var width = Root.ActualWidth - Inset;
        var x = e.GetCurrentPoint(Root).Position.X;
        return Math.Clamp((x - margin) / Math.Max(1, width - 2 * margin), 0, 1) * _pb.Duration.TotalSeconds;
    }

    private void OnSeekPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_pb.Current is null) return;
        _seeking = Seek.CapturePointer(e.Pointer);
        _scene.SetHover(SecondsAt(e));
    }

    private void OnSeekMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pb.Current is not null && !_clean) _scene.SetHover(SecondsAt(e));
    }

    private void OnSeekReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        _pb.Seek(TimeSpan.FromSeconds(SecondsAt(e)));
        Seek.ReleasePointerCapture(e.Pointer);
    }

    private void OnSeekLeft(object sender, PointerRoutedEventArgs e)
    {
        if (!_seeking) _scene.SetHover(null);
    }

    private void OnSeekLost(object sender, PointerRoutedEventArgs e)
    {
        _seeking = false;
        _scene.SetHover(null);
    }

    // ---------------------------------------------------------------- A-B

    private double? _repeatA, _repeatB;

    private void OnRepeatAB(object sender, RoutedEventArgs e) => StepRepeatAB();

    private void StepRepeatAB()
    {
        if (_pb.Current is null) return;
        var now = _pb.Position.TotalSeconds;
        if (_repeatA is null)
        {
            _repeatA = now;
            Say("開始位置を設定しました。もう一度押すと終了位置になります");
        }
        else if (_repeatB is null && now > _repeatA + 0.5) _repeatB = now;
        else _repeatA = _repeatB = null;
        ShowRepeatAB();
    }

    private void ShowRepeatAB()
    {
        RepeatABText.Text = _repeatA is not null && _repeatB is null ? "A-" : "A-B";
        RepeatAB.Opacity = _repeatA is null ? 0.6 : 1;
        RepeatABText.Foreground = new SolidColorBrush(_repeatB is null ? Microsoft.UI.Colors.White : Windows.UI.Color.FromArgb(255, 0xFF, 0x8A, 0x66));
        _scene.SetRepeat(_repeatA, _repeatB);
    }

    private void TickRepeatAB()
    {
        if (_repeatA is { } a && _repeatB is { } b && _pb.State == PlaybackState.Playing && _pb.Position.TotalSeconds >= b) _pb.Seek(TimeSpan.FromSeconds(a));
    }

    // ================================================================ a picture of this moment

    private async void OnCard(object sender, RoutedEventArgs e) => await SaveCardAsync();

    private async Task SaveCardAsync()
    {
        if (_pb.Current is not { } np) return;
        try
        {
            using var card = await _scene.TakeCardAsync();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnailPlayer");
            Directory.CreateDirectory(dir);
            var name = string.Concat(np.Track.DisplayTitle.Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(dir, $"{name} {DateTime.Now:yyyyMMdd-HHmmss}.png");
            await card.SaveAsync(path);
            var data = new DataPackage();
            data.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(path)));
            Clipboard.SetContent(data);
            Say("画像を「ピクチャ > SnailPlayer」に保存して、コピーしました");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            App.Log(x);
            Say("画像を保存できませんでした: " + x.Message);
        }
    }

    // ================================================================ files from outside

    public void OpenFromOutside(IReadOnlyList<string> paths)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } op) op.Restore();
        Activate();
        if (paths.Count > 0) _ = OpenAsync(paths);
    }

    private async Task OpenAsync(IReadOnlyList<string> paths)
    {
        var tracks = await Task.Run(() =>
        {
            var files = paths.SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Order(StringComparer.CurrentCultureIgnoreCase)
                : (IEnumerable<string>)[p]).Where(File.Exists).Take(2000);
            return _library.Open(files);
        });
        if (_closing) return;
        if (tracks.Count == 0) Say("再生できるファイルがありませんでした");
        else _pb.PlayTracks(tracks);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "再生する";
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        await OpenAsync([.. (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0)]);
    }

    // ================================================================ keys

    private static bool Down(VirtualKey k) => InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var focus = FocusManager.GetFocusedElement(Root.XamlRoot);
        if (Down(VirtualKey.Control))
        {
            if (e.Key != VirtualKey.F) return;
            OpenDrawer(TabLibrary);
            Search.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Escape)
        {
            if (_clean) SetClean(false);
            else if (Drawer.Visibility == Visibility.Visible) CloseDrawer();
            else if (AppWindow.Presenter.Kind != AppWindowPresenterKind.Overlapped) AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            else return;
            e.Handled = true;
            return;
        }
        if (focus is TextBox || Down(VirtualKey.Menu)) return;
        // sliders, lists and the like keep their own arrow keys
        var arrows = focus is not (Slider or ListViewItem or ComboBox or ComboBoxItem or SelectorBarItem);
        switch (e.Key)
        {
            case VirtualKey.Space when focus is not (ToggleSwitch or ComboBox): PlayPause(); break;
            case VirtualKey.Left when arrows: _pb.Seek(TimeSpan.FromSeconds(Math.Max(0, _pb.Position.TotalSeconds - 5))); break;
            case VirtualKey.Right when arrows: _pb.Seek(TimeSpan.FromSeconds(Math.Min(_pb.Duration.TotalSeconds, _pb.Position.TotalSeconds + 5))); break;
            case VirtualKey.Up when arrows: Volume.Value += 5; break;
            case VirtualKey.Down when arrows: Volume.Value -= 5; break;
            case VirtualKey.N: _pb.Next(); break;
            case VirtualKey.P: _pb.Previous(); break;
            case VirtualKey.L: ToggleDrawer(TabLibrary); break;
            case VirtualKey.Q: ToggleDrawer(TabQueue); break;
            case VirtualKey.E: ToggleDrawer(TabSound); break;
            case VirtualKey.B: StepRepeatAB(); break;
            case VirtualKey.C: _ = SaveCardAsync(); break;
            case VirtualKey.V: SetClean(!_clean); break;
            case VirtualKey.M: ToggleMini(); break;
            case VirtualKey.F:
            case VirtualKey.F11: ToggleFull(); break;
            default: return;
        }
        e.Handled = true;
        if (e.Key is not VirtualKey.V) Wake();
    }

    // ================================================================ a word to the listener

    private int _saying;

    private async void Say(string text)
    {
        var mine = ++_saying;
        ToastText.Text = text;
        Toast.Opacity = 1;
        await Task.Delay(3800);
        if (mine == _saying && !_closing) Toast.Opacity = 0;
    }
}
