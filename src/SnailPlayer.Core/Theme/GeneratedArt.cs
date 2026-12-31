using System.Buffers.Binary;
using System.Globalization;

namespace SnailPlayer.Core.Theme;

/// <summary>
/// The picture of a song that has none: a soft diagonal gradient in two colours worked out from a name (the
/// album's, or the song's), so the songs of an album share it and other songs differ. Its key ("gen-" and the
/// name's hash) is all it takes to draw it, so it is drawn when first shown and never stored with the song.
/// </summary>
public static class GeneratedArt
{
    public const string Prefix = "gen-";
    // small: a gradient scales up smoothly
    private const int Size = 128;

    /// <summary>The key of the picture for a name (the same in every run).</summary>
    public static string KeyFor(string name)
    {
        // FNV-1a over the name as shown, whatever its case
        var h = 2166136261u;
        foreach (var c in name.Trim().ToLowerInvariant())
        {
            h ^= c;
            h *= 16777619;
        }
        return Prefix + h.ToString("x8", CultureInfo.InvariantCulture);
    }

    public static bool IsKey(string key) =>
        key.Length == Prefix.Length + 8 && key.StartsWith(Prefix, StringComparison.Ordinal) &&
        uint.TryParse(key.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);

    /// <summary>The picture for a key, as the bytes of a BMP file.</summary>
    public static byte[] Draw(string key)
    {
        var seed = uint.Parse(key.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        // two hues 40-100 degrees apart, one way or the other: deeper at the top left, lighter at the bottom right
        var hue = (seed & 0xFFFF) / 65536.0 * 2 * Math.PI;
        var apart = (40 + (seed >> 16 & 0x3F)) * Math.PI / 180 * ((seed >> 22 & 1) == 0 ? 1 : -1);
        Lab from = Lch(0.55, 0.13, hue), to = Lch(0.80, 0.11, hue + apart);

        const int row = Size * 3, header = 54;
        var bmp = new byte[header + row * Size];
        WriteHeader(bmp, row);
        for (var y = 0; y < Size; y++)
        {
            // BMP rows go from the bottom up
            var line = header + (Size - 1 - y) * row;
            for (var x = 0; x < Size; x++)
            {
                double u = x / (Size - 1.0), v = y / (Size - 1.0);
                var t = Smooth((u + v) / 2);
                // and a soft light from the top left
                var light = 0.05 * Math.Max(0, 1 - Math.Sqrt(u * u + v * v) / 1.1);
                var c = new Lab(from.L + (to.L - from.L) * t + light, from.A + (to.A - from.A) * t, from.B + (to.B - from.B) * t).ToRgb();
                var i = line + x * 3;
                (bmp[i], bmp[i + 1], bmp[i + 2]) = (c.B, c.G, c.R);
            }
        }
        return bmp;
    }

    private static Lab Lch(double l, double c, double h) => new(l, c * Math.Cos(h), c * Math.Sin(h));

    private static double Smooth(double t) => t * t * (3 - 2 * t);

    private static void WriteHeader(byte[] b, int row)
    {
        void U32(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at, 4), value);
        void U16(int at, short value) => BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(at, 2), value);
        (b[0], b[1]) = ((byte)'B', (byte)'M');
        U32(2, b.Length);
        U32(10, 54);           // where the pixels start
        U32(14, 40);           // BITMAPINFOHEADER
        U32(18, Size);
        U32(22, Size);         // positive: bottom-up
        U16(26, 1);            // planes
        U16(28, 24);           // bits per pixel
        U32(34, row * Size);
        U32(38, 2835);         // 72 dpi
        U32(42, 2835);
    }
}
