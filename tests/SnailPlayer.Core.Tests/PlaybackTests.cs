using System.Diagnostics;
using SnailPlayer.Core.Playback;
using SnailPlayer.Interop;

namespace SnailPlayer.Core.Tests;

/// <summary>What SnailPlayer adds to the playback: speed, resuming where it was left, stopping after a song.</summary>
public sealed class PlaybackTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("snail-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private Track Song(string name, double seconds)
    {
        var path = Path.Combine(_dir, name + ".wav");
        const int rate = 48000;
        var n = (int)(seconds * rate);
        using (var w = new BinaryWriter(File.Create(path)))
        {
            w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(n * 2);
            for (var i = 0; i < n; i++) w.Write((short)(8000 * Math.Sin(i * 0.05)));
        }
        return new Track { Path = path, Title = name, Duration = TimeSpan.FromSeconds(seconds) };
    }

    private static PlaybackService Service(AppSettings? s = null) => new(s ?? new AppSettings(), null, new OutputOptions(OutputMode.Null));

    private static bool Wait(PlaybackService pb, Func<bool> until, double seconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            pb.Tick();
            if (until()) return true;
            Thread.Sleep(30);
        }
        return false;
    }

    private static double Rate(PlaybackService pb, double seconds)
    {
        var from = pb.Position.TotalSeconds;
        var sw = Stopwatch.StartNew();
        Wait(pb, () => false, seconds);
        return (pb.Position.TotalSeconds - from) / sw.Elapsed.TotalSeconds;
    }

    [Fact]
    public void SpeedHoldsThroughSeekAndPause()
    {
        using var pb = Service();
        pb.PlayTracks([Song("a", 40)]);
        Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 0.5, 5));
        pb.Speed = 0.8;
        Thread.Sleep(500);
        Assert.InRange(Rate(pb, 2), 0.74, 0.86);
        pb.Seek(TimeSpan.FromSeconds(20));
        Thread.Sleep(700);
        Assert.InRange(pb.Position.TotalSeconds, 20, 22);
        Assert.InRange(Rate(pb, 2), 0.74, 0.86);
        pb.TogglePlayPause();
        Thread.Sleep(500);
        Assert.InRange(Rate(pb, 1), -0.02, 0.05);
        pb.TogglePlayPause();
        Thread.Sleep(700);
        Assert.InRange(Rate(pb, 2), 0.74, 0.86);
        pb.Speed = 1;
        Thread.Sleep(700);
        Assert.InRange(Rate(pb, 2), 0.95, 1.05);
    }

    [Fact]
    public void SlowedSongGoesOnToTheNext()
    {
        using var pb = Service();
        pb.PlayTracks([Song("a", 5), Song("b", 30)]);
        Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 0.5, 5));
        pb.Speed = 0.8;
        Assert.True(Wait(pb, () => pb.Current?.Track.Title == "b" && pb.Position.TotalSeconds > 0.2, 12));
        Thread.Sleep(500);
        Assert.InRange(Rate(pb, 2), 0.74, 0.86);
    }

    [Fact]
    public void SlowedLastSongStops()
    {
        using var pb = Service();
        pb.PlayTracks([Song("a", 4)]);
        Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 0.3, 5));
        pb.Speed = 0.8;
        Assert.True(Wait(pb, () => pb.State == PlaybackState.Stopped, 12));
    }

    [Fact]
    public void StopsAfterTheCurrentSong()
    {
        using var pb = Service();
        pb.PlayTracks([Song("a", 4), Song("b", 30)]);
        Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 0.3, 5));
        pb.StopAfterCurrent = true;
        Assert.True(Wait(pb, () => pb.State == PlaybackState.Stopped, 8));
        Assert.Equal("a", pb.Current?.Track.Title);
    }

    [Fact]
    public void ResumesWhereItWasLeft()
    {
        var s = new AppSettings();
        var a = Song("a", 30);
        using (var pb = Service(s))
        {
            pb.PlayTracks([a]);
            Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 0.2, 5));
            pb.Seek(TimeSpan.FromSeconds(12));
            Assert.True(Wait(pb, () => pb.Position.TotalSeconds > 12.2, 5));
        }
        using var again = Service(s);
        again.RestoreLastSession(_ => a);
        Assert.InRange(again.Position.TotalSeconds, 12, 14);
        again.TogglePlayPause();
        Assert.True(Wait(again, () => again.State == PlaybackState.Playing && again.Position.TotalSeconds > 12.5, 5));
        Assert.InRange(again.Position.TotalSeconds, 12.5, 15);
    }
}
