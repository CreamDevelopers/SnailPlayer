using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SnailPlayer.Core;
using SnailPlayer.Core.Library;
using SnailPlayer.Core.Theme;

namespace SnailPlayer.App;

/// <summary>A line of a list: a song, or something that holds songs (an album, a playlist).</summary>
public sealed class Row
{
    private static readonly Dictionary<string, BitmapImage> Images = [];
    private static readonly Brush Plain = new SolidColorBrush(Microsoft.UI.Colors.White);
    private static readonly Brush Lit = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFF, 0x7A, 0x55));

    public required string Title { get; init; }
    public string Sub { get; init; } = "";
    public string Side { get; init; } = "";
    public string ArtKey { get; init; } = "";
    public bool Playing { get; init; }
    public Track? Track { get; init; }
    public Album? Album { get; init; }
    public Playlist? Playlist { get; init; }

    public Brush Ink => Playing ? Lit : Plain;

    /// <summary>Asked for when the line comes into view.</summary>
    public ImageSource? Art
    {
        get
        {
            if (ArtKey.Length == 0) return null;
            if (Images.TryGetValue(ArtKey, out var known)) return known;
            var img = new BitmapImage { DecodePixelWidth = 44, DecodePixelType = DecodePixelType.Logical };
            Images[ArtKey] = img;
            _ = LoadAsync(img, ArtKey);
            return img;
        }
    }

    private static async Task LoadAsync(BitmapImage img, string key)
    {
        try
        {
            if (await Task.Run(() => Store.Path(key)) is { } path) img.UriSource = new Uri(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static ArtworkStore Store { get; set; } = null!;

    public static Row Of(Track t, bool playing = false) => new()
    {
        Title = t.DisplayTitle, Sub = t.DisplayArtist == "Unknown artist" ? t.Codec : t.DisplayArtist, Side = Time(t.Duration),
        ArtKey = t.ShownArtworkKey, Track = t, Playing = playing,
    };

    public static Row Of(Album a) => new()
    {
        Title = a.Title, Sub = a.Artist == "Unknown artist" ? "" : a.Artist, Side = $"{a.Tracks.Count}曲", ArtKey = a.ShownArtworkKey, Album = a,
    };

    public static Row Of(Playlist p) => new() { Title = p.Name, Side = $"{p.TrackCount}曲", ArtKey = p.ShownArtworkKey, Playlist = p };

    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
