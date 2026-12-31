namespace SnailPlayer.Core.Theme;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        return new Rgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>WCAG relative luminance.</summary>
    public double Luminance
    {
        get
        {
            static double Lin(byte c)
            {
                var s = c / 255.0;
                return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(R) + 0.7152 * Lin(G) + 0.0722 * Lin(B);
        }
    }

    public static double Contrast(Rgb a, Rgb b)
    {
        var (l1, l2) = (a.Luminance, b.Luminance);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }
}

/// <summary>Colours of the "Afterglow" theme for one cover.</summary>
/// <param name="Background">Deep tone for the window background (always dark enough for white text).</param>
/// <param name="Base">The cover's dominant colour.</param>
/// <param name="Accent">Most vivid characteristic colour (progress bar, highlights).</param>
/// <param name="Glow">A second, lighter colour for gradients and the visualizer.</param>
/// <param name="Text">Text colour on <paramref name="Background"/>.</param>
/// <param name="Blobs">3–5 colours for the drifting gradient, most prominent first.</param>
public sealed record Palette(Rgb Background, Rgb Base, Rgb Accent, Rgb Glow, Rgb Text, IReadOnlyList<Rgb> Blobs)
{
    /// <summary>The brand's ink and orange, used before any cover is known.</summary>
    public static readonly Palette Default = new(
        Rgb.FromHex("#23262D"), Rgb.FromHex("#3A3F4C"), Rgb.FromHex("#E9552F"), Rgb.FromHex("#FFB08A"), Rgb.FromHex("#F7F4F1"),
        [Rgb.FromHex("#3A3F4C"), Rgb.FromHex("#7A3B2C"), Rgb.FromHex("#E9552F"), Rgb.FromHex("#2A3040")]);

    /// <summary>
    /// Whether another palette would look about the same (a video's colours are followed only when they change): its
    /// accent and background. (The glow, a second colour, changes from one reading of the same picture to the next.)
    /// </summary>
    public bool Resembles(Palette other)
    {
        static double Apart(Rgb a, Rgb b) => Lab.Distance(Lab.FromRgb(a), Lab.FromRgb(b));
        return Apart(Accent, other.Accent) < 0.06 && Apart(Background, other.Background) < 0.04;
    }
}

/// <summary>
/// Extracts a palette from cover pixels: k-means in OKLab (perceptually uniform), then picks roles by area and
/// chroma. Deterministic for the same image, so a track always gets the same colours.
/// </summary>
public static class ColorExtractor
{
    /// <param name="bgra">Pixels in BGRA order (what Windows imaging returns), premultiplied or straight.</param>
    public static Palette Extract(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return Palette.Default;

        // Sample a grid of at most ~4096 pixels.
        var step = Math.Max(1, (int)Math.Sqrt(width * (double)height / 4096));
        var samples = new List<Lab>(4096);
        for (var y = 0; y < height; y += step)
        {
            for (var x = 0; x < width; x += step)
            {
                var i = (y * width + x) * 4;
                if (bgra[i + 3] < 128) continue;  // transparent
                samples.Add(Lab.FromRgb(new Rgb(bgra[i + 2], bgra[i + 1], bgra[i])));
            }
        }
        if (samples.Count < 8) return Palette.Default;

        var clusters = KMeans(samples, k: 6, iterations: 12);
        var total = (double)samples.Count;
        var ranked = clusters.Where(c => c.Count > 0).OrderByDescending(c => c.Count).ToList();

        var dominant = ranked[0].Center;
        // Accent: vivid and reasonably present; prefer something distinct from the dominant colour.
        var accent = ranked.OrderByDescending(c => c.Center.Chroma * Math.Sqrt(c.Count / total) * (Lab.Distance(c.Center, dominant) > 0.08 ? 1.3 : 1.0))
            .First().Center;
        var glow = ranked.Where(c => c.Center != accent).OrderByDescending(c => c.Center.Chroma * 0.7 + c.Center.L * 0.3)
            .Select(c => c.Center).DefaultIfEmpty(accent).First();

        // Make the accent usable on the dark background: lift lightness, keep hue, avoid neon.
        accent = accent with { L = Math.Clamp(Math.Max(accent.L, 0.72), 0, 0.86) };
        if (accent.Chroma < 0.04) accent = accent.WithChroma(0.06);  // monochrome covers still get a gentle tint
        glow = glow with { L = Math.Clamp(Math.Max(glow.L, 0.78), 0, 0.92) };

        // Background: the dominant hue, deep and slightly saturated.
        var bg = dominant with { L = Math.Clamp(dominant.L * 0.35, 0.13, 0.22) };
        bg = bg.WithChroma(Math.Min(bg.Chroma, 0.07));

        var blobs = ranked.Take(5).Select(c => (c.Center with { L = Math.Clamp(c.Center.L, 0.30, 0.70) }).WithChroma(Math.Min(c.Center.Chroma * 1.15, 0.2)).ToRgb()).ToList();
        while (blobs.Count < 3) blobs.Add(accent.ToRgb());

        var bgRgb = bg.ToRgb();
        var text = Rgb.Contrast(bgRgb, new Rgb(255, 255, 255)) >= 4.5 ? new Rgb(246, 244, 250) : new Rgb(20, 18, 24);
        return new Palette(bgRgb, dominant.ToRgb(), accent.ToRgb(), glow.ToRgb(), text, blobs);
    }

