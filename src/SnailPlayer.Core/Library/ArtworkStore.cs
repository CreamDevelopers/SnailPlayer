using System.Security.Cryptography;

namespace SnailPlayer.Core.Library;

/// <summary>
/// Content-addressed artwork cache: identical images (e.g. the same cover embedded in every track of an album)
/// are stored once. Keys are stable, so the UI can cache decoded bitmaps per key.
/// </summary>
public sealed class ArtworkStore(string dir)
{
    public static readonly string[] FolderImageNames = ["cover", "folder", "front", "album", "albumart", "jacket"];
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];

    private readonly Lock _writeLock = new();

    public string Directory => dir;

    /// <summary>Stores the image and returns its key, or "" when the bytes are not a known image format.</summary>
    public string Put(ReadOnlySpan<byte> image)
    {
        var ext = Extension(image);
        if (ext is null) return "";
        var key = Convert.ToHexStringLower(SHA256.HashData(image))[..20];
        var path = System.IO.Path.Combine(dir, key + ext);
        // Every track of an album usually embeds the same cover, and the scanner reads tracks in parallel.
        lock (_writeLock)
        {
            if (!File.Exists(path))
            {
                var tmp = path + "." + Environment.CurrentManagedThreadId + ".tmp";
                File.WriteAllBytes(tmp, image);
                File.Move(tmp, path, true);
            }
        }
        return key;
    }

    /// <summary>Full path of the cached image for a key, or null. A generated picture is drawn the first time.</summary>
    public string? Path(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (Theme.GeneratedArt.IsKey(key))
        {
            var drawn = System.IO.Path.Combine(dir, key + ".bmp");
            lock (_writeLock)
            {
                if (!File.Exists(drawn))
                {
                    var tmp = drawn + "." + Environment.CurrentManagedThreadId + ".tmp";
                    File.WriteAllBytes(tmp, Theme.GeneratedArt.Draw(key));
                    File.Move(tmp, drawn, true);
                }
            }
            return drawn;
        }
        foreach (var ext in ImageExtensions)
        {
            var p = System.IO.Path.Combine(dir, key + ext);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Finds cover.jpg / folder.png / ... next to a track.</summary>
    public static string? FindFolderImage(string directory)
    {
        if (!System.IO.Directory.Exists(directory)) return null;
        // Only an image named as a cover: any other picture in the folder (a download, a screenshot) is not the song's.
        foreach (var f in System.IO.Directory.EnumerateFiles(directory))
        {
            var ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
            if (!ImageExtensions.Contains(ext)) continue;
            var name = System.IO.Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
            if (FolderImageNames.Contains(name)) return f;
        }
        return null;
    }

    internal static string? Extension(ReadOnlySpan<byte> d)
    {
        if (d.Length < 12) return null;
        if (d[0] == 0xFF && d[1] == 0xD8) return ".jpg";
        if (d[0] == 0x89 && d[1] == (byte)'P' && d[2] == (byte)'N' && d[3] == (byte)'G') return ".png";
        if (d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8)) return ".webp";
        if (d[0] == (byte)'B' && d[1] == (byte)'M') return ".bmp";
        return null;
    }
}
