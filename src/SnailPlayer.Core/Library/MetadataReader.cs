using System.Collections.Concurrent;
using System.Text.Json;
using SnailPlayer.Interop;

namespace SnailPlayer.Core.Library;

/// <summary>Reads tags, technical properties and artwork of one file.</summary>
public sealed class MetadataReader(ArtworkStore artwork)
{
    /// <summary>Formats the engine can play. Tags are read with TagLib# where it understands the container.</summary>
    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".wave", ".rf64", ".w64", ".aif", ".aiff", ".aifc", ".ogg", ".oga", ".opus",
        ".m4a", ".m4b", ".mp4", ".m4v", ".mov", ".aac", ".alac", ".wma", ".asf", ".ktc", ".kt3", ".kt4", ".cda", ".bcstm",
        // FFmpeg
        ".ape", ".wv", ".tta", ".mpc", ".dsf", ".dff", ".tak", ".ac3", ".eac3", ".dts", ".mka", ".weba", ".spx", ".mp2",
        ".caf", ".amr", ".au", ".webm", ".mkv", ".avi", ".flv", ".wmv", ".ogv", ".m2ts", ".mts", ".mpg", ".mpeg", ".vob", ".3gp",
    };

    /// <summary>Containers that may hold a picture as well: the now-playing page shows it behind everything.</summary>
    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".flv", ".wmv", ".asf", ".ogv", ".m2ts", ".mts", ".mpg", ".mpeg", ".vob", ".3gp",
    };

    /// <summary>Extensions handled by enabled decoder plugins (set by the app). Tags then come from the plugin.</summary>
    public static IReadOnlySet<string> PluginExtensions { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static bool IsAudioFile(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return AudioExtensions.Contains(ext) || PluginExtensions.Contains(ext);
    }

    private readonly ConcurrentDictionary<string, string> _folderArt = new(StringComparer.OrdinalIgnoreCase);

    static MetadataReader()
    {
        // TagLib# fills its format registry lazily and not thread-safely; under a parallel scan an early
        // File.Create can see a half-filled registry and report a WAV as unsupported. Fill it once here.
        _ = TagLib.FileTypes.AvailableTypes.Count;
    }

    public Track Read(string path)
    {
        var fi = new FileInfo(path);
        var t = new Track
        {
            Path = path,
            FileSize = fi.Exists ? fi.Length : 0,
            FileModified = fi.Exists ? fi.LastWriteTimeUtc : default,
        };

        // Technical properties from the engine: it knows every format it can play, including KTC/KT3.
        try
        {
            var mi = Engine.Probe(path);
            t = t with
            {
                Duration = mi.Duration ?? TimeSpan.Zero,
                SampleRate = mi.SampleRate,
                Channels = mi.Channels,
                BitsPerSample = mi.BitsPerSample,
                Codec = ShortCodec(mi.Codec),
            };
        }
        catch (EngineException)
        {
            // Unplayable files are still listed (so the user sees them); playback will report the error.
        }

        var ext = System.IO.Path.GetExtension(path);
        Kt3Video? kt4Video = null;
        if (ext.Equals(".kt3", StringComparison.OrdinalIgnoreCase) || ext.Equals(".kt4", StringComparison.OrdinalIgnoreCase))
            t = ReadKt3(t, out kt4Video);
        else if (!AudioExtensions.Contains(ext) && PluginExtensions.Contains(ext))
            t = ReadPluginTags(t);
        else
            t = ReadTags(t);

        if (string.IsNullOrEmpty(t.ArtworkKey))
            t = t with { ArtworkKey = FolderArtwork(System.IO.Path.GetDirectoryName(path) ?? "") };
        // still nothing: a still from its video, if it has one
        if (string.IsNullOrEmpty(t.ArtworkKey) && VideoOf(path, kt4Video) is { } video)
            t = t with { ArtworkKey = Still(video, t.Duration) };
        return t;
    }

    /// <summary>The video of a file: a KT4's, or the whole file for a video container; null for others.</summary>
    public static Kt3Video? VideoOf(string path, Kt3Video? kt4Video) =>
        kt4Video ?? (VideoExtensions.Contains(System.IO.Path.GetExtension(path)) && File.Exists(path)
            ? new Kt3Video(path, 0, new FileInfo(path).Length, "video/mp4")
            : null);

    // one video decoder at a time, however many files the scan reads at once
    private static readonly Lock StillLock = new();

    /// <summary>
    /// A still from a video, for a song without a picture: the liveliest of a few frames some way in (not a black, a
    /// faded or a flat one), kept as a JPEG in the artwork store. "" when the video cannot be decoded here.
    /// </summary>
    public string Still(Kt3Video video, TimeSpan duration)
    {
        lock (StillLock)
        {
            try
            {
                using var frames = VideoFrames.Open(video, 960, 960);
                if (frames is null) return "";
                var pixels = new byte[frames.Width * frames.Height * 4];
                var length = duration > TimeSpan.Zero ? duration.TotalSeconds : 30;
                byte[]? best = null;
                var bestScore = -1.0;
                foreach (var at in new[] { 0.2, 0.4, 0.6 })
                {
                    if (!Grab(frames, length * at, pixels)) continue;
                    var score = Liveliness(pixels);
                    if (score > bestScore) (best, bestScore) = ((byte[])pixels.Clone(), score);
                    if (score > 45) break;  // lively enough
                }
                return best is null ? "" : artwork.Put(Jpeg(best, frames.Width, frames.Height));
            }
            catch (Exception e) when (e is IOException or System.Runtime.InteropServices.COMException or EngineException)
            {
                return "";
            }
        }
    }

    // The frame for that moment, once the engine has decoded it (it decodes on a thread of its own).
    private static bool Grab(VideoFrames frames, double seconds, byte[] pixels)
    {
        var until = Environment.TickCount64 + 2000;
        while (Environment.TickCount64 < until)
        {
            if (frames.Frame(seconds, pixels)) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    // How much there is to see: the spread of brightness, much less for a frame that is nearly black or white.
    private static double Liveliness(byte[] bgra)
    {
        double sum = 0, squares = 0;
        var n = 0;
        for (var i = 0; i + 3 < bgra.Length; i += 4 * 7)
        {
            var y = 0.0722 * bgra[i] + 0.7152 * bgra[i + 1] + 0.2126 * bgra[i + 2];
            sum += y;
            squares += y * y;
            n++;
        }
        if (n == 0) return 0;
        var mean = sum / n;
        var spread = Math.Sqrt(Math.Max(0, squares / n - mean * mean));
        return mean is > 30 and < 225 ? spread : spread * 0.3;
    }

    private static byte[] Jpeg(byte[] bgra, int width, int height)
    {
        using var ms = new MemoryStream();
        var encoder = Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId,
            ms.AsRandomAccessStream()).AsTask().GetAwaiter().GetResult();
        encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
            (uint)width, (uint)height, 96, 96, bgra);
        encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
        return ms.ToArray();
    }

    private Track ReadTags(Track t)
    {
        try
        {
            return ReadTagsOnce(t);
        }
        catch (TagLib.UnsupportedFormatException)
        {
            // Rare misdetection while another thread is inside TagLib; a second try is reliable.
        }
        catch (Exception e) when (e is TagLib.CorruptFileException or IOException or ArgumentException)
        {
            return t;
        }
        try
        {
            return ReadTagsOnce(t);
        }
        catch (Exception e) when (e is TagLib.UnsupportedFormatException or TagLib.CorruptFileException or IOException or ArgumentException)
        {
            return t;
        }
    }

    private Track ReadTagsOnce(Track t)
    {
        {
            using var f = TagLib.File.Create(t.Path);
            var tag = f.Tag;
            var props = f.Properties;
            var art = "";
            var pic = tag.Pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? tag.Pictures.FirstOrDefault();
            if (pic is not null)
            {
                try
                {
                    art = artwork.Put(pic.Data.Data);
                }
                catch (IOException)
                {
                    // Keep the tags even if the cover cannot be cached right now.
                }
            }
            return t with
            {
                Title = tag.Title ?? "",
                Artist = tag.JoinedPerformers ?? "",
                Album = tag.Album ?? "",
                AlbumArtist = tag.JoinedAlbumArtists ?? "",
                Genre = tag.JoinedGenres ?? "",
                Year = (int)tag.Year,
                TrackNumber = (int)tag.Track,
                DiscNumber = (int)tag.Disc,
                TrackGain = double.IsNaN(tag.ReplayGainTrackGain) ? null : (float)tag.ReplayGainTrackGain,
                AlbumGain = double.IsNaN(tag.ReplayGainAlbumGain) ? null : (float)tag.ReplayGainAlbumGain,
                Duration = t.Duration > TimeSpan.Zero ? t.Duration : props?.Duration ?? TimeSpan.Zero,
                BitsPerSample = t.BitsPerSample > 0 ? t.BitsPerSample : props?.BitsPerSample ?? 0,
                ArtworkKey = art,
            };
        }
    }

    private static Track ReadPluginTags(Track t)
    {
        var json = EnginePlugins.ReadTags(t.Path);
        if (json is null) return t;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return t with { Title = Str("title"), Artist = Str("artist"), Album = Str("album"), Genre = Str("genre") };
        }
        catch (JsonException)
        {
            return t;
        }
    }

    private Track ReadKt3(Track t, out Kt3Video? video)
    {
        video = null;
        try
        {
            var k = Kt3File.Open(t.Path);
            video = k.Video;
            using var meta = JsonDocument.Parse(k.MetaJson);
            var root = meta.RootElement;
            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return t with
            {
                Title = Str("title"),
                Artist = Str("artist"),
                Album = Str("album"),
                ArtworkKey = k.Thumbnail.Length > 0 ? artwork.Put(k.Thumbnail.Span) : "",
            };
        }
        catch (Exception e) when (e is EngineException or JsonException)
        {
            return t;
        }
    }

    private string FolderArtwork(string dir) => _folderArt.GetOrAdd(dir, d =>
    {
        var img = ArtworkStore.FindFolderImage(d);
        if (img is null) return "";
        try
        {
            return artwork.Put(File.ReadAllBytes(img));
        }
        catch (IOException)
        {
            return "";
        }
    });

    /// <summary>"KT3 / KTC" -> "KTC"; keeps the label short for the UI.</summary>
    internal static string ShortCodec(string codec)
    {
        var i = codec.LastIndexOf(" / ", StringComparison.Ordinal);
        var s = i >= 0 ? codec[(i + 3)..] : codec;
        return s.Replace(" stems", "");
    }
}
