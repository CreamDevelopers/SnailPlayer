using SnailPlayer.Core;
using SnailPlayer.Core.Kt3;
using SnailPlayer.Core.Library;
using SnailPlayer.Core.Lyrics;
using SnailPlayer.Core.Playback;
using SnailPlayer.Core.Theme;

namespace SnailPlayer.Core.Tests;

public class FolderArtworkTests
{
    [Fact]
    public void OnlyAnImageNamedAsACoverIsTaken()
    {
        var dir = Path.Combine(Path.GetTempPath(), "yks-folderart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // A download folder: pictures, none of them the song's cover.
            File.WriteAllBytes(Path.Combine(dir, "screenshot.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(dir, "IMG_0001.jpg"), [1, 2, 3]);
            Assert.Null(ArtworkStore.FindFolderImage(dir));
            File.WriteAllBytes(Path.Combine(dir, "Folder.jpg"), [1, 2, 3]);
            Assert.EndsWith("Folder.jpg", ArtworkStore.FindFolderImage(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class PlayQueueTests
{
    private static List<Track> Tracks(int n) => Enumerable.Range(0, n).Select(i => new Track { Path = $"C:\\m\\{i}.flac", Title = $"t{i}" }).ToList();

    [Fact]
    public void AdvancesInOrderAndStopsAtTheEnd()
    {
        var q = new PlayQueue();
        q.Replace(Tracks(3));
        Assert.Equal(0, q.CurrentIndex);
        Assert.Equal(1, q.PeekNext());
        Assert.True(q.AdvanceNatural());
        Assert.True(q.AdvanceNatural());
        Assert.Equal(-1, q.PeekNext());
        Assert.False(q.AdvanceNatural());
    }

    [Fact]
    public void RepeatAllWrapsAndRepeatOneStays()
    {
        var q = new PlayQueue();
        q.Replace(Tracks(2), 1);
        q.Repeat = RepeatMode.All;
        Assert.Equal(0, q.PeekNext());
        q.Repeat = RepeatMode.One;
        Assert.Equal(1, q.PeekNext());
        Assert.True(q.AdvanceNatural());
        Assert.Equal(1, q.CurrentIndex);
        Assert.True(q.Next() || q.Repeat == RepeatMode.One);
    }

    [Fact]
    public void ShuffleKeepsCurrentFirstAndVisitsEverythingOnce()
    {
        var q = new PlayQueue(seed: 7);
        q.Replace(Tracks(20), 5);
        q.SetShuffle(true);
        Assert.Equal(5, q.CurrentIndex);
        var seen = new HashSet<int> { q.CurrentIndex };
        while (q.AdvanceNatural()) Assert.True(seen.Add(q.CurrentIndex));
        Assert.Equal(20, seen.Count);
    }

    [Fact]
    public void InsertNextAndRemoveKeepTheCurrentTrack()
    {
        var q = new PlayQueue();
        q.Replace(Tracks(3), 1);
        q.InsertNext([new Track { Path = "x.flac" }]);
        Assert.Equal("x.flac", q.Items[q.PeekNext()].Path);
        q.RemoveAt(0);
        Assert.Equal("t1", q.Current!.Title);
    }
}

public class LyricsTests
{
    [Fact]
    public void ParsesLrcWithMultipleStampsAndOffset()
    {
        var doc = LyricsLoader.ParseLrc("[ti:Song]\n[offset:+500]\n[00:01.00][00:10.50]サビ\n[00:05.25]Aメロ\n", "LRC");
        Assert.True(doc.IsSynced);
        Assert.Equal(3, doc.Primary.Count);
        Assert.Equal(TimeSpan.FromSeconds(0.5), doc.Primary[0].Time);
        Assert.Equal("Aメロ", doc.Primary[1].Text);
        Assert.Equal(1, doc.IndexAt(TimeSpan.FromSeconds(6)));
        Assert.Equal(-1, doc.IndexAt(TimeSpan.FromSeconds(0.1)));
        Assert.InRange(doc.ProgressAt(TimeSpan.FromSeconds(7.375)), 0.49, 0.51);
    }

    [Fact]
    public void PlainTextIsUnsynced()
    {
        var doc = LyricsLoader.ParseLrc("line one\nline two", "Tag");
        Assert.False(doc.IsSynced);
        Assert.Equal(2, doc.Primary.Count);
    }
}

public class Kt3TimingTests
{
    [Fact]
    public void BeatsFollowBpmOffsetAndDownbeat()
    {
        var t = new Kt3Timing("""{"bpm":120,"bpmOffset":0.5,"bpmBeats":4,"bpmDownbeat":1}""", []);
        var b = t.BeatAt(TimeSpan.FromSeconds(0.5 + 0.25));  // half a beat after the first beat
        Assert.Equal(0, b.Index);
        Assert.Equal(0.5, b.Phase, 6);
        Assert.False(b.IsDownbeat);
        Assert.True(t.BeatAt(TimeSpan.FromSeconds(1.0)).IsDownbeat);  // beat 1 is the downbeat
        Assert.True(t.BeatAt(TimeSpan.FromSeconds(3.0)).IsDownbeat);  // beat 5
    }

    [Fact]
    public void BeatMapChangesMeterAndTempo()
    {
        var t = new Kt3Timing("""{"bpm":120,"bpmOffset":0,"beatMap":[{"t":4.0,"beats":3,"bpm":60}]}""", []);
        var b = t.BeatAt(TimeSpan.FromSeconds(5.5));
        Assert.Equal(60, b.Bpm);
        Assert.Equal(8 + 1, b.Index);  // 8 beats before t=4, then one more at 60 bpm
        Assert.True(t.BeatAt(TimeSpan.FromSeconds(7.0)).IsDownbeat);  // 3 beats after the new bar
    }

    [Fact]
    public void ChorusFlashesOnItsBeatsOnly()
    {
        var t = new Kt3Timing("""{"bpm":120,"chorusSections":[{"start":10,"end":20,"bpm":120,"offset":10}]}""", []);
        Assert.Equal(0, t.ChorusFlash(TimeSpan.FromSeconds(5)));
        Assert.True(t.ChorusFlash(TimeSpan.FromSeconds(10.5)) > 0.95);
        Assert.True(t.ChorusFlash(TimeSpan.FromSeconds(10.75)) < 0.2);
    }

    [Fact]
    public void SparksAreReportedOnceBetweenFrames()
    {
        var t = new Kt3Timing("{}", [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2.5)]);
        Assert.Equal([1.0], t.SparksBetween(TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(1)).ToArray());
        Assert.Empty(t.SparksBetween(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1.5)));
        Assert.Equal([2.0, 2.5], t.SparksBetween(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(3)).ToArray());
    }

    [Fact]
    public void BrokenMetaIsHarmless() => Assert.False(new Kt3Timing("{not json", []).HasTempo);
}

public class ColorExtractorTests
{
    private static byte[] Image(int w, int h, Func<int, int, Rgb> f)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var c = f(x, y);
            var i = (y * w + x) * 4;
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (c.B, c.G, c.R, 255);
        }
        return px;
    }

    [Fact]
    public void FindsTheVividAccentOnADarkCover()
    {
        // Mostly navy with a red stripe.
        var px = Image(200, 200, (x, y) => x < 40 ? new Rgb(220, 30, 40) : new Rgb(15, 20, 60));
        var p = ColorExtractor.Extract(px, 200, 200);
        Assert.True(p.Accent.R > p.Accent.B, $"accent {p.Accent}");
        Assert.True(Rgb.Contrast(p.Background, p.Text) >= 4.5);
        Assert.True(p.Background.Luminance < 0.08);
        Assert.InRange(p.Blobs.Count, 3, 5);
    }

    [Fact]
    public void IsDeterministic()
    {
        var rnd = new Random(3);
        var px = Image(64, 64, (_, _) => new Rgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256)));
        Assert.Equal(ColorExtractor.Extract(px, 64, 64), ColorExtractor.Extract(px, 64, 64), PaletteComparer.Instance);
    }

    [Fact]
    public void GreyCoverStillGetsATint()
    {
        var p = ColorExtractor.Extract(Image(32, 32, (_, _) => new Rgb(128, 128, 128)), 32, 32);
        Assert.False(p.Accent.R == p.Accent.G && p.Accent.G == p.Accent.B);
    }

    private sealed class PaletteComparer : IEqualityComparer<Palette>
    {
        public static readonly PaletteComparer Instance = new();
        public bool Equals(Palette? a, Palette? b) => a!.Accent == b!.Accent && a.Background == b.Background && a.Blobs.SequenceEqual(b.Blobs);
        public int GetHashCode(Palette p) => p.Accent.GetHashCode();
    }
}

public sealed class LibraryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yks-core-" + Guid.NewGuid().ToString("N"));

