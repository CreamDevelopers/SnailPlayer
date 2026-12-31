namespace SnailPlayer.Interop;

/// <summary>
/// KT4 video, frame by frame, as the KT3 web player shows it: for every moment of the music the frame that belongs
/// there, forwards, backwards and at any speed. The engine decodes (hardware) and caches around the playhead; ask
/// for frames with the music's position (it follows scratches, loops and brakes by itself).
/// </summary>
public sealed unsafe class VideoFrames : IDisposable
{
    private nint _v;

    private VideoFrames(nint v, int w, int h)
    {
        _v = v;
        Width = w;
        Height = h;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The video of a KT4, scaled to fit maxWidth x maxHeight; null when Windows cannot decode it.</summary>
    public static VideoFrames? Open(Kt3Video video, int maxWidth, int maxHeight)
    {
        nint v;
        if (Native.yks_video_open(video.Path, (ulong)video.Offset, (ulong)video.Length, maxWidth, maxHeight, &v) != 0 || v == 0) return null;
        int w, h;
        Native.yks_video_size(v, &w, &h);
        return new VideoFrames(v, w, h);
    }

    /// <summary>
    /// Copies the frame for this moment into <paramref name="bgra"/> (Width x Height x 4) when it differs from the last
    /// one; false when the last one stands. Any thread, one caller at a time.
    /// </summary>
    public bool Frame(double seconds, byte[] bgra) => Frame(seconds, bgra, out _);

    /// <summary>As <see cref="Frame(double, byte[])"/>; <paramref name="pts"/> is the frame's own time (seconds).</summary>
    public bool Frame(double seconds, byte[] bgra, out double pts)
    {
        pts = 0;
        if (_v == 0 || bgra.Length < Width * Height * 4) return false;
        double t;
        fixed (byte* p = bgra)
        {
            if (Native.yks_video_frame(_v, seconds, p, Width * 4, &t) == 0) return false;
        }
        pts = t;
        return true;
    }

    public void Dispose()
    {
        var v = Interlocked.Exchange(ref _v, 0);
        if (v != 0) Native.yks_video_close(v);
    }
}
