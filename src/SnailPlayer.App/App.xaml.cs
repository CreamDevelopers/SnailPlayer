using System.Text.Json;
using Microsoft.UI.Xaml;
using SnailPlayer.Core;
using SnailPlayer.Core.Library;
using SnailPlayer.Interop;

namespace SnailPlayer.App;

public partial class App : Application
{
    public static MainWindow? Window { get; private set; }
    public static AppPaths Paths { get; } = new(Program.DataDir);

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => Log(e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        RegisterDecoders();
        Window = new MainWindow();
        Window.Activate();
        var files = Environment.GetCommandLineArgs().Skip(1).ToList();
        if (files.Count > 0) Window.OpenFromOutside(files);
    }

    /// <summary>The decoder plugins shipped in the app's folder (game music, tracker modules).</summary>
    private static void RegisterDecoders()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = Path.Combine(AppContext.BaseDirectory, "plugins");
        foreach (var dir in Directory.Exists(root) ? Directory.GetDirectories(root) : [])
        {
            try
            {
                using var m = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "yks-plugin.json")));
                var r = m.RootElement;
                var ext = r.GetProperty("decoder").GetProperty("extensions").EnumerateArray().Select(e => e.GetString()!).ToList();
                EnginePlugins.RegisterDecoder(r.GetProperty("id").GetString()!, Path.Combine(dir, r.GetProperty("entry").GetString()!), ext);
                known.UnionWith(ext);
            }
            catch (Exception e) when (e is IOException or JsonException or EngineException or KeyNotFoundException)
            {
                Log(e);
            }
        }
        MetadataReader.PluginExtensions = known;
    }

    public static void Log(object? what)
    {
        try
        {
            Directory.CreateDirectory(Paths.Logs);
            File.AppendAllText(Path.Combine(Paths.Logs, $"{DateTime.Now:yyyy-MM-dd}.log"), $"{DateTime.Now:HH:mm:ss} {what}\n");
        }
        catch (IOException)
        {
        }
    }
}