    public LibraryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static void Wav(string path, int frames = 4800)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8);
        w.Write(36 + frames * 4);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)2);
        w.Write(48000);
        w.Write(48000 * 4);
        w.Write((short)4);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(frames * 4);
        w.Write(new byte[frames * 4]);
    }

    [Fact]
    public void DatabaseSearchHistoryAndPlaylists()
    {
        using var db = new LibraryDatabase(Path.Combine(_dir, "t.db"));
        var a = db.Upsert(new Track { Path = @"C:\m\a.flac", Title = "夕焼けのうた", Artist = "YKS", Album = "Dusk" });
        var b = db.Upsert(new Track { Path = @"C:\m\b.flac", Title = "Morning", Artist = "Other", Album = "Dawn" });
        Assert.Equal(a, db.Upsert(new Track { Path = @"C:\M\A.FLAC", Title = "夕焼けのうた (Remaster)", Artist = "YKS", Album = "Dusk" }));
        Assert.Equal(2, db.TrackCount());
        Assert.Single(db.Search("夕焼け"));
        Assert.Single(db.Search("morn"));
        Assert.Single(db.Search("YK"));  // short query path
        db.RecordPlay(b, DateTimeOffset.UtcNow);
        Assert.Equal(1, db.TrackById(b)!.PlayCount);
        Assert.Equal(b, db.RecentlyPlayed()[0].Id);
        var pl = db.CreatePlaylist("夜");
        db.SetPlaylistTracks(pl, [b, a]);
        Assert.Equal([b, a], db.PlaylistTracks(pl).Select(t => t.Id).ToArray());
        Assert.Equal(2, db.Playlists()[0].TrackCount);
    }

    [Fact]
    public async Task ScanFindsFilesGroupsAlbumsAndForgetsDeletedOnes()
    {
        var music = Path.Combine(_dir, "music");
        Wav(Path.Combine(music, "Album A", "01.wav"));
        Wav(Path.Combine(music, "Album A", "02.wav"));
        Wav(Path.Combine(music, "Album B", "x.wav"));
        File.WriteAllBytes(Path.Combine(music, "Album A", "cover.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 1, 2, 3]);
        using var lib = new LibraryService(new AppPaths(Path.Combine(_dir, "data")));
        await lib.ScanAsync([music]);
        Assert.Equal(3, lib.Tracks.Count);
        Assert.Equal(2, lib.Albums.Count);
        var a = lib.Albums.Single(x => x.Title == "Album A");
        Assert.NotEqual("", a.ArtworkKey);
        Assert.NotNull(lib.Artwork.Path(a.ArtworkKey));
        Assert.Equal("WAV", lib.Tracks[0].Codec);
        Assert.Equal(0.1, lib.Tracks[0].Duration.TotalSeconds, 3);

        File.Delete(Path.Combine(music, "Album B", "x.wav"));
        await lib.ScanAsync([music]);
        Assert.Equal(2, lib.Tracks.Count);
        Assert.Single(lib.Albums);
    }

    [Fact]
    public async Task RemovedSongsStayOutOfTheLibraryUntilRestored()
    {
        var music = Path.Combine(_dir, "music-rm");
        var keep = Path.Combine(music, "keep.wav");
        var gone = Path.Combine(music, "gone.wav");
        Wav(keep);
        Wav(gone);
        using var lib = new LibraryService(new AppPaths(Path.Combine(_dir, "data-rm")));
        await lib.ScanAsync([music]);
        var target = lib.Tracks.Single(t => t.Path == gone);
        var playlist = lib.CreatePlaylist("p", lib.Tracks);

        lib.Remove([target.Id]);
        Assert.True(File.Exists(gone));  // the file is never touched
        Assert.DoesNotContain(lib.Tracks, t => t.Path == gone);
        Assert.Empty(lib.Search("gone"));
        Assert.Single(lib.PlaylistTracks(playlist));
        Assert.DoesNotContain(lib.RecentlyAdded(), t => t.Path == gone);
        Assert.Equal(target.Id, Assert.Single(lib.RemovedTracks()).Id);

        await lib.ScanAsync([music]);  // a rescan does not bring it back
        Assert.DoesNotContain(lib.Tracks, t => t.Path == gone);

        lib.Restore([target.Id]);
        Assert.Contains(lib.Tracks, t => t.Path == gone);
        Assert.Equal(2, lib.PlaylistTracks(playlist).Count);  // back in its playlist too
        Assert.Empty(lib.RemovedTracks());

        lib.Remove([target.Id]);
        lib.Open([gone]);  // opening it plays it, but does not put it back
        Assert.DoesNotContain(lib.Tracks, t => t.Path == gone);
    }

    [Fact]
    public async Task OpenedFilesAreRememberedButStayOutOfTheLibrary()
    {
        var music = Path.Combine(_dir, "music-open");
        var elsewhere = Path.Combine(_dir, "elsewhere");
        Wav(Path.Combine(music, "in.wav"));
        var loose = Path.Combine(elsewhere, "loose.wav");
        Wav(loose);
        using var lib = new LibraryService(new AppPaths(Path.Combine(_dir, "data-open")));
        await lib.ScanAsync([music]);

        var opened = Assert.Single(lib.Open([loose]));
        Assert.NotEqual(0, opened.Id);
        Assert.DoesNotContain(lib.Tracks, t => t.Path == loose);
        Assert.Empty(lib.Search("loose"));
        lib.RecordPlay(opened);
        Assert.Contains(lib.RecentlyPlayed(), t => t.Path == loose);
        var playlist = lib.CreatePlaylist("p", [opened]);
        Assert.Single(lib.PlaylistTracks(playlist));

        // Its folder becoming a library folder brings it in; no longer being one takes it out again (also what was
        // added outside the folders by older versions, which put every opened file in the library).
        await lib.ScanAsync([music, elsewhere]);
        Assert.Contains(lib.Tracks, t => t.Path == loose);
        await lib.ScanAsync([music]);
        Assert.Equal(Path.Combine(music, "in.wav"), Assert.Single(lib.Tracks).Path);
        Assert.Single(lib.PlaylistTracks(playlist));

        // A file that is gone is forgotten everywhere.
        lib.Forget(opened);
        Assert.DoesNotContain(lib.Tracks, t => t.Path == loose);
        Assert.Empty(lib.PlaylistTracks(playlist));
    }

    [Fact]
    public void SettingsSurviveBrokenFiles()
    {
        var path = Path.Combine(_dir, "settings.json");
        var store = new SettingsStore(path);
        var s = store.Load();
        s.Volume = 0.3;
        s.Repeat = RepeatMode.All;
        store.Save(s);
        Assert.Equal(RepeatMode.All, store.Load().Repeat);
        File.WriteAllText(path, "{ broken");
        Assert.Equal(0.8, store.Load().Volume);
        Assert.True(File.Exists(path + ".broken"));
    }
}

public sealed class ArtworkConcurrencyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yks-art-" + Guid.NewGuid().ToString("N"));

    public ArtworkConcurrencyTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void SameCoverFromManyThreadsIsStoredOnce()
    {
        var store = new ArtworkStore(_dir);
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 9, 9, 9, 9];
        var keys = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.For(0, 64, _ => keys.Add(store.Put(png)));
        Assert.Single(keys.Distinct());
        Assert.Single(Directory.GetFiles(_dir));
    }
}
