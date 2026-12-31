namespace SnailPlayer.Interop;

public sealed record Kt3Lyric(TimeSpan Time, string Text);

public sealed record Kt3Video(string Path, long Offset, long Length, string ContentType);

public sealed record Kt3Loop(int Index, TimeSpan Start, TimeSpan End, TimeSpan Crossfade, string Name)
{
    public string DisplayName => string.IsNullOrEmpty(Name) ? $"Loop {Index + 1}" : Name;
}

/// <summary>The data of a .kt3 / .kt4 file that drives the player's visuals (lyrics, loops, sparks, record label).</summary>
public sealed unsafe class Kt3File
{
    private Kt3File() { }

    /// <summary>Raw Meta JSON (title, artist, bpm, beatMap, chorusSections, lyrics2, ...). Unknown keys are kept.</summary>
    public string MetaJson { get; private init; } = "{}";
    public IReadOnlyList<Kt3Lyric> Lyrics { get; private init; } = [];
    public IReadOnlyList<TimeSpan> Sparks { get; private init; } = [];
    public IReadOnlyList<Kt3Loop> Loops { get; private init; } = [];
    /// <summary>Square WebP image (the record label); empty when absent.</summary>
    public ReadOnlyMemory<byte> Thumbnail { get; private init; }
    public bool HasStems { get; private init; }
    /// <summary>KT4 background video: its byte range in the file, or null. Container per the header hint ("video/mp4" or "video/webm").</summary>
    public Kt3Video? Video { get; private init; }

    public static Kt3File Open(string path)
    {
        nint k;
        Native.Check(Native.yks_kt3_open(path, &k));
        try
        {
            byte* json;
            nuint jlen;
            Native.Check(Native.yks_kt3_meta_json(k, &json, &jlen));

            var lyrics = new List<Kt3Lyric>();
            for (var i = 0; i < Native.yks_kt3_lyrics_count(k); i++)
            {
                double t;
                byte* text;
                nuint len;
                Native.Check(Native.yks_kt3_lyric(k, i, &t, &text, &len));
                lyrics.Add(new Kt3Lyric(TimeSpan.FromSeconds(t), Native.Utf8(text, len)));
            }

            float* sp;
            nuint sc;
            Native.Check(Native.yks_kt3_sparks(k, &sp, &sc));
            var sparks = new TimeSpan[(int)sc];
            for (var i = 0; i < sparks.Length; i++) sparks[i] = TimeSpan.FromSeconds(sp[i]);

            var loops = new List<Kt3Loop>();
            for (var i = 0; i < Native.yks_kt3_loop_count(k); i++)
            {
                Native.Kt3Loop l;
                Native.Check(Native.yks_kt3_get_loop(k, i, &l));
                loops.Add(new Kt3Loop(i, TimeSpan.FromSeconds(l.Start), TimeSpan.FromSeconds(Math.Max(0, l.End)),
                    TimeSpan.FromMilliseconds(l.CrossfadeMs), Native.Utf8(l.Name)));
            }

            byte* th;
            nuint tl;
            Native.Check(Native.yks_kt3_thumbnail(k, &th, &tl));
            var thumb = tl > 0 ? new ReadOnlySpan<byte>(th, checked((int)tl)).ToArray() : [];

            ulong vo, vl;
            int vf;
            Native.Check(Native.yks_kt3_video(k, &vo, &vl, &vf));

            return new Kt3File
            {
                Video = vl > 0 ? new Kt3Video(path, (long)vo, (long)vl, vf == 1 ? "video/webm" : "video/mp4") : null,
                MetaJson = Native.Utf8(json, jlen),
                Lyrics = lyrics,
                Sparks = sparks,
                Loops = loops,
                Thumbnail = thumb,
                HasStems = Native.yks_kt3_has_stems(k) != 0,
            };
        }
        finally
        {
            Native.yks_kt3_close(k);
        }
    }
}
