using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace SnailPlayer.App;

/// <summary>Entry point. One player per data folder: a second launch hands its files to the running one and exits.</summary>
public static class Program
{
    public static string? DataDir => Environment.GetEnvironmentVariable("SNAIL_DATA_DIR");

    [STAThread]
    private static int Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((DataDir ?? "default").ToUpperInvariant())))[..16];
        var key = AppInstance.FindOrRegisterForKey("SnailPlayer-" + hash);
        if (!key.IsCurrent)
        {
            AllowSetForegroundWindow(key.ProcessId);
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => key.RedirectActivationToAsync(activation).AsTask()).Wait(TimeSpan.FromSeconds(10));
            return 0;
        }
        key.Activated += (_, e) =>
        {
            if (e.Data is not Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch) return;
            var files = Split(launch.Arguments).Where(a => !a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
            App.Window?.DispatcherQueue.TryEnqueue(() => App.Window.OpenFromOutside(files));
        };
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    private static string[] Split(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return [];
        var argv = CommandLineToArgvW(commandLine, out var count);
        if (argv == 0) return [];
        try
        {
            return [.. Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!)];
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string cmdLine, out int numArgs);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint mem);
    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
