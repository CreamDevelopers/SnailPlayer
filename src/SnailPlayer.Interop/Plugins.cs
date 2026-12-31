using Microsoft.Win32.SafeHandles;

namespace SnailPlayer.Interop;

/// <summary>Native plugin support in the engine (decoders and effects run in sandboxed host processes).</summary>
public static unsafe class EnginePlugins
{
    public const int KindDecoder = 1;
    public const int KindDsp = 2;

    public static void RegisterDecoder(string id, string dllPath, IEnumerable<string> extensions) =>
        Native.Check(Native.yks_plugins_register(id, dllPath, KindDecoder, string.Join(';', extensions)));

    public static void Unregister(string id) => Native.Check(Native.yks_plugins_unregister(id));

    /// <summary>Loads the DLL in a sandbox and returns its self-description JSON ({"kind","name","version","params"}).</summary>
    public static string Inspect(string dllPath) => Call(buf => Native.yks_plugins_inspect(dllPath, (byte*)buf, 64 * 1024));

    /// <summary>Tags (JSON) of a file only a decoder plugin understands, or null.</summary>
    public static string? ReadTags(string path)
    {
        try
        {
            return Call(buf => Native.yks_read_tags(path, (byte*)buf, 64 * 1024));
        }
        catch (EngineException)
        {
            return null;
        }
    }

    private static string Call(Func<nint, int> f)
    {
        var buf = new byte[64 * 1024];
        fixed (byte* p = buf)
        {
            var n = f((nint)p);
            if (n < 0) throw new EngineException(n, Native.LastError());
            return System.Text.Encoding.UTF8.GetString(buf, 0, Math.Min(n, buf.Length - 1));
        }
    }
}

/// <summary>A process at low integrity inside a kill-on-close job, talking over stdin/stdout.</summary>
public sealed unsafe class SandboxedProcess : IDisposable
{
    private nint _h;

    /// <param name="processLimit">Processes allowed in the sandbox, this one included (1: it may not start others).</param>
    public SandboxedProcess(string exe, string args, int processLimit = 1)
    {
        nint h, inW, outR;
        var rc = Native.yks_sandbox_start_ex(exe, args, processLimit, &h, &inW, &outR);
        if (rc < 0) throw new EngineException(rc, Native.LastError());
        _h = h;
        Input = new FileStream(new SafeFileHandle(inW, true), FileAccess.Write, 1);
        Output = new FileStream(new SafeFileHandle(outR, true), FileAccess.Read, 1);
    }

    /// <summary>Write to the process's stdin.</summary>
    public Stream Input { get; }

    /// <summary>Read from the process's stdout.</summary>
    public Stream Output { get; }

    public bool IsAlive => _h != 0 && Native.yks_sandbox_alive(_h) != 0;

    public void Dispose()
    {
        Input.Dispose();
        Output.Dispose();
        var h = Interlocked.Exchange(ref _h, 0);
        if (h != 0) Native.yks_sandbox_close(h);
    }
}
