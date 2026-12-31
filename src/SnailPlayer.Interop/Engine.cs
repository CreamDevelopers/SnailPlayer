using System.Runtime.InteropServices;

namespace SnailPlayer.Interop;

public sealed record MediaInfo(TimeSpan? Duration, int SampleRate, int Channels, int BitsPerSample, string Codec);

public sealed record AudioDevice(string Id, string Name, bool IsDefault);

public sealed record CdTrackInfo(int Number, TimeSpan Start, TimeSpan Duration, bool IsAudio);

/// <summary>Process-wide engine functions that do not need a player.</summary>
public static unsafe class Engine
{
    public static string Version => Native.Utf8(Native.yks_version_string());

    /// <summary>Throws when yks_engine.dll is missing or built for another ABI.</summary>
    public static void EnsureCompatible()
    {
        var abi = Native.yks_abi_version();
        if (abi != Native.AbiVersion)
            throw new EngineException(-1, $"yks_engine ABI {abi} does not match the managed binding ({Native.AbiVersion})");
    }

    public static MediaInfo Probe(string path)
    {
        Native.MediaInfo mi;
        Native.Check(Native.yks_probe(path, &mi));
        return ToManaged(mi);
    }

    public static IReadOnlyList<AudioDevice> Devices()
    {
        var list = new List<AudioDevice>();
        var h = GCHandle.Alloc(list);
        try
        {
            Native.Check(Native.yks_enum_devices(&OnDevice, (void*)GCHandle.ToIntPtr(h)));
        }
        finally
        {
            h.Free();
        }
        return list;
    }

    public static IReadOnlyList<CdTrackInfo> CdTracks(string drive)
    {
        var list = new List<CdTrackInfo>();
        var h = GCHandle.Alloc(list);
        try
        {
            Native.Check(Native.yks_cd_tracks(drive, &OnCdTrack, (void*)GCHandle.ToIntPtr(h)));
        }
        finally
        {
            h.Free();
        }
        return list;
    }

    internal static MediaInfo ToManaged(in Native.MediaInfo mi)
    {
        fixed (byte* codec = mi.Codec)
        {
            return new MediaInfo(mi.Duration < 0 ? null : TimeSpan.FromSeconds(mi.Duration), (int)mi.SampleRate, (int)mi.Channels,
                (int)mi.BitsPerSample, Native.Utf8(codec));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnDevice(Native.Device* d, void* user)
    {
        var list = (List<AudioDevice>)GCHandle.FromIntPtr((nint)user).Target!;
        list.Add(new AudioDevice(Native.Utf8(d->Id), Native.Utf8(d->Name), d->IsDefault != 0));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnCdTrack(Native.CdTrack* t, void* user)
    {
        var list = (List<CdTrackInfo>)GCHandle.FromIntPtr((nint)user).Target!;
        list.Add(new CdTrackInfo(t->Number, TimeSpan.FromSeconds(t->Start), TimeSpan.FromSeconds(t->Duration), t->IsAudio != 0));
    }
}

/// <summary>Offline decoder (waveforms, analysis, tests). Not thread-safe.</summary>
public sealed unsafe class AudioDecoder : IDisposable
{
    private nint _h;

    public AudioDecoder(string path)
    {
        nint h;
        Native.Check(Native.yks_decoder_open(path, &h));
        _h = h;
        Native.MediaInfo mi;
        Native.Check(Native.yks_decoder_info(_h, &mi));
        Info = Engine.ToManaged(mi);
    }

    public MediaInfo Info { get; }

    /// <summary>Reads interleaved frames into <paramref name="buffer"/>; returns frames read (0 at the end).</summary>
    public int Read(Span<float> buffer)
    {
        ObjectDisposedException.ThrowIf(_h == 0, this);
        fixed (float* p = buffer)
        {
            var n = Native.yks_decoder_read(_h, p, buffer.Length / Math.Max(1, Info.Channels));
            if (n < 0) throw new EngineException((int)n, Native.LastError());
            return (int)n;
        }
    }

    public void Seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(_h == 0, this);
        Native.Check(Native.yks_decoder_seek(_h, position.TotalSeconds));
    }

    public void Dispose()
    {
        if (_h != 0) Native.yks_decoder_close(_h);
        _h = 0;
    }
}
