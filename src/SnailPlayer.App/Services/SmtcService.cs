using Microsoft.UI.Dispatching;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using SnailPlayer.Core.Playback;
using SnailPlayer.Interop;

namespace SnailPlayer.App.Services;

/// <summary>
/// Windows media overlay, lock screen and media keys. An unpackaged desktop app gets the System Media
/// Transport Controls through a MediaPlayer whose own command handling is switched off; the audio itself
/// still comes from the engine.
/// </summary>
public sealed class SmtcService : IDisposable
{
    private readonly MediaPlayer _host = new();
    private readonly SystemMediaTransportControls _smtc;
    private readonly PlaybackService _pb;
    private readonly SnailPlayer.Core.Library.ArtworkStore _art;
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timeline;

    public SmtcService(PlaybackService playback, SnailPlayer.Core.Library.ArtworkStore artwork)
    {
        _pb = playback;
        _art = artwork;
        _host.CommandManager.IsEnabled = false;
        _smtc = _host.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = _smtc.IsStopEnabled = true;
        _smtc.ButtonPressed += OnButton;
        _smtc.PlaybackPositionChangeRequested += (_, e) => _ui.TryEnqueue(() => _pb.Seek(e.RequestedPlaybackPosition));
        _pb.TrackChanged += (_, np) => _ = UpdateAsync(np);
        _pb.StateChanged += (_, st) => _smtc.PlaybackStatus = st switch
        {
            PlaybackState.Playing => MediaPlaybackStatus.Playing,
            PlaybackState.Paused => MediaPlaybackStatus.Paused,
            _ => MediaPlaybackStatus.Stopped,
        };
        _timeline = _ui.CreateTimer();
        _timeline.Interval = TimeSpan.FromSeconds(2);
        _timeline.Tick += (_, _) => UpdateTimeline();
        _timeline.Start();
        if (_pb.Current is { } cur) _ = UpdateAsync(cur);
    }

    private void OnButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e) => _ui.TryEnqueue(() =>
    {
        var pb = _pb;
        switch (e.Button)
        {
            case SystemMediaTransportControlsButton.Play:
            case SystemMediaTransportControlsButton.Pause:
                pb.TogglePlayPause();
                break;
            case SystemMediaTransportControlsButton.Next: pb.Next(); break;
            case SystemMediaTransportControlsButton.Previous: pb.Previous(); break;
            case SystemMediaTransportControlsButton.Stop: pb.Stop(); break;
        }
    });

    private async Task UpdateAsync(NowPlaying? np)
    {
        var d = _smtc.DisplayUpdater;
        d.ClearAll();
        if (np is null)
        {
            d.Update();
            return;
        }
        d.Type = MediaPlaybackType.Music;
        d.MusicProperties.Title = np.Track.DisplayTitle;
        d.MusicProperties.Artist = np.Track.DisplayArtist;
        d.MusicProperties.AlbumTitle = np.Track.Album;
        d.MusicProperties.AlbumArtist = np.Track.DisplayAlbumArtist;
        if (_art.Path(np.Track.ShownArtworkKey) is { } art)
        {
            try
            {
                d.Thumbnail = RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(art));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        d.Update();
        UpdateTimeline();
    }

    private void UpdateTimeline()
    {
        var dur = _pb.Duration;
        if (dur <= TimeSpan.Zero) return;
        _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            StartTime = TimeSpan.Zero,
            MinSeekTime = TimeSpan.Zero,
            EndTime = dur,
            MaxSeekTime = dur,
            Position = _pb.Position,
        });
    }

    public void Dispose()
    {
        _timeline.Stop();
        _host.Dispose();
    }
}
