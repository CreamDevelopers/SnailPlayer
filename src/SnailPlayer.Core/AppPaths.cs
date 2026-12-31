namespace SnailPlayer.Core;

/// <summary>Where SnailPlayer keeps its data. Overridable for tests and portable installs.</summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnailPlayer");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ArtworkDir);
    }

    public string Root { get; }
    public string Database => Path.Combine(Root, "library.db");
    public string Settings => Path.Combine(Root, "settings.json");
    public string ArtworkDir => Path.Combine(Root, "artwork");
    public string Logs => Path.Combine(Root, "logs");
}