    private sealed class Cluster(Lab center)
    {
        public Lab Center = center;
        public int Count;
        public double L, A, B;
    }

    private static List<Cluster> KMeans(List<Lab> pts, int k, int iterations)
    {
        // k-means++ seeding with a fixed seed (deterministic output).
        var rng = new Random(0x4B54);
        var centers = new List<Lab> { pts[pts.Count / 2] };
        var d2 = new double[pts.Count];
        while (centers.Count < k)
        {
            double sum = 0;
            for (var i = 0; i < pts.Count; i++)
            {
                d2[i] = centers.Min(c => Lab.DistanceSq(pts[i], c));
                sum += d2[i];
            }
            if (sum <= 0) break;
            var r = rng.NextDouble() * sum;
            var pick = 0;
            for (; pick < pts.Count - 1 && (r -= d2[pick]) > 0; pick++) { }
            centers.Add(pts[pick]);
        }
        var clusters = centers.Select(c => new Cluster(c)).ToList();
        for (var it = 0; it < iterations; it++)
        {
            foreach (var c in clusters) (c.Count, c.L, c.A, c.B) = (0, 0, 0, 0);
            foreach (var p in pts)
            {
                var best = clusters[0];
                var bd = double.MaxValue;
                foreach (var c in clusters)
                {
                    var d = Lab.DistanceSq(p, c.Center);
                    if (d < bd)
                    {
                        bd = d;
                        best = c;
                    }
                }
                best.Count++;
                best.L += p.L;
                best.A += p.A;
                best.B += p.B;
            }
            foreach (var c in clusters.Where(c => c.Count > 0)) c.Center = new Lab(c.L / c.Count, c.A / c.Count, c.B / c.Count);
        }
        return clusters;
    }
}

/// <summary>OKLab colour (Björn Ottosson, 2020).</summary>
internal readonly record struct Lab(double L, double A, double B)
{
    public double Chroma => Math.Sqrt(A * A + B * B);

    public Lab WithChroma(double c)
    {
        var cur = Chroma;
        if (cur < 1e-6) return this with { A = c * 0.7071, B = c * 0.7071 };
        return this with { A = A / cur * c, B = B / cur * c };
    }

    public static double DistanceSq(Lab x, Lab y) => (x.L - y.L) * (x.L - y.L) + (x.A - y.A) * (x.A - y.A) + (x.B - y.B) * (x.B - y.B);
    public static double Distance(Lab x, Lab y) => Math.Sqrt(DistanceSq(x, y));

    public static Lab FromRgb(Rgb c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        double r = Lin(c.R), g = Lin(c.G), b = Lin(c.B);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s2 = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return new Lab(0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s2,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s2,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s2);
    }

    public Rgb ToRgb()
    {
        var l = Math.Pow(L + 0.3963377774 * A + 0.2158037573 * B, 3);
        var m = Math.Pow(L - 0.1055613458 * A - 0.0638541728 * B, 3);
        var s = Math.Pow(L - 0.0894841775 * A - 1.2914855480 * B, 3);
        static byte Enc(double v)
        {
            v = Math.Clamp(v, 0, 1);
            var e = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            return (byte)Math.Round(Math.Clamp(e, 0, 1) * 255);
        }
        return new Rgb(Enc(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s),
            Enc(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s),
            Enc(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s));
    }
}
