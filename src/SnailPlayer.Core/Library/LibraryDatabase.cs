using Microsoft.Data.Sqlite;

namespace SnailPlayer.Core.Library;

/// <summary>
/// SQLite store for tracks, play history and playlists, with FTS5 search.
/// One connection per instance; callers serialise access (the library service does).
/// </summary>
public sealed class LibraryDatabase : IDisposable
{
    private const int SchemaVersion = 4;
    private readonly SqliteConnection _db;

    public LibraryDatabase(string path)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        Migrate();
    }

    public void Dispose() => _db.Dispose();

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (version >= SchemaVersion) return;
        Exec("""
            CREATE TABLE IF NOT EXISTS tracks (
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                title TEXT NOT NULL DEFAULT '', artist TEXT NOT NULL DEFAULT '', album TEXT NOT NULL DEFAULT '',
                album_artist TEXT NOT NULL DEFAULT '', genre TEXT NOT NULL DEFAULT '', year INTEGER NOT NULL DEFAULT 0,
                track_no INTEGER NOT NULL DEFAULT 0, disc_no INTEGER NOT NULL DEFAULT 0, duration_ms INTEGER NOT NULL DEFAULT 0,
                codec TEXT NOT NULL DEFAULT '', sample_rate INTEGER NOT NULL DEFAULT 0, bits INTEGER NOT NULL DEFAULT 0,
                channels INTEGER NOT NULL DEFAULT 0, track_gain REAL, album_gain REAL, artwork TEXT NOT NULL DEFAULT '',
                added_at INTEGER NOT NULL, file_size INTEGER NOT NULL DEFAULT 0, file_mtime INTEGER NOT NULL DEFAULT 0,
                play_count INTEGER NOT NULL DEFAULT 0, last_played INTEGER
            );
            CREATE INDEX IF NOT EXISTS tracks_album ON tracks(album_artist, album, disc_no, track_no);
            CREATE VIRTUAL TABLE IF NOT EXISTS tracks_fts USING fts5(
                title, artist, album, album_artist, genre, content='tracks', content_rowid='id', tokenize='trigram');
            CREATE TRIGGER IF NOT EXISTS tracks_ai AFTER INSERT ON tracks BEGIN
                INSERT INTO tracks_fts(rowid, title, artist, album, album_artist, genre)
                VALUES (new.id, new.title, new.artist, new.album, new.album_artist, new.genre);
            END;
            CREATE TRIGGER IF NOT EXISTS tracks_ad AFTER DELETE ON tracks BEGIN
                INSERT INTO tracks_fts(tracks_fts, rowid, title, artist, album, album_artist, genre)
                VALUES ('delete', old.id, old.title, old.artist, old.album, old.album_artist, old.genre);
            END;
            CREATE TRIGGER IF NOT EXISTS tracks_au AFTER UPDATE ON tracks BEGIN
                INSERT INTO tracks_fts(tracks_fts, rowid, title, artist, album, album_artist, genre)
                VALUES ('delete', old.id, old.title, old.artist, old.album, old.album_artist, old.genre);
                INSERT INTO tracks_fts(rowid, title, artist, album, album_artist, genre)
                VALUES (new.id, new.title, new.artist, new.album, new.album_artist, new.genre);
            END;
            CREATE TABLE IF NOT EXISTS plays (
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                played_at INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS plays_time ON plays(played_at);
            CREATE TABLE IF NOT EXISTS playlists (
                id INTEGER PRIMARY KEY, name TEXT NOT NULL, created_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS playlist_items (
                playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                track_id INTEGER NOT NULL REFERENCES tracks(id) ON DELETE CASCADE,
                PRIMARY KEY (playlist_id, position)
            );
            """);
        // 2: songs removed from the library (the file stays; a rescan does not bring them back).
        if (version < 2) Exec("ALTER TABLE tracks ADD COLUMN removed INTEGER NOT NULL DEFAULT 0");
        // 3: a song without a cover no longer takes any picture from its folder, only one named as a cover. Every
        // song is read again once (the next scan sees them as changed), which also drops the pictures taken before.
        if (version is > 0 and < 3) Exec("UPDATE tracks SET file_mtime = 0");
        // 4: the library is what its folders hold; files opened directly are kept (history, playlists) but not in it.
        // Pictures chosen in the app for songs, playlists and artists.
        if (version < 4)
        {
            Exec("""
                ALTER TABLE tracks ADD COLUMN in_library INTEGER NOT NULL DEFAULT 1;
                ALTER TABLE tracks ADD COLUMN custom_artwork TEXT NOT NULL DEFAULT '';
                ALTER TABLE playlists ADD COLUMN artwork TEXT NOT NULL DEFAULT '';
                CREATE TABLE IF NOT EXISTS artist_artwork (name TEXT PRIMARY KEY COLLATE NOCASE, artwork TEXT NOT NULL);
                """);
        }
        Exec($"PRAGMA user_version = {SchemaVersion}");
    }

    // ---------------------------------------------------------------- tracks

    /// <summary>
    /// Inserts or updates a track by path; keeps play statistics, the added date and a picture chosen in the app.
    /// <paramref name="inLibrary"/>: from a library folder (a track already in the library stays in it either way).
    /// Returns the id.
    /// </summary>
    public long Upsert(Track t, bool inLibrary = true)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tracks (path, title, artist, album, album_artist, genre, year, track_no, disc_no, duration_ms,
                codec, sample_rate, bits, channels, track_gain, album_gain, artwork, added_at, file_size, file_mtime, in_library)
            VALUES ($path, $title, $artist, $album, $aa, $genre, $year, $tn, $dn, $dur, $codec, $sr, $bits, $ch, $tg, $ag,
                $art, $added, $size, $mtime, $lib)
            ON CONFLICT(path) DO UPDATE SET title=excluded.title, artist=excluded.artist, album=excluded.album,
                album_artist=excluded.album_artist, genre=excluded.genre, year=excluded.year, track_no=excluded.track_no,
                disc_no=excluded.disc_no, duration_ms=excluded.duration_ms, codec=excluded.codec,
                sample_rate=excluded.sample_rate, bits=excluded.bits, channels=excluded.channels,
                track_gain=excluded.track_gain, album_gain=excluded.album_gain, artwork=excluded.artwork,
                file_size=excluded.file_size, file_mtime=excluded.file_mtime, in_library=MAX(in_library, excluded.in_library)
            RETURNING id;
            """;
        var p = cmd.Parameters;
        p.AddWithValue("$lib", inLibrary ? 1 : 0);
        p.AddWithValue("$path", t.Path);
        p.AddWithValue("$title", t.Title);
        p.AddWithValue("$artist", t.Artist);
        p.AddWithValue("$album", t.Album);
        p.AddWithValue("$aa", t.AlbumArtist);
        p.AddWithValue("$genre", t.Genre);
        p.AddWithValue("$year", t.Year);
        p.AddWithValue("$tn", t.TrackNumber);
        p.AddWithValue("$dn", t.DiscNumber);
        p.AddWithValue("$dur", (long)t.Duration.TotalMilliseconds);
        p.AddWithValue("$codec", t.Codec);
        p.AddWithValue("$sr", t.SampleRate);
        p.AddWithValue("$bits", t.BitsPerSample);
        p.AddWithValue("$ch", t.Channels);
        p.AddWithValue("$tg", (object?)t.TrackGain ?? DBNull.Value);
        p.AddWithValue("$ag", (object?)t.AlbumGain ?? DBNull.Value);
        p.AddWithValue("$art", t.ArtworkKey);
        p.AddWithValue("$added", (t.AddedAt == default ? DateTimeOffset.UtcNow : t.AddedAt).ToUnixTimeMilliseconds());
        p.AddWithValue("$size", t.FileSize);
        p.AddWithValue("$mtime", t.FileModified.ToUnixTimeMilliseconds());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>(size, mtime, in the library) per path, to skip unchanged files when rescanning.</summary>
    public Dictionary<string, (long Size, long Mtime, bool InLibrary)> FileStamps()
    {
        var d = new Dictionary<string, (long, long, bool)>(StringComparer.OrdinalIgnoreCase);
        using var r = Query("SELECT path, file_size, file_mtime, in_library FROM tracks");
        while (r.Read()) d[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3) != 0);
        return d;
    }

    /// <summary>Known files (opened directly before) whose folder is now a library folder.</summary>
    public void JoinLibrary(IEnumerable<string> paths)
    {
        using var tx = _db.BeginTransaction();
        foreach (var p in paths) Exec("UPDATE tracks SET in_library = 1 WHERE path = $p", ("$p", p));
        tx.Commit();
    }

    public void RemoveByPaths(IEnumerable<string> paths)
    {
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "DELETE FROM tracks WHERE path = $p";
        var prm = cmd.Parameters.Add("$p", SqliteType.Text);
        foreach (var path in paths)
        {
            prm.Value = path;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public SqliteTransaction BeginTransaction() => _db.BeginTransaction();

    public IReadOnlyList<Track> AllTracks() => Tracks("SELECT * FROM tracks WHERE removed = 0 AND in_library = 1 ORDER BY album_artist COLLATE NOCASE, album COLLATE NOCASE, disc_no, track_no, title");

    /// <summary>
    /// Tracks outside every library folder leave the library (they were opened directly, or their folder was
    /// removed some other way); their history and playlist places stay.
    /// </summary>
    public void LeaveLibraryOutside(IReadOnlyList<string> roots)
    {
        var outside = new List<long>();
        using (var r = Query("SELECT id, path FROM tracks WHERE in_library = 1"))
        {
            while (r.Read())
                if (!roots.Any(root => r.GetString(1).StartsWith(root, StringComparison.OrdinalIgnoreCase))) outside.Add(r.GetInt64(0));
        }
        if (outside.Count == 0) return;
        using var tx = _db.BeginTransaction();
        foreach (var id in outside) Exec("UPDATE tracks SET in_library = 0 WHERE id = $id", ("$id", id));
        tx.Commit();
    }

    /// <summary>A picture chosen in the app for these songs ("" goes back to their own).</summary>
    public void SetCustomArtwork(IEnumerable<long> ids, string key)
    {
        using var tx = _db.BeginTransaction();
        foreach (var id in ids) Exec("UPDATE tracks SET custom_artwork = $k WHERE id = $id", ("$k", key), ("$id", id));
        tx.Commit();
    }

    /// <summary>Pictures chosen for artists, by name.</summary>
    public Dictionary<string, string> ArtistArtwork()
    {
        var d = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        using var r = Query("SELECT name, artwork FROM artist_artwork");
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    public void SetArtistArtwork(string name, string key)
    {
        if (key.Length == 0) Exec("DELETE FROM artist_artwork WHERE name = $n", ("$n", name));
        else Exec("INSERT INTO artist_artwork(name, artwork) VALUES ($n, $k) ON CONFLICT(name) DO UPDATE SET artwork = excluded.artwork", ("$n", name), ("$k", key));
    }

    /// <summary>Songs removed from the library, newest first by title (for restoring).</summary>
    public IReadOnlyList<Track> RemovedTracks() => Tracks("SELECT * FROM tracks WHERE removed = 1 ORDER BY artist COLLATE NOCASE, title COLLATE NOCASE");

    public void SetRemoved(IEnumerable<long> ids, bool removed)
    {
        using var tx = _db.BeginTransaction();
        foreach (var id in ids) Exec("UPDATE tracks SET removed = $r WHERE id = $id", ("$r", removed ? 1 : 0), ("$id", id));
        tx.Commit();
    }

    /// <summary>Paths of every track under a folder, removed ones included (folder removal deletes them all).</summary>
    public IReadOnlyList<string> PathsUnder(string root)
    {
        var list = new List<string>();
        using var r = Query("SELECT path FROM tracks WHERE path LIKE $p ESCAPE '\\'", ("$p", root.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public Track? TrackByPath(string path) => Tracks("SELECT * FROM tracks WHERE path = $p", ("$p", path)).FirstOrDefault();

    public Track? TrackById(long id) => Tracks("SELECT * FROM tracks WHERE id = $id", ("$id", id)).FirstOrDefault();

    public int TrackCount() => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM tracks"));

    /// <summary>Substring search over title/artist/album/genre (trigram FTS; 1–2 character queries fall back to LIKE).</summary>
    public IReadOnlyList<Track> Search(string query, int limit = 200)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        if (query.Length < 3)
        {
            return Tracks("""
                SELECT * FROM tracks WHERE removed = 0 AND in_library = 1 AND (title LIKE $q OR artist LIKE $q OR album LIKE $q OR album_artist LIKE $q)
                ORDER BY play_count DESC, title LIMIT $n
                """, ("$q", "%" + query + "%"), ("$n", limit));
        }
        var fts = string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => "\"" + w.Replace("\"", "\"\"") + "\""));
        return Tracks("""
            SELECT t.* FROM tracks_fts f JOIN tracks t ON t.id = f.rowid
            WHERE tracks_fts MATCH $q AND t.removed = 0 AND t.in_library = 1 ORDER BY bm25(tracks_fts), t.play_count DESC LIMIT $n
            """, ("$q", fts), ("$n", limit));
    }

    // ---------------------------------------------------------------- history

    public void RecordPlay(long trackId, DateTimeOffset at)
    {
        using var tx = _db.BeginTransaction();
        Exec("INSERT INTO plays(track_id, played_at) VALUES ($id, $at)", ("$id", trackId), ("$at", at.ToUnixTimeMilliseconds()));
        Exec("UPDATE tracks SET play_count = play_count + 1, last_played = $at WHERE id = $id", ("$id", trackId), ("$at", at.ToUnixTimeMilliseconds()));
        tx.Commit();
    }

    public IReadOnlyList<Track> RecentlyPlayed(int limit = 30) =>
        Tracks("SELECT * FROM tracks WHERE last_played IS NOT NULL AND removed = 0 ORDER BY last_played DESC LIMIT $n", ("$n", limit));

    public IReadOnlyList<Track> RecentlyAdded(int limit = 30) =>
        Tracks("SELECT * FROM tracks WHERE removed = 0 AND in_library = 1 ORDER BY added_at DESC LIMIT $n", ("$n", limit));

    /// <summary>"あの日の一曲": the tracks played most within ±3 days of this date, one year (or more) ago.</summary>
    public IReadOnlyList<Track> OnThisDay(DateTimeOffset today, int limit = 5)
    {
        var from = today.AddYears(-1).AddDays(-3).ToUnixTimeMilliseconds();
        var to = today.AddYears(-1).AddDays(3).ToUnixTimeMilliseconds();
        return Tracks("""
            SELECT t.* FROM plays p JOIN tracks t ON t.id = p.track_id
            WHERE p.played_at BETWEEN $from AND $to AND t.removed = 0
            GROUP BY t.id ORDER BY COUNT(*) DESC LIMIT $n
            """, ("$from", from), ("$to", to), ("$n", limit));
    }

    // ---------------------------------------------------------------- playlists

    public long CreatePlaylist(string name) =>
        Convert.ToInt64(Scalar("INSERT INTO playlists(name, created_at) VALUES ($n, $t) RETURNING id", ("$n", name), ("$t", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));

    public void SetArtwork(long trackId, string key) => Exec("UPDATE tracks SET artwork = $k WHERE id = $id", ("$k", key), ("$id", trackId));

    public void RenamePlaylist(long id, string name) => Exec("UPDATE playlists SET name = $n WHERE id = $id", ("$n", name), ("$id", id));

    public void DeletePlaylist(long id) => Exec("DELETE FROM playlists WHERE id = $id", ("$id", id));

    public void SetPlaylistArtwork(long id, string key) => Exec("UPDATE playlists SET artwork = $k WHERE id = $id", ("$k", key), ("$id", id));

    public IReadOnlyList<Playlist> Playlists()
    {
        var list = new List<Playlist>();
        using var r = Query("""
            SELECT p.id, p.name, p.created_at,
                   (SELECT COUNT(*) FROM playlist_items i JOIN tracks t ON t.id = i.track_id WHERE i.playlist_id = p.id AND t.removed = 0),
                   p.artwork,
                   (SELECT CASE WHEN t.custom_artwork <> '' THEN t.custom_artwork ELSE t.artwork END
                    FROM playlist_items i JOIN tracks t ON t.id = i.track_id
                    WHERE i.playlist_id = p.id AND t.removed = 0 AND (t.custom_artwork <> '' OR t.artwork <> '')
                    ORDER BY i.position LIMIT 1)
            FROM playlists p ORDER BY p.name COLLATE NOCASE
            """);
        while (r.Read())
        {
            var custom = r.GetString(4);
            var first = r.IsDBNull(5) ? "" : r.GetString(5);
            list.Add(new Playlist(r.GetInt64(0), r.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)), r.GetInt32(3),
                custom.Length > 0 ? custom : first, custom));
        }
        return list;
    }

    public IReadOnlyList<Track> PlaylistTracks(long id) =>
        Tracks("SELECT t.* FROM playlist_items i JOIN tracks t ON t.id = i.track_id WHERE i.playlist_id = $id AND t.removed = 0 ORDER BY i.position", ("$id", id));

    public void SetPlaylistTracks(long id, IEnumerable<long> trackIds)
    {
        using var tx = _db.BeginTransaction();
        Exec("DELETE FROM playlist_items WHERE playlist_id = $id", ("$id", id));
        var pos = 0;
        foreach (var t in trackIds)
            Exec("INSERT INTO playlist_items(playlist_id, position, track_id) VALUES ($id, $pos, $t)", ("$id", id), ("$pos", pos++), ("$t", t));
        tx.Commit();
    }

    /// <summary>Appends tracks to the end of a playlist.</summary>
    public void AddPlaylistTracks(long id, IEnumerable<long> trackIds)
    {
        using var tx = _db.BeginTransaction();
        var pos = Convert.ToInt64(Scalar("SELECT COALESCE(MAX(position) + 1, 0) FROM playlist_items WHERE playlist_id = $id", ("$id", id)));
        foreach (var t in trackIds)
            Exec("INSERT INTO playlist_items(playlist_id, position, track_id) VALUES ($id, $pos, $t)", ("$id", id), ("$pos", pos++), ("$t", t));
        tx.Commit();
    }

    // ---------------------------------------------------------------- helpers

    private IReadOnlyList<Track> Tracks(string sql, params (string, object)[] args)
    {
        var list = new List<Track>();
        using var r = Query(sql, args);
        while (r.Read()) list.Add(ReadTrack(r));
        return list;
    }

    private static Track ReadTrack(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(r.GetOrdinal("id")),
        Path = r.GetString(r.GetOrdinal("path")),
        Title = r.GetString(r.GetOrdinal("title")),
        Artist = r.GetString(r.GetOrdinal("artist")),
        Album = r.GetString(r.GetOrdinal("album")),
        AlbumArtist = r.GetString(r.GetOrdinal("album_artist")),
        Genre = r.GetString(r.GetOrdinal("genre")),
        Year = r.GetInt32(r.GetOrdinal("year")),
        TrackNumber = r.GetInt32(r.GetOrdinal("track_no")),
        DiscNumber = r.GetInt32(r.GetOrdinal("disc_no")),
        Duration = TimeSpan.FromMilliseconds(r.GetInt64(r.GetOrdinal("duration_ms"))),
        Codec = r.GetString(r.GetOrdinal("codec")),
        SampleRate = r.GetInt32(r.GetOrdinal("sample_rate")),
        BitsPerSample = r.GetInt32(r.GetOrdinal("bits")),
        Channels = r.GetInt32(r.GetOrdinal("channels")),
        TrackGain = r.IsDBNull(r.GetOrdinal("track_gain")) ? null : (float)r.GetDouble(r.GetOrdinal("track_gain")),
        AlbumGain = r.IsDBNull(r.GetOrdinal("album_gain")) ? null : (float)r.GetDouble(r.GetOrdinal("album_gain")),
        ArtworkKey = r.GetString(r.GetOrdinal("custom_artwork")) is { Length: > 0 } custom ? custom : r.GetString(r.GetOrdinal("artwork")),
        CustomArtworkKey = r.GetString(r.GetOrdinal("custom_artwork")),
        AddedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("added_at"))),
        FileSize = r.GetInt64(r.GetOrdinal("file_size")),
        FileModified = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("file_mtime"))),
        PlayCount = r.GetInt32(r.GetOrdinal("play_count")),
        LastPlayed = r.IsDBNull(r.GetOrdinal("last_played")) ? null : DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(r.GetOrdinal("last_played"))),
    };

    private SqliteDataReader Query(string sql, params (string, object)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        return cmd.ExecuteReader(System.Data.CommandBehavior.Default);
    }

    private object? Scalar(string sql, params (string, object)[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        return cmd.ExecuteScalar();
    }

    private void Exec(string sql, params (string, object)[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        cmd.ExecuteNonQuery();
    }
}
