using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using SnailPlayer.Core;
using SnailPlayer.Core.Playback;
using SnailPlayer.Interop;

namespace SnailPlayer.App;

// The sound and settings panes.
public sealed partial class MainWindow
{
    private readonly List<Slider> _bands = [];
    private bool _filling;

    // ================================================================ sound

    private static readonly (string Name, float[] Gains)[] Presets =
    [
        ("フラット", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ("低音", [6, 5, 4, 2, 0, 0, 0, 0, 0, 0]),
        ("ボーカル", [-2, -2, -1, 1, 3, 4, 3, 2, 0, -1]),
        ("深夜", [-3, -2, 0, 1, 1, 0, -1, -3, -5, -6]),
        ("高音", [0, 0, 0, -1, 0, 1, 2, 4, 5, 5]),
    ];

    private void SetUpSound()
    {
        _filling = true;
        var hz = AppSettings.EqualizerFrequencies;
        for (var i = 0; i < hz.Length; i++)
        {
            EqBands.ColumnDefinitions.Add(new ColumnDefinition());
            var s = new Slider
            {
                Orientation = Orientation.Vertical, Minimum = -12, Maximum = 12, StepFrequency = 0.5, Height = 160, HorizontalAlignment = HorizontalAlignment.Center,
                Value = i < _settings.EqualizerGains.Length ? _settings.EqualizerGains[i] : 0,
            };
            var name = hz[i] >= 1000 ? $"{hz[i] / 1000:0}k" : $"{hz[i]:0}";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(s, name + "Hz");
            s.ValueChanged += (_, _) => ApplyBands();
            var column = new StackPanel();
            column.Children.Add(s);
            column.Children.Add(new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center, Style = (Style)Application.Current.Resources["Note"] });
            Grid.SetColumn(column, i);
            EqBands.Children.Add(column);
            _bands.Add(s);
        }
        foreach (var (name, gains) in Presets)
        {
            var b = new Button { Content = name, Style = (Style)Application.Current.Resources["Chip"], Padding = new Thickness(11, 4, 11, 4) };
            b.Click += (_, _) =>
            {
                _filling = true;
                for (var i = 0; i < _bands.Count; i++) _bands[i].Value = gains[i];
                EqOn.IsOn = true;
                _filling = false;
                ApplyBands();
            };
            EqPresets.Children.Add(b);
        }
        EqOn.IsOn = _settings.EqualizerEnabled;
        Crossfade.Value = _settings.CrossfadeMs / 1000.0;
        ShowCrossfade();
        foreach (var (name, minutes) in new[] { ("オフ", 0), ("15分", 15), ("30分", 30), ("60分", 60), ("この曲まで", -1) })
        {
            var t = new ToggleButton { Content = name, Tag = minutes, IsChecked = minutes == 0, Style = (Style)Application.Current.Resources["ChipToggle"], Padding = new Thickness(11, 4, 11, 4) };
            t.Click += (_, _) => SetSleep(minutes);
            Sleeps.Children.Add(t);
        }
        _filling = false;
    }

    private void OnEqToggled(object sender, RoutedEventArgs e) => ApplyBands();

    private void ApplyBands()
    {
        if (_filling) return;
        _settings.EqualizerGains = [.. _bands.Select(b => (float)b.Value)];
        _settings.EqualizerEnabled = EqOn.IsOn;
        _pb.ApplyEqualizer();
    }

