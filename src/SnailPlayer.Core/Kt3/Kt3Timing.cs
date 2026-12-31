using System.Text.Json;

namespace SnailPlayer.Core.Kt3;

public readonly record struct Beat(long Index, double Phase, bool IsDownbeat, double Bpm);

public sealed record ChorusSection(TimeSpan Start, TimeSpan End, double Bpm, double Offset);

/// <summary>
/// The rhythm data of a KT3 file (SPEC §3: bpm, bpmOffset, bpmBeats, bpmDownbeat, beatMap, chorusSections, sparks),
/// turned into questions the visuals ask every frame: "where in the beat are we?", "is this the chorus?".
/// </summary>
public sealed class Kt3Timing
{
    private readonly List<Segment> _segments = [];
    private readonly List<ChorusSection> _chorus = [];
    private readonly double[] _sparks;

    private readonly record struct Segment(double Start, double Bpm, int Beats, long FirstBeat, int DownbeatOffset);

    public static readonly Kt3Timing None = new(null, []);

    public Kt3Timing(string? metaJson, IEnumerable<TimeSpan> sparks)
    {
        _sparks = sparks.Select(s => s.TotalSeconds).Order().ToArray();
        if (string.IsNullOrEmpty(metaJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(metaJson);
            var r = doc.RootElement;
            var bpm = Num(r, "bpm", 0);
            if (bpm > 0)
            {
                var beats = (int)Num(r, "bpmBeats", 4);
                _segments.Add(new Segment(Num(r, "bpmOffset", 0), bpm, Math.Max(1, beats), 0, (int)Num(r, "bpmDownbeat", 0)));
                if (r.TryGetProperty("beatMap", out var map) && map.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in map.EnumerateArray().OrderBy(e => Num(e, "t", 0)))
                    {
                        var t = Num(e, "t", 0);
                        var prev = _segments[^1];
                        if (t <= prev.Start) continue;
                        var first = prev.FirstBeat + (long)Math.Round((t - prev.Start) * prev.Bpm / 60);
                        _segments.Add(new Segment(t, Num(e, "bpm", prev.Bpm), Math.Max(1, (int)Num(e, "beats", prev.Beats)), first, 0));
                    }
                }
            }
            if (r.TryGetProperty("chorusSections", out var ch) && ch.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in ch.EnumerateArray())
                {
                    var s = Num(e, "start", 0);
                    var end = Num(e, "end", 0);
                    if (end > s) _chorus.Add(new ChorusSection(TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(end), Num(e, "bpm", bpm), Num(e, "offset", s)));
                }
            }
        }
        catch (JsonException)
        {
        }
    }

    public bool HasTempo => _segments.Count > 0;
    public IReadOnlyList<ChorusSection> Chorus => _chorus;
    public double Bpm => _segments.Count > 0 ? _segments[0].Bpm : 0;

    /// <summary>The beat at time t. Phase is 0 on the beat and rises to 1 just before the next.</summary>
    public Beat BeatAt(TimeSpan time)
    {
        if (_segments.Count == 0) return default;
        var t = time.TotalSeconds;
        var seg = _segments[0];
        foreach (var s in _segments)
        {
            if (s.Start <= t) seg = s;
            else break;
        }
        var beats = (t - seg.Start) * seg.Bpm / 60;
        var whole = Math.Floor(beats);
        var index = seg.FirstBeat + (long)whole;
        var inBar = (long)whole - seg.DownbeatOffset;
        var downbeat = ((inBar % seg.Beats) + seg.Beats) % seg.Beats == 0;
        return new Beat(index, beats - whole, downbeat, seg.Bpm);
    }

    public ChorusSection? ChorusAt(TimeSpan t) => _chorus.FirstOrDefault(c => c.Start <= t && t < c.End);

    /// <summary>
    /// Flash strength 0..1 inside a chorus: bright on each beat of the section's own grid, fading quickly.
    /// SPEC §3: "Players MAY flash the screen on the beat (offset + n * 60 / bpm) inside a section".
    /// </summary>
    public double ChorusFlash(TimeSpan time)
    {
        var c = ChorusAt(time);
        if (c is null || c.Bpm <= 0) return 0;
        var period = 60 / c.Bpm;
        var since = (time.TotalSeconds - c.Offset) % period;
        if (since < 0) since += period;
        return Math.Exp(-since / (period * 0.18));
    }

    /// <summary>Sparks that fall in (from, to] — call once per frame with the previous and current time.</summary>
    public IEnumerable<double> SparksBetween(TimeSpan from, TimeSpan to)
    {
        if (to <= from || _sparks.Length == 0) yield break;
        var a = from.TotalSeconds;
        var b = to.TotalSeconds;
        var i = Array.BinarySearch(_sparks, a);
        if (i < 0) i = ~i;
        else i++;  // strictly after `from`
        for (; i < _sparks.Length && _sparks[i] <= b; i++) yield return _sparks[i];
    }

    private static double Num(JsonElement o, string name, double def) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : def;
}
