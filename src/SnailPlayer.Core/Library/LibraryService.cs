namespace SnailPlayer.Core.Library;

public readonly record struct ScanProgress(int Done, int Total, string Current);

/// <summary>
/// Thread-safe façade over the database: scanning, grouping into albums/artists, search, history, playlists.
/// Keeps an in-memory snapshot of all tracks for fast UI queries.
/// </summary>
public sealed class LibraryService : IDisposable
{
    private readonly LibraryDatabase _db;
    private readonly MetadataReader _reader;
    private readonly Lock _lock = new();
    private IReadOnlyList<Track> _tracks = [];
    private IReadOnlyList<Album> _albums = [];

    public LibraryService(AppPaths paths)
    {
        _db = new LibraryDatabase(paths.Database);
        Artwork = new ArtworkStore(paths.ArtworkDir);
        _reader = new MetadataReader(Artwork);
        Reload();
    }

    public ArtworkStore Artwork { get; }

    /// <summary>Raised (on a worker thread) after the library content changed.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<Track> Tracks
    {
        get
        {
            lock (_lock) return _tracks;
        }
    }

    public IReadOnlyList<Album> Albums
    {
        get
        {
            lock (_lock) return _albums;
        }
    }

    private Dictionary<string, string> _artistArt = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Artists with the picture chosen for them, otherwise their first album's cover.</summary>
    public IReadOnlyList<ArtistSummary> Artists
    {
        get
        {
            Dictionary<string, string> art;
            lock (_lock) art = _artistArt;
            return Albums.GroupBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new ArtistSummary(g.Key, g.Count(), g.Sum(a => a.Tracks.Count),
                    art.TryGetValue(g.Key, out var chosen) ? chosen : g.Select(a => a.ArtworkKey).FirstOrDefault(k => k != "") ?? ""))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// The library is what its folders hold: adds new and changed files under them, removes vanished ones, and
    /// takes out of it whatever lies outside every folder.
    /// </summary>
    public async Task ScanAsync(IEnumerable<string> folders, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            var files = folders.Where(Directory.Exists)
                .SelectMany(f => Directory.EnumerateFiles(f, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                .Where(MetadataReader.IsAudioFile)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Dictionary<string, (long Size, long Mtime, bool InLibrary)> stamps;
            lock (_lock) stamps = _db.FileStamps();

            var changed = files.Where(f =>
            {
                var fi = new FileInfo(f);
                return !stamps.TryGetValue(f, out var s) || s.Size != fi.Length || s.Mtime != new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
            }).ToList();
            var joining = files.Where(f => stamps.TryGetValue(f, out var s) && !s.InLibrary).Except(changed, StringComparer.OrdinalIgnoreCase).ToList();

            var read = new Track[changed.Count];
            var done = 0;
            Parallel.For(0, changed.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, i =>
            {
                read[i] = _reader.Read(changed[i]);
                var n = Interlocked.Increment(ref done);
                if (n % 16 == 0 || n == changed.Count) progress?.Report(new ScanProgress(n, changed.Count, changed[i]));
            });

            var present = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            var roots = folders.Select(f => Path.GetFullPath(f).TrimEnd('\\') + "\\").ToList();
            var gone = stamps.Keys.Where(p => !present.Contains(p) && roots.Any(r => p.StartsWith(r, StringComparison.OrdinalIgnoreCase))).ToList();
            lock (_lock)
            {
                using (var tx = _db.BeginTransaction())
                {
                    foreach (var t in read) _db.Upsert(t);
                    tx.Commit();
                }
                if (gone.Count > 0) _db.RemoveByPaths(gone);
                if (joining.Count > 0) _db.JoinLibrary(joining);
                if (roots.Count > 0) _db.LeaveLibraryOutside(roots);
            }
            Reload();
        }, ct);
    }

    /// <summary>
    /// Files opened directly (drag & drop, "open with", a playlist's "add files"): known from now on, so their plays
    /// are remembered and they can go into playlists, but they do not join the library (only its folders do).
    /// </summary>
    public IReadOnlyList<Track> Open(IEnumerable<string> paths)
    {
        var opened = new List<Track>();
        foreach (var p in paths.Where(MetadataReader.IsAudioFile))
        {
            var t = _reader.Read(p);
            lock (_lock)
            {
                var id = _db.Upsert(t, inLibrary: false);
                t = _db.TrackById(id) ?? t with { Id = id };  // with a picture chosen for it before
            }
            opened.Add(t);
        }
        return opened;
    }

    /// <summary>A song whose file is gone: out of the library, the history and the playlists.</summary>
    public void Forget(Track t)
    {
        lock (_lock) _db.RemoveByPaths([t.Path]);
        Reload();
    }

    /// <summary>A picture chosen in the app for these songs (an album: all its songs); "" goes back to their own.</summary>
    public void SetCustomArtwork(IEnumerable<Track> tracks, string key)
    {
        lock (_lock) _db.SetCustomArtwork(tracks.Where(t => t.Id != 0).Select(t => t.Id).ToList(), key);
        Reload();
    }

    /// <summary>A picture chosen for an artist; "" goes back to their first album's cover.</summary>
    public void SetArtistArtwork(string name, string key)
    {
        lock (_lock) _db.SetArtistArtwork(name, key);
        Reload();
    }

    public bool HasArtistArtwork(string name)
    {
        lock (_lock) return _artistArt.ContainsKey(name);
    }

    /// <summary>Forgets every track under <paramref name="folder"/> (the files stay on disk).</summary>
    public void RemoveFolder(string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        lock (_lock) _db.RemoveByPaths(_db.PathsUnder(root));
        Reload();
    }

    public Track? Find(string path)
    {
        lock (_lock) return _db.TrackByPath(path);
    }

    public IReadOnlyList<Track> Search(string q)
    {
        lock (_lock) return _db.Search(q);
    }

    /// <summary>
    /// Removes songs from the library without touching their files: they leave the library, Home, search and
    /// playlists, and a rescan does not bring them back. <see cref="Restore"/> undoes it.
    /// </summary>
    public void Remove(IEnumerable<long> ids)
    {
        lock (_lock) _db.SetRemoved(ids.Where(id => id > 0).ToList(), true);
        Reload();
    }

    public void Restore(IEnumerable<long> ids)
    {
        lock (_lock) _db.SetRemoved(ids.Where(id => id > 0).ToList(), false);
        Reload();
    }

    public IReadOnlyList<Track> RemovedTracks()
    {
        lock (_lock) return _db.RemovedTracks();
    }

    public Track? FindById(long id)
    {
        lock (_lock) return _db.TrackById(id);
    }

    /// <summary>All tracks, or a search when <paramref name="text"/> is given, one page at a time.</summary>
    public IReadOnlyList<Track> Query(string? text, int limit, int offset)
    {
        lock (_lock)
        {
            var all = string.IsNullOrWhiteSpace(text) ? _db.AllTracks() : _db.Search(text, offset + limit);
            return all.Skip(offset).Take(limit).ToList();
        }
    }

    /// <summary>A cover found later (e.g. by a metadata extension) for a track without one.</summary>
    public void SetArtwork(long trackId, string key)
    {
        if (trackId == 0) return;
        lock (_lock) _db.SetArtwork(trackId, key);
    }

    /// <summary>
    /// A still from the video of a song without a picture (one read before stills were taken), kept as its own
    /// picture. Its key, or "" when the song has no video, or none that decodes here. Takes a moment: not on the UI
    /// thread.
    /// </summary>
    public string TakeStill(Track t, Interop.Kt3Video? kt4Video)
    {
        if (t.ArtworkKey.Length > 0 || MetadataReader.VideoOf(t.Path, kt4Video) is not { } video) return "";
        var key = _reader.Still(video, t.Duration);
        if (key.Length == 0 || t.Id == 0) return key;
        lock (_lock) _db.SetArtwork(t.Id, key);
        Reload();
        return key;
    }

    public void RecordPlay(Track t)
    {
        if (t.Id == 0) return;
        lock (_lock) _db.RecordPlay(t.Id, DateTimeOffset.UtcNow);
    }

    public IReadOnlyList<Track> RecentlyPlayed(int n = 24)
    {
        lock (_lock) return _db.RecentlyPlayed(n);
    }

    public IReadOnlyList<Track> RecentlyAdded(int n = 24)
    {
        lock (_lock) return _db.RecentlyAdded(n);
    }

    public IReadOnlyList<Track> OnThisDay()
    {
        lock (_lock) return _db.OnThisDay(DateTimeOffset.Now);
    }

    public IReadOnlyList<Playlist> Playlists()
    {
        lock (_lock) return _db.Playlists();
    }

    public IReadOnlyList<Track> PlaylistTracks(long id)
    {
        lock (_lock) return _db.PlaylistTracks(id);
    }

    public long CreatePlaylist(string name, IEnumerable<Track> tracks)
    {
        lock (_lock)
        {
            var id = _db.CreatePlaylist(name);
            _db.SetPlaylistTracks(id, tracks.Where(t => t.Id != 0).Select(t => t.Id));
            return id;
        }
    }

    public void SetPlaylistTracks(long id, IEnumerable<Track> tracks)
    {
        lock (_lock) _db.SetPlaylistTracks(id, tracks.Where(t => t.Id != 0).Select(t => t.Id));
    }

    public void AddToPlaylist(long id, IEnumerable<Track> tracks)
    {
        lock (_lock) _db.AddPlaylistTracks(id, tracks.Where(t => t.Id != 0).Select(t => t.Id).ToList());
    }

    /// <summary>A picture chosen for a playlist; "" goes back to its first song's.</summary>
    public void SetPlaylistArtwork(long id, string key)
    {
        lock (_lock) _db.SetPlaylistArtwork(id, key);
    }

    public void RenamePlaylist(long id, string name)
    {
        lock (_lock) _db.RenamePlaylist(id, name);
    }

    public void DeletePlaylist(long id)
    {
        lock (_lock) _db.DeletePlaylist(id);
    }

    public void Dispose() => _db.Dispose();

    private void Reload()
    {
        IReadOnlyList<Track> tracks;
        Dictionary<string, string> artistArt;
        lock (_lock)
        {
            tracks = _db.AllTracks();
            artistArt = _db.ArtistArtwork();
        }
        var albums = GroupAlbums(tracks);
        lock (_lock)
        {
            _tracks = tracks;
            _albums = albums;
            _artistArt = artistArt;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal static IReadOnlyList<Album> GroupAlbums(IEnumerable<Track> tracks) =>
        tracks.GroupBy(t => t.AlbumKey)
            .Select(g =>
            {
                var ordered = g.OrderBy(t => t.DiscNumber).ThenBy(t => t.TrackNumber).ThenBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
                var first = ordered[0];
                var title = string.IsNullOrWhiteSpace(first.Album) ? Path.GetFileName(Path.GetDirectoryName(first.Path) ?? "") : first.Album;
                return new Album(g.Key, title, first.DisplayAlbumArtist, ordered.Max(t => t.Year),
                    ordered.Select(t => t.ArtworkKey).FirstOrDefault(k => k != "") ?? "", ordered);
            })
            .OrderBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Year)
            .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
}