    private void OnCrossfade(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_filling || !_ready) return;
        _pb.SetCrossfade((int)(e.NewValue * 1000));
        ShowCrossfade();
    }

    private void ShowCrossfade() => CrossfadeText.Text = _settings.CrossfadeMs == 0 ? "オフ（曲間なしで再生）" : $"{_settings.CrossfadeMs / 1000}秒";

    private void OnSpeedPreset(object sender, RoutedEventArgs e) =>
        Speed.Value = double.Parse((string)((Button)sender).Tag, System.Globalization.CultureInfo.InvariantCulture);

    private void OnSpeed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (SpeedText is null || _pb is null) return;
        SpeedText.Text = $"{e.NewValue:0.00}×";
        _pb.Speed = e.NewValue;
    }

    // ---------------------------------------------------------------- KT3 / KT4

    private void ShowKt3(NowPlaying? np)
    {
        _filling = true;
        var k = np?.Kt3;
        LoopBox.Visibility = k is { Loops.Count: > 1 } ? Visibility.Visible : Visibility.Collapsed;
        LoopPick.ItemsSource = k?.Loops.Select(l => l.DisplayName).ToList();
        LoopPick.SelectedIndex = k is { Loops.Count: > 0 } ? 0 : -1;
        StemBox.Visibility = k is { HasStems: true } ? Visibility.Visible : Visibility.Collapsed;
        Kt3Box.Visibility = k is null ? Visibility.Collapsed : Visibility.Visible;
        _filling = false;
    }

    private void OnLoopPick(object sender, SelectionChangedEventArgs e)
    {
        if (!_filling && LoopPick.SelectedIndex >= 0) _pb.SelectLoop(LoopPick.SelectedIndex);
    }

    private void OnStem(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_ready) _pb.SetStemGains((float)(Vocal.Value / 100), (float)(Inst.Value / 100));
    }

    // ---------------------------------------------------------------- good night

    private const double SleepFade = 20;
    private DateTime? _sleepAt;

    private void SetSleep(int minutes)
    {
        _sleepAt = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : null;
        _pb.StopAfterCurrent = minutes < 0;
        _pb.Fade(1);
        foreach (var t in Sleeps.Children.OfType<ToggleButton>()) t.IsChecked = (int)t.Tag == minutes;
        SleepNote.Visibility = minutes == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (minutes < 0) SleepNote.Text = "この曲が終わったら止まります。";
    }

    private void EndSleep() => SetSleep(0);

    private void TickSleep()
    {
        if (_sleepAt is not { } at) return;
        var left = (at - DateTime.UtcNow).TotalSeconds;
        if (left <= 0)
        {
            if (_pb.State == PlaybackState.Playing) _pb.TogglePlayPause();
            // back to the usual volume once the pause has faded out
            _sleepAt = null;
            DispatcherQueue.CreateTimer().Apply(t =>
            {
                t.Interval = TimeSpan.FromSeconds(1);
                t.IsRepeating = false;
                t.Tick += (_, _) => { if (!_closing) EndSleep(); };
                t.Start();
                _sleepEnd = t;
            });
            return;
        }
        if (left < SleepFade) _pb.Fade(left / SleepFade);
        SleepNote.Text = $"あと{Row.Time(TimeSpan.FromSeconds(Math.Ceiling(left)))}。最後の{SleepFade:0}秒でフェードアウトします。";
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sleepEnd;  // kept, or it could be collected before it fires

    // ================================================================ settings

    private void SetUpSettings()
    {
        _filling = true;
        RainOn.IsOn = _settings.Rain;
        VideoLyricsOn.IsOn = _settings.LyricsOnVideo;
        Dim.Value = _settings.VideoDim * 100;
        Effect.Value = _settings.EffectIntensity * 100;
        Exclusive.IsOn = _settings.ExclusiveMode;
        VersionText.Text = $"SnailPlayer {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        _filling = false;
        ShowFolders();
    }

    private void OnLook(object sender, RoutedEventArgs e)
    {
        if (_filling || !_ready) return;
        (_settings.Rain, _settings.LyricsOnVideo) = (RainOn.IsOn, VideoLyricsOn.IsOn);
    }

    private void OnLookSlider(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_filling || !_ready) return;
        (_settings.VideoDim, _settings.EffectIntensity) = (Dim.Value / 100, Effect.Value / 100);
    }

    private List<AudioDevice> _devices = [];

    private void FillDevices()
    {
        _filling = true;
        try
        {
            _devices = [new AudioDevice("", "Windows の既定のデバイス", false), .. Engine.Devices()];
            Device.ItemsSource = _devices.Select(d => d.Name).ToList();
            Device.SelectedIndex = Math.Max(0, _devices.FindIndex(d => d.Id == (_settings.OutputDeviceId ?? "")));
        }
        catch (EngineException e)
        {
            App.Log(e);
        }
        _filling = false;
    }

    private void OnOutput(object sender, SelectionChangedEventArgs e) => ApplyOutput();
    private void OnOutputToggled(object sender, RoutedEventArgs e) => ApplyOutput();

    private void ApplyOutput()
    {
        if (_filling || !_ready) return;
        var id = Device.SelectedIndex > 0 && Device.SelectedIndex < _devices.Count ? _devices[Device.SelectedIndex].Id : _devices.Count > 0 ? null : _settings.OutputDeviceId;
        try
        {
            _pb.SetOutput(Exclusive.IsOn, id);
        }
        catch (EngineException e)
        {
            Say("この出力は使えませんでした: " + e.Message);
            _filling = true;
            Exclusive.IsOn = false;
            Device.SelectedIndex = 0;
            _filling = false;
            try
            {
                _pb.SetOutput(false, null);
            }
            catch (EngineException again)
            {
                App.Log(again);
            }
        }
    }

    private void OnLicenses(object sender, RoutedEventArgs e) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Assets", "ThirdPartyNotices.txt")) { UseShellExecute = true });
}

internal static class Small
{
    public static void Apply<T>(this T it, Action<T> act) => act(it);
}
