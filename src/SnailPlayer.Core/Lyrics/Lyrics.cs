using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SnailPlayer.Interop;

namespace SnailPlayer.Core.Lyrics;

public sealed record LyricLine(TimeSpan Time, string Text);

/// <summary>
/// Timed lyrics: a primary line and an optional second line (KT3 lyrics2: translation or call-and-response),
/// each shown from its time until the next entry. Unsynced lyrics have every time set to zero.
/// </summary>
public sealed class LyricsDocument
{
    public static readonly LyricsDocument Empty = new([], [], synced: false, source: "");

    public LyricsDocument(IReadOnlyList<LyricLine> primary, IReadOnlyList<LyricLine> secondary, bool synced, string source)
    {
        Primary = primary;
        Secondary = secondary;
        IsSynced = synced;
        Source = source;
    }

    public IReadOnlyList<LyricLine> Primary { get; }
    public IReadOnlyList<LyricLine> Secondary { get; }
    public bool IsSynced { get; }
    public string Source { get; }
    public bool IsEmpty => Primary.Count == 0;

    /// <summary>Index of the line shown at <paramref name="t"/>, or -1 before the first line.</summary>
    public int IndexAt(TimeSpan t) => IndexAt(Primary, t);

    public string? SecondaryAt(TimeSpan t)
    {
        var i = IndexAt(Secondary, t);
        return i >= 0 && Secondary[i].Text.Length > 0 ? Secondary[i].Text : null;
    }

    /// <summary>0..1 progress through the current line (for a soft karaoke sweep).</summary>
    public double ProgressAt(TimeSpan t)
    {
        var i = IndexAt(t);
        if (i < 0 || !IsSynced) return 0;
        var start = Primary[i].Time;
        var end = i + 1 < Primary.Count ? Primary[i + 1].Time : start + TimeSpan.FromSeconds(5);
        return end <= start ? 1 : Math.Clamp((t - start) / (end - start), 0, 1);
    }

    private static int IndexAt(IReadOnlyList<LyricLine> lines, TimeSpan t)
    {
        int lo = 0, hi = lines.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (lines[mid].Time <= t)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return found;
    }
}

public static partial class LyricsLoader
{
    /// <summary>KT3 lyrics, then a sidecar .lrc, then lyrics embedded in tags.</summary>
    public static LyricsDocument Load(Track track, Kt3File? kt3 = null)
    {
        if (kt3 is not null && kt3.Lyrics.Count > 0) return FromKt3(kt3);
        var lrc = Path.ChangeExtension(track.Path, ".lrc");
        if (File.Exists(lrc))
        {
            try
            {
                return ParseLrc(File.ReadAllText(lrc), "LRC");
            }
            catch (IOException)
            {
            }
        }
        if (!track.IsKt3)
        {
            try
            {
                using var f = TagLib.File.Create(track.Path);
                var text = f.Tag.Lyrics;
                if (!string.IsNullOrWhiteSpace(text))
                    return text.Contains('[') && LrcTime().IsMatch(text) ? ParseLrc(text, "Tag") : Unsynced(text, "Tag");
            }
            catch (Exception e) when (e is TagLib.UnsupportedFormatException or TagLib.CorruptFileException or IOException or ArgumentException)
            {
            }
        }
        return LyricsDocument.Empty;
    }

    public static LyricsDocument FromKt3(Kt3File k)
    {
        var primary = k.Lyrics.Select(l => new LyricLine(l.Time, l.Text)).ToList();
        var secondary = new List<LyricLine>();
        try
        {
            using var doc = JsonDocument.Parse(k.MetaJson);
            if (doc.RootElement.TryGetProperty("lyrics2", out var l2) && l2.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in l2.EnumerateArray())
                {
                    if (e.TryGetProperty("time", out var t) && t.TryGetDouble(out var sec) && e.TryGetProperty("text", out var tx))
                        secondary.Add(new LyricLine(TimeSpan.FromSeconds(sec), tx.GetString() ?? ""));
                }
            }
        }
        catch (JsonException)
        {
        }
        secondary.Sort((a, b) => a.Time.CompareTo(b.Time));
        return new LyricsDocument(primary, secondary, synced: true, "KT3");
    }

    /// <summary>Parses LRC: multiple [mm:ss.xx] tags per line, [offset:±ms], metadata tags ignored.</summary>
    public static LyricsDocument ParseLrc(string text, string source)
    {
        var lines = new List<LyricLine>();
        var offset = TimeSpan.Zero;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var off = LrcOffset().Match(line);
            if (off.Success)
            {
                offset = TimeSpan.FromMilliseconds(int.Parse(off.Groups[1].Value, CultureInfo.InvariantCulture));
                continue;
            }
            var stamps = new List<TimeSpan>();
            var rest = line;
            Match m;
            while ((m = LrcTimeAtStart().Match(rest)).Success)
            {
                var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                stamps.Add(TimeSpan.FromMinutes(min) + TimeSpan.FromSeconds(sec));
                rest = rest[m.Length..];
            }
            foreach (var s in stamps) lines.Add(new LyricLine(s - offset < TimeSpan.Zero ? TimeSpan.Zero : s - offset, rest.Trim()));
        }
        lines.Sort((a, b) => a.Time.CompareTo(b.Time));
        return lines.Count == 0 ? Unsynced(text, source) : new LyricsDocument(lines, [], synced: true, source);
    }

    private static LyricsDocument Unsynced(string text, string source) =>
        new(text.Split('\n').Select(l => new LyricLine(TimeSpan.Zero, l.TrimEnd('\r'))).ToList(), [], synced: false, source);

    [GeneratedRegex(@"^\[(\d{1,3}):(\d{1,2}(?:[.:]\d{1,3})?)\]")]
    private static partial Regex LrcTimeAtStart();

    [GeneratedRegex(@"\[\d{1,3}:\d{1,2}")]
    private static partial Regex LrcTime();

    [GeneratedRegex(@"^\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex LrcOffset();
}
