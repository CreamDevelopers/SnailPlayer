using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SnailPlayer.Interop;

public enum OutputMode
{
    Shared = 0,
    Exclusive = 1,
    /// <summary>No device, real time (headless).</summary>
    Null = 2,
    /// <summary>No device, as fast as possible (tests).</summary>
    NullFast = 3,
}

public enum PlaybackState
{
    Stopped = 0,
    Playing = 1,
    Paused = 2,
}

public sealed record OutputOptions(OutputMode Mode = OutputMode.Shared, string? DeviceId = null, int BufferMs = 0, int NullSampleRate = 0);

public sealed record OutputStatus(int SampleRate, int Channels, int Bits, OutputMode Mode, bool BitPerfect, TimeSpan Latency, string DeviceName);

public readonly record struct PlaybackPosition(long TrackId, TimeSpan Position, TimeSpan? Duration);

public sealed class TrackEventArgs(long trackId) : EventArgs
{
    public long TrackId { get; } = trackId;
}

public sealed record EffectSpec(string Id, string DllPath, IReadOnlyDictionary<string, double> Parameters);

public sealed class EffectFailedEventArgs(int index, string message) : EventArgs
{
    public int Index { get; } = index;
    public string Message { get; } = message;
}

public sealed class TrackErrorEventArgs(long trackId, string message) : EventArgs
{
    public long TrackId { get; } = trackId;
    public string Message { get; } = message;
}

/// <summary>
/// The playback engine. Thread-safe. Events are raised on an engine thread; marshal to the UI thread yourself.
/// Do not dispose the player from inside one of its event handlers.
/// </summary>
public sealed unsafe class Player : IDisposable
{
    private nint _h;
    private GCHandle _self;

    public Player(OutputOptions? output = null)
    {
        Engine.EnsureCompatible();
        _self = GCHandle.Alloc(this, GCHandleType.Weak);
        var o = output ?? new OutputOptions();
        var id = o.DeviceId is null ? null : System.Text.Encoding.UTF8.GetBytes(o.DeviceId + "\0");
        fixed (byte* idp = id)
        {
            var cfg = new Native.OutputConfig { Mode = (int)o.Mode, DeviceId = idp, BufferMs = (uint)o.BufferMs, NullRate = (uint)o.NullSampleRate };
            nint h;
            var rc = Native.yks_player_create(&cfg, &OnEvent, (void*)GCHandle.ToIntPtr(_self), &h);
            if (rc < 0)
            {
                _self.Free();
                throw new EngineException(rc, Native.LastError());
            }
            _h = h;
        }
    }

    public event EventHandler<TrackEventArgs>? TrackStarted;
    public event EventHandler<TrackEventArgs>? TrackEnded;
    /// <summary>The current track ends within ~15 s and no next track is set (gapless window).</summary>
    public event EventHandler<TrackEventArgs>? NextTrackNeeded;
    public event EventHandler<TrackErrorEventArgs>? TrackFailed;
    public event EventHandler<PlaybackState>? StateChanged;
    public event EventHandler? OutputChanged;
    /// <summary>A KT3 loop wrapped around.</summary>
    public event EventHandler<TrackEventArgs>? Looped;
    /// <summary>An effect plugin stopped and is now bypassed (Index = position in the chain).</summary>
    public event EventHandler<EffectFailedEventArgs>? EffectFailed;

    public PlaybackState State => (PlaybackState)Native.yks_player_state(Handle);

    public PlaybackPosition Position
    {
        get
        {
            double s, d;
            long id;
            Native.Check(Native.yks_player_position(Handle, &s, &d, &id));
            return new PlaybackPosition(id, TimeSpan.FromSeconds(s), d < 0 ? null : TimeSpan.FromSeconds(d));
        }
    }

    public void Play(string path, long trackId, TimeSpan start = default) => Native.Check(Native.yks_player_play(Handle, path, trackId, start.TotalSeconds));
    public void SetNext(string? path, long trackId = 0) => Native.Check(Native.yks_player_set_next(Handle, path, trackId));
    public void Pause() => Native.Check(Native.yks_player_pause(Handle));
    public void Resume() => Native.Check(Native.yks_player_resume(Handle));
    public void Stop() => Native.Check(Native.yks_player_stop(Handle));
    public void Seek(TimeSpan position) => Native.Check(Native.yks_player_seek(Handle, position.TotalSeconds));

    /// <summary>
    /// Record mode: the hand takes the record and stops it. Then <see cref="ScratchMove"/> per pointer move and
    /// <see cref="ScratchEnd"/> on release.
    /// </summary>
    public void ScratchBegin() => Native.Check(Native.yks_player_scratch_begin(Handle));
    /// <summary>The hand turned the record by this much music (seconds, 200° = 1 s, positive forwards).</summary>
    public void ScratchMove(double seconds) => Native.Check(Native.yks_player_scratch_move(Handle, seconds));
    /// <summary>Instead of moves: a hand moving steadily at this speed (1 normal, negative backwards).</summary>
    public void ScratchRate(float rate) => Native.Check(Native.yks_player_scratch_rate(Handle, rate));
    /// <summary>The hand lets go: a still record plays on (or stays stopped), a moving one coasts.</summary>
    public void ScratchEnd() => Native.Check(Native.yks_player_scratch_end(Handle));
    /// <summary>Turntable on: pause brakes the record to a stop and resume spins it up.</summary>
    public void SetTurntable(bool on) => Native.Check(Native.yks_player_set_turntable(Handle, on ? 1 : 0));

