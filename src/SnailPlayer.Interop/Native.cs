using System.Runtime.InteropServices;

namespace SnailPlayer.Interop;

/// <summary>Raw P/Invoke declarations for native/engine/include/yks/yks_engine.h.</summary>
internal static unsafe partial class Native
{
    private const string Lib = "yks_engine";

    public const int AbiVersion = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct MediaInfo
    {
        public double Duration;
        public uint SampleRate;
        public uint Channels;
        public uint BitsPerSample;
        public uint Reserved;
        public fixed byte Codec[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Kt3Loop
    {
        public double Start;
        public double End;
        public uint CrossfadeMs;
        public fixed byte Name[100];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Device
    {
        public fixed byte Id[256];
        public fixed byte Name[256];
        public int IsDefault;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputConfig
    {
        public int Mode;
        public byte* DeviceId;
        public uint BufferMs;
        public uint NullRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Event
    {
        public int Type;
        public long TrackId;
        public long Value;
        public byte* Text;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputStatus
    {
        public uint SampleRate;
        public uint Channels;
        public uint Bits;
        public int Mode;
        public int BitPerfect;
        public double Latency;
        public fixed byte DeviceName[256];
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CdTrack
    {
        public int Number;
        public double Start;
        public double Duration;
        public int IsAudio;
    }

    [LibraryImport(Lib, EntryPoint = "yks_abi_version")] public static partial int yks_abi_version();
    [LibraryImport(Lib, EntryPoint = "yks_version_string")] public static partial byte* yks_version_string();
    [LibraryImport(Lib, EntryPoint = "yks_last_error")] public static partial byte* yks_last_error();

    [LibraryImport(Lib, EntryPoint = "yks_probe", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_probe(string path, MediaInfo* info);

    [LibraryImport(Lib, EntryPoint = "yks_decoder_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_decoder_open(string path, nint* decoder);
    [LibraryImport(Lib, EntryPoint = "yks_decoder_close")] public static partial void yks_decoder_close(nint d);
    [LibraryImport(Lib, EntryPoint = "yks_decoder_info")] public static partial int yks_decoder_info(nint d, MediaInfo* info);
    [LibraryImport(Lib, EntryPoint = "yks_decoder_read")] public static partial long yks_decoder_read(nint d, float* output, long frames);
    [LibraryImport(Lib, EntryPoint = "yks_decoder_seek")] public static partial int yks_decoder_seek(nint d, double seconds);

    [LibraryImport(Lib, EntryPoint = "yks_kt3_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_kt3_open(string path, nint* k);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_close")] public static partial void yks_kt3_close(nint k);

    [LibraryImport(Lib, EntryPoint = "yks_video_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_video_open(string path, ulong offset, ulong len, int maxW, int maxH, nint* v);
    [LibraryImport(Lib, EntryPoint = "yks_video_close")] public static partial void yks_video_close(nint v);
    [LibraryImport(Lib, EntryPoint = "yks_video_size")] public static partial int yks_video_size(nint v, int* w, int* h);
    [LibraryImport(Lib, EntryPoint = "yks_video_frame")] public static partial int yks_video_frame(nint v, double seconds, byte* bgra, int stride, double* pts);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_meta_json")] public static partial int yks_kt3_meta_json(nint k, byte** json, nuint* len);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_lyrics_count")] public static partial int yks_kt3_lyrics_count(nint k);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_lyric")] public static partial int yks_kt3_lyric(nint k, int index, double* time, byte** text, nuint* len);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_sparks")] public static partial int yks_kt3_sparks(nint k, float** times, nuint* count);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_video")] public static partial int yks_kt3_video(nint k, ulong* offset, ulong* len, int* format);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_thumbnail")] public static partial int yks_kt3_thumbnail(nint k, byte** data, nuint* len);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_loop_count")] public static partial int yks_kt3_loop_count(nint k);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_get_loop")] public static partial int yks_kt3_get_loop(nint k, int index, Kt3Loop* loop);
    [LibraryImport(Lib, EntryPoint = "yks_kt3_has_stems")] public static partial int yks_kt3_has_stems(nint k);

    [LibraryImport(Lib, EntryPoint = "yks_enum_devices")]
    public static partial int yks_enum_devices(delegate* unmanaged[Cdecl]<Device*, void*, void> cb, void* user);

    [LibraryImport(Lib, EntryPoint = "yks_player_create")]
    public static partial int yks_player_create(OutputConfig* cfg, delegate* unmanaged[Cdecl]<Event*, void*, void> cb, void* user, nint* player);
    [LibraryImport(Lib, EntryPoint = "yks_player_destroy")] public static partial void yks_player_destroy(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_output")] public static partial int yks_player_set_output(nint p, OutputConfig* cfg);
    [LibraryImport(Lib, EntryPoint = "yks_player_play", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_player_play(nint p, string path, long trackId, double start);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_next", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_player_set_next(nint p, string? path, long trackId);
    [LibraryImport(Lib, EntryPoint = "yks_player_pause")] public static partial int yks_player_pause(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_resume")] public static partial int yks_player_resume(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_stop")] public static partial int yks_player_stop(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_seek")] public static partial int yks_player_seek(nint p, double seconds);
    [LibraryImport(Lib, EntryPoint = "yks_player_scratch_begin")] public static partial int yks_player_scratch_begin(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_scratch_move")] public static partial int yks_player_scratch_move(nint p, double seconds);
    [LibraryImport(Lib, EntryPoint = "yks_player_scratch_rate")] public static partial int yks_player_scratch_rate(nint p, float rate);
    [LibraryImport(Lib, EntryPoint = "yks_player_scratch_end")] public static partial int yks_player_scratch_end(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_turntable")] public static partial int yks_player_set_turntable(nint p, int on);
    [LibraryImport(Lib, EntryPoint = "yks_player_state")] public static partial int yks_player_state(nint p);
    [LibraryImport(Lib, EntryPoint = "yks_player_position")] public static partial int yks_player_position(nint p, double* seconds, double* duration, long* trackId);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_volume")] public static partial int yks_player_set_volume(nint p, float linear);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_crossfade")] public static partial int yks_player_set_crossfade(nint p, uint ms);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_track_gain")] public static partial int yks_player_set_track_gain(nint p, long trackId, float gainDb);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_eq")] public static partial int yks_player_set_eq(nint p, float* freqs, float* gains, int count, float preampDb);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_loop")] public static partial int yks_player_set_loop(nint p, int index, int repeat);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_stem_gains")] public static partial int yks_player_set_stem_gains(nint p, float vocal, float inst);
    [LibraryImport(Lib, EntryPoint = "yks_player_spectrum")] public static partial int yks_player_spectrum(nint p, float* bins, int count);
    [LibraryImport(Lib, EntryPoint = "yks_player_levels")] public static partial int yks_player_levels(nint p, float* peak2, float* rms2);
    [LibraryImport(Lib, EntryPoint = "yks_player_waveform")] public static partial int yks_player_waveform(nint p, float* output, int count);
    [LibraryImport(Lib, EntryPoint = "yks_player_output_status")] public static partial int yks_player_output_status(nint p, OutputStatus* status);

    [LibraryImport(Lib, EntryPoint = "yks_cd_tracks", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_cd_tracks(string drive, delegate* unmanaged[Cdecl]<CdTrack*, void*, void> cb, void* user);

    [LibraryImport(Lib, EntryPoint = "yks_plugins_register", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_plugins_register(string id, string dllPath, int kind, string extensions);
    [LibraryImport(Lib, EntryPoint = "yks_plugins_unregister", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_plugins_unregister(string id);
    [LibraryImport(Lib, EntryPoint = "yks_plugins_inspect", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_plugins_inspect(string dllPath, byte* json, nuint size);
    [LibraryImport(Lib, EntryPoint = "yks_read_tags", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_read_tags(string path, byte* json, nuint size);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_effects", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_player_set_effects(nint p, string json);
    [LibraryImport(Lib, EntryPoint = "yks_player_set_effect_param", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_player_set_effect_param(nint p, int index, string param, double value);
    [LibraryImport(Lib, EntryPoint = "yks_sandbox_start", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_sandbox_start(string exe, string args, nint* sandbox, nint* stdinWrite, nint* stdoutRead);
    [LibraryImport(Lib, EntryPoint = "yks_sandbox_start_ex", StringMarshalling = StringMarshalling.Utf8)]
    public static partial int yks_sandbox_start_ex(string exe, string args, int processLimit, nint* sandbox, nint* stdinWrite, nint* stdoutRead);
    [LibraryImport(Lib, EntryPoint = "yks_sandbox_alive")] public static partial int yks_sandbox_alive(nint s);
    [LibraryImport(Lib, EntryPoint = "yks_sandbox_close")] public static partial void yks_sandbox_close(nint s);

    public static string Utf8(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((nint)p) ?? "";
    public static string Utf8(byte* p, nuint len) => p == null ? "" : System.Text.Encoding.UTF8.GetString(p, checked((int)len));
    public static string LastError() => Utf8(yks_last_error());

    public static void Check(int rc)
    {
        if (rc < 0) throw new EngineException(rc, LastError());
    }
}

public sealed class EngineException(int code, string message) : Exception(string.IsNullOrEmpty(message) ? $"Engine error {code}" : message)
{
    public int Code { get; } = code;
}
