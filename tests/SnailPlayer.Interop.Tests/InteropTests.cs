using System.Text;
using Xunit;
using SnailPlayer.Interop;

namespace SnailPlayer.Interop.Tests;

public sealed class InteropTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yks-interop-" + Guid.NewGuid().ToString("N"));

    public InteropTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>16-bit stereo sine WAV.</summary>
    private string Wav(string name, int rate, int frames, double hz = 440)
    {
        var path = Path.Combine(_dir, name);
        using var w = new BinaryWriter(File.Create(path));
        var bytes = frames * 4;
        w.Write("RIFF"u8);
        w.Write(36 + bytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(rate);
        w.Write(rate * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(bytes);
        for (var i = 0; i < frames; i++)
        {
            var v = (short)(8000 * Math.Sin(2 * Math.PI * hz * i / rate));
            w.Write(v);
            w.Write(v);
        }
        return path;
    }

    [Fact]
    public void EngineLoadsWithMatchingAbi()
    {
        Engine.EnsureCompatible();
        Assert.StartsWith("YKSPlayer 2 engine", Engine.Version);
    }

    [Fact]
    public void ProbeReadsFormat()
    {
        var info = Engine.Probe(Wav("a.wav", 44100, 44100));
        Assert.Equal(44100, info.SampleRate);
        Assert.Equal(2, info.Channels);
        Assert.Equal(16, info.BitsPerSample);
        Assert.Equal("WAV", info.Codec);
        Assert.Equal(1.0, info.Duration!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void ProbeOfMissingFileThrowsWithMessage()
    {
        var ex = Assert.Throws<EngineException>(() => Engine.Probe(Path.Combine(_dir, "nope.flac")));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void UnicodePathsWork()
    {
        var info = Engine.Probe(Wav("夕焼けの歌 ♪.wav", 48000, 4800));
        Assert.Equal(48000, info.SampleRate);
    }

    [Fact]
    public void DecoderReadsAllFrames()
    {
        using var d = new AudioDecoder(Wav("b.wav", 48000, 10000));
        var buf = new float[4096 * 2];
        var total = 0;
        for (int n; (n = d.Read(buf)) > 0;) total += n;
        Assert.Equal(10000, total);
    }

    [Fact]
    public void Kt3FileExposesLyricsAndLoops()
    {
        var wav = File.ReadAllBytes(Wav("m.wav", 48000, 48000));
        var meta = Encoding.UTF8.GetBytes("""{"title":"t","artist":"a","loops":[{"start":0.1,"end":0.6,"name":"サビ"}]}""");
        var lyric = Encoding.UTF8.GetBytes("こんにちは");
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            var lyrics = new MemoryStream();
            using (var lw = new BinaryWriter(lyrics, Encoding.UTF8, leaveOpen: true))
            {
                lw.Write(1u);
                lw.Write(1.5f);
                lw.Write((ushort)lyric.Length);
                lw.Write(lyric);
            }
            w.Write("KT3"u8);
            w.Write((byte)0);
            w.Write((byte)1);
            w.Write((byte)2);
            w.Write((short)0);
            w.Write(0.1);
            w.Write(0.6);
            w.Write(meta.Length);
            w.Write((int)lyrics.Length);
            w.Write(wav.Length);
            w.Write((short)0);
            w.Write(0);  // sparks
            w.Write(0);  // frame cache
            w.Write((short)0);
            w.Write(meta);
            w.Write(lyrics.ToArray());
            w.Write(wav);
        }
        var path = Path.Combine(_dir, "song.kt3");
        File.WriteAllBytes(path, ms.ToArray());

        var k = Kt3File.Open(path);
        Assert.Single(k.Lyrics);
        Assert.Equal("こんにちは", k.Lyrics[0].Text);
        Assert.Equal(1.5, k.Lyrics[0].Time.TotalSeconds, 3);
        var loop = Assert.Single(k.Loops);
        Assert.Equal("サビ", loop.DisplayName);
        Assert.Equal(0.6, loop.End.TotalSeconds, 3);
        Assert.Contains("\"title\"", k.MetaJson);
        Assert.Equal("KT3 / WAV", Engine.Probe(path).Codec);
    }

    [Fact]
    public void PlayerPlaysAQueueGaplessAndRaisesEvents()
    {
        var a = Wav("q1.wav", 48000, 9600);
        var b = Wav("q2.wav", 48000, 9600);
        using var p = new Player(new OutputOptions(OutputMode.NullFast, NullSampleRate: 48000));
        var started = new List<long>();
        var ended = new TaskCompletionSource();
        p.TrackStarted += (_, e) =>
        {
            lock (started) started.Add(e.TrackId);
        };
        p.StateChanged += (_, s) =>
        {
            if (s == PlaybackState.Stopped) ended.TrySetResult();
        };
        p.Play(a, 1);
        p.SetNext(b, 2);
        Assert.True(ended.Task.Wait(TimeSpan.FromSeconds(10)), "playback did not finish");
        lock (started) Assert.Equal([1L, 2L], started);
        Assert.Equal(PlaybackState.Stopped, p.State);
    }

    [Fact]
    public void PlayerReportsFailures()
    {
        using var p = new Player(new OutputOptions(OutputMode.NullFast));
        var failed = new TaskCompletionSource<TrackErrorEventArgs>();
        p.TrackFailed += (_, e) => failed.TrySetResult(e);
        p.Play(Path.Combine(_dir, "missing.mp3"), 9);
        Assert.True(failed.Task.Wait(TimeSpan.FromSeconds(5)));
        Assert.Equal(9, failed.Task.Result.TrackId);
    }

    [Fact]
    public void SpectrumAndLevelsAreAvailable()
    {
        using var p = new Player(new OutputOptions(OutputMode.Null, NullSampleRate: 48000));
        p.Play(Wav("s.wav", 48000, 48000, 1000), 1);
        Thread.Sleep(300);
        var bins = new float[64];
        p.GetSpectrum(bins);
        Assert.Contains(bins, v => v > 0.5f);
        Assert.True(p.GetLevels().PeakL > 0.1f);
        Assert.True(p.Position.Position > TimeSpan.Zero);
    }
}
