namespace SnailPlayer.Core;

/// <summary>
/// A song known to the app: in the library (from its folders), or a file opened directly (kept for the history and
/// playlists, not shown in the library). Id 0 for one not stored at all.
/// </summary>
public sealed record Track
{
    public long Id { get; init; }
    public required string Path { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumArtist { get; init; } = "";
    public string Genre { get; init; } = "";
    public int Year { get; init; }
    public int TrackNumber { get; init; }
    public int DiscNumber { get; init; }
    public TimeSpan Duration { get; init; }
    public string Codec { get; init; } = "";
    public int SampleRate { get; init; }
    public int BitsPerSample { get; init; }
    public int Channels { get; init; }
    /// <summary>ReplayGain track gain in dB, if tagged.</summary>
    public float? TrackGain { get; init; }
    public float? AlbumGain { get; init; }
    /// <summary>
    /// Key of the cached artwork (see <see cref="Library.ArtworkStore"/>), empty when none: the picture chosen in the
    /// app (<see cref="CustomArtworkKey"/>) when there is one, otherwise the file's own.
    /// </summary>
    public string ArtworkKey { get; init; } = "";
    /// <summary>The picture chosen in the app, "" when none (a rescan keeps it).</summary>
    public string CustomArtworkKey { get; init; } = "";
    /// <summary>The picture shown for it: its artwork, or else a gradient of its album's (or its own) name.</summary>
    public string ShownArtworkKey => ArtworkKey.Length > 0 ? ArtworkKey
        : Theme.GeneratedArt.KeyFor(string.IsNullOrWhiteSpace(Album) ? DisplayTitle : DisplayAlbumArtist + "\u001f" + Album);
    public DateTimeOffset AddedAt { get; init; }
    public long FileSize { get; init; }
    public DateTimeOffset FileModified { get; init; }
    public int PlayCount { get; init; }
    public DateTimeOffset? LastPlayed { get; init; }
    public bool IsKt3 => Path.EndsWith(".kt3", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".kt4", StringComparison.OrdinalIgnoreCase);

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? System.IO.Path.GetFileNameWithoutExtension(Path) : Title;
    public string DisplayArtist => string.IsNullOrWhiteSpace(Artist) ? (string.IsNullOrWhiteSpace(AlbumArtist) ? "Unknown artist" : AlbumArtist) : Artist;
    public string DisplayAlbumArtist => string.IsNullOrWhiteSpace(AlbumArtist) ? DisplayArtist : AlbumArtist;

    /// <summary>Groups tracks into albums: album artist (or artist) + album title, case-insensitive.</summary>
    public string AlbumKey => Normalize(DisplayAlbumArtist) + "\u001f" + Normalize(string.IsNullOrWhiteSpace(Album) ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Path) ?? "") : Album);

    /// <summary>Human-readable quality, e.g. "FLAC 24bit / 96kHz".</summary>
    public string QualityLabel
    {
        get
        {
            var rate = SampleRate > 0 ? $"{SampleRate / 1000.0:0.#}kHz" : "";
            var bits = BitsPerSample > 0 ? $"{BitsPerSample}bit / " : "";
            return string.Join(' ', new[] { Codec, bits + rate }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }

    internal static string Normalize(string s) => s.Trim().ToLowerInvariant();
}

public sealed record Album(string Key, string Title, string Artist, int Year, string ArtworkKey, IReadOnlyList<Track> Tracks)
{
    public TimeSpan Duration => TimeSpan.FromTicks(Tracks.Sum(t => t.Duration.Ticks));
    /// <summary>The picture shown for it: its artwork, or else its first song's.</summary>
    public string ShownArtworkKey => ArtworkKey.Length > 0 ? ArtworkKey
        : Tracks.Count > 0 ? Tracks[0].ShownArtworkKey : Theme.GeneratedArt.KeyFor(Title);
}

public sealed record ArtistSummary(string Name, int AlbumCount, int TrackCount, string ArtworkKey)
{
    /// <summary>The picture shown for them: theirs, or else a gradient of their name.</summary>
    public string ShownArtworkKey => ArtworkKey.Length > 0 ? ArtworkKey : Theme.GeneratedArt.KeyFor(Name);
}

/// <summary>A playlist; its picture is the one chosen for it, otherwise its first song's (ArtworkKey, "" for none).</summary>
public sealed record Playlist(long Id, string Name, DateTimeOffset CreatedAt, int TrackCount, string ArtworkKey = "", string CustomArtworkKey = "")
{
    /// <summary>The picture shown for it: its own, or else a gradient of its name.</summary>
    public string ShownArtworkKey => ArtworkKey.Length > 0 ? ArtworkKey : Theme.GeneratedArt.KeyFor(Name);
}