    public void SetOutput(OutputOptions o)
    {
        var id = o.DeviceId is null ? null : System.Text.Encoding.UTF8.GetBytes(o.DeviceId + "\0");
        fixed (byte* idp = id)
        {
            var cfg = new Native.OutputConfig { Mode = (int)o.Mode, DeviceId = idp, BufferMs = (uint)o.BufferMs, NullRate = (uint)o.NullSampleRate };
            Native.Check(Native.yks_player_set_output(Handle, &cfg));
        }
    }

    /// <summary>Linear volume 0..1 (smoothed in the engine).</summary>
    public float Volume
    {
        set => Native.Check(Native.yks_player_set_volume(Handle, Math.Clamp(value, 0f, 1f)));
    }

    public TimeSpan Crossfade
    {
        set => Native.Check(Native.yks_player_set_crossfade(Handle, (uint)Math.Max(0, value.TotalMilliseconds)));
    }

    public void SetTrackGain(long trackId, float gainDb) => Native.Check(Native.yks_player_set_track_gain(Handle, trackId, gainDb));

    public void SetEqualizer(ReadOnlySpan<float> frequencies, ReadOnlySpan<float> gainsDb, float preampDb = 0)
    {
        if (frequencies.Length != gainsDb.Length) throw new ArgumentException("frequencies and gains must have the same length");
        fixed (float* f = frequencies)
        fixed (float* g = gainsDb)
        {
            Native.Check(Native.yks_player_set_eq(Handle, f, g, frequencies.Length, preampDb));
        }
    }

    /// <summary>KT3: selects a loop; <paramref name="repeat"/> -1 = forever, 0 = play through.</summary>
    public void SetLoop(int index, int repeat) => Native.Check(Native.yks_player_set_loop(Handle, index, repeat));
    public void SetStemGains(float vocal, float instrumental) => Native.Check(Native.yks_player_set_stem_gains(Handle, vocal, instrumental));

    /// <summary>Log-spaced 20 Hz–20 kHz bands, 0..1, describing what is audible now.</summary>
    public void GetSpectrum(Span<float> bins)
    {
        fixed (float* b = bins) Native.yks_player_spectrum(Handle, b, bins.Length);
    }

    public (float PeakL, float PeakR, float RmsL, float RmsR) GetLevels()
    {
        var peak = stackalloc float[2];
        var rms = stackalloc float[2];
        Native.Check(Native.yks_player_levels(Handle, peak, rms));
        return (peak[0], peak[1], rms[0], rms[1]);
    }

    public int GetWaveform(Span<float> samples)
    {
        fixed (float* s = samples) return Native.yks_player_waveform(Handle, s, samples.Length);
    }

    /// <summary>Replaces the effect chain. Each item is a DSP plugin DLL with initial parameter values.</summary>
    public void SetEffects(IEnumerable<EffectSpec> chain)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(chain.Select(e => new Dictionary<string, object>
        {
            ["id"] = e.Id,
            ["path"] = e.DllPath,
            ["params"] = e.Parameters,
        }));
        Native.Check(Native.yks_player_set_effects(Handle, json));
    }

    public void SetEffectParameter(int index, string param, double value) =>
        Native.Check(Native.yks_player_set_effect_param(Handle, index, param, value));

    public OutputStatus GetOutputStatus()
    {
        Native.OutputStatus st;
        Native.Check(Native.yks_player_output_status(Handle, &st));
        return new OutputStatus((int)st.SampleRate, (int)st.Channels, (int)st.Bits, (OutputMode)st.Mode, st.BitPerfect != 0,
            TimeSpan.FromSeconds(st.Latency), Native.Utf8(st.DeviceName));
    }

    public void Dispose()
    {
        var h = Interlocked.Exchange(ref _h, 0);
        if (h != 0) Native.yks_player_destroy(h);  // joins engine threads; no callbacks after this returns
        if (_self.IsAllocated) _self.Free();
        GC.SuppressFinalize(this);
    }

    ~Player() => Dispose();

    private nint Handle
    {
        get
        {
            var h = _h;
            ObjectDisposedException.ThrowIf(h == 0, this);
            return h;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(Native.Event* e, void* user)
    {
        if (GCHandle.FromIntPtr((nint)user).Target is not Player p) return;
        try
        {
            p.Raise(e->Type, e->TrackId, e->Value, e->Text == null ? null : Native.Utf8(e->Text));
        }
        catch
        {
            // Exceptions must not cross into native code.
        }
    }

    private void Raise(int type, long id, long value, string? text)
    {
        switch (type)
        {
            case 1: StateChanged?.Invoke(this, (PlaybackState)value); break;
            case 2: TrackStarted?.Invoke(this, new TrackEventArgs(id)); break;
            case 3: TrackEnded?.Invoke(this, new TrackEventArgs(id)); break;
            case 4: NextTrackNeeded?.Invoke(this, new TrackEventArgs(id)); break;
            case 5: TrackFailed?.Invoke(this, new TrackErrorEventArgs(id, text ?? "")); break;
            case 6: OutputChanged?.Invoke(this, EventArgs.Empty); break;
            case 7: Looped?.Invoke(this, new TrackEventArgs(id)); break;
            case 8: EffectFailed?.Invoke(this, new EffectFailedEventArgs((int)value, text ?? "")); break;
        }
    }
}
