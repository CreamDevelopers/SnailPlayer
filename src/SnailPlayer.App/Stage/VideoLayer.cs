using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using SnailPlayer.Core.Theme;
using SnailPlayer.Interop;
using Windows.Graphics.DirectX;

namespace SnailPlayer.App.Stage;

/// <summary>
/// The video of a KT4 (or MP4 ...): for every refresh, the frame that belongs to the music's position, so the picture
/// follows seeks, loops and the playback speed by itself. Frames are fetched and handed to the GPU on a thread of their
/// own, so the scene never waits for one.
/// </summary>
internal sealed class VideoLayer : IDisposable
{
    private const double ColorsEvery = 2.5;
    private const int ColorsWidth = 96;
    private readonly VideoFrames _frames;
    private readonly byte[] _pixels;
    private readonly Lock _swap = new();
    private readonly AutoResetEvent _asked = new(false);
    private readonly Thread _worker;
    private CanvasBitmap? _shown, _ready, _spare;
    private CanvasDevice? _device;
    private double _at;
    private volatile bool _quit;
    private long _colorsAt;

    private VideoLayer(VideoFrames frames)
    {
        _frames = frames;
        _pixels = new byte[frames.Width * frames.Height * 4];
        _colorsAt = Stopwatch.GetTimestamp() - (long)(ColorsEvery * Stopwatch.Frequency);
        _worker = new Thread(Run) { IsBackground = true, Name = "video" };
        _worker.Start();
    }

    /// <summary>Null when this PC cannot decode the video.</summary>
    public static VideoLayer? Open(Kt3Video video) => VideoFrames.Open(video, 1920, 1080) is { } f ? new VideoLayer(f) : null;

    /// <summary>Colours of the picture, now and then (thread pool).</summary>
    public Action<Palette>? ColorsRead { get; set; }

    /// <summary>The picture for this moment (scene thread); null until the first frame is decoded.</summary>
    public CanvasBitmap? Picture(ICanvasResourceCreator device, double seconds)
    {
        lock (_swap)
        {
            _device = device.Device;
            _at = Math.Max(0, seconds);
            if (_ready is not null)
            {
                _spare?.Dispose();
                (_spare, _shown, _ready) = (_shown, _ready, null);
            }
            if (_shown is not null && _shown.Device != _device)
            {
                _shown.Dispose();
                _shown = null;
            }
        }
        _asked.Set();
        return _shown;
    }

    private void Run()
    {
        var pending = false;  // a frame fetched but not on the GPU yet (the device was lost)
        while (true)
        {
            _asked.WaitOne();
            if (_quit) return;
            CanvasDevice? device;
            double at;
            lock (_swap) (device, at) = (_device, _at);
            if (device is null || !(_frames.Frame(at, _pixels) || pending)) continue;
            pending = true;
            CanvasBitmap? b;
            lock (_swap) (b, _spare) = (_spare, null);
            try
            {
                if (b is null || b.Device != device)
                {
                    b?.Dispose();
                    b = null;
                    b = CanvasBitmap.CreateFromBytes(device, _pixels, _frames.Width, _frames.Height, DirectXPixelFormat.B8G8R8A8UIntNormalized);
                }
                else b.SetPixelBytes(_pixels);
            }
            catch (Exception x) when (x is System.Runtime.InteropServices.COMException or ArgumentException or ObjectDisposedException)
            {
                b?.Dispose();
                continue;  // the scene makes a new device
            }
            pending = false;
            lock (_swap)
            {
                if (_ready is not null) _spare = _ready;  // not shown in time
                _ready = b;
            }
            var now = Stopwatch.GetTimestamp();
            if (now - _colorsAt <= ColorsEvery * Stopwatch.Frequency) continue;
            _colorsAt = now;
            ReadColors();
        }
    }

    private void ReadColors()
    {
        int width = _frames.Width, height = _frames.Height, h = Math.Max(1, height * ColorsWidth / width);
        var small = new byte[ColorsWidth * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < ColorsWidth; x++)
            {
                int from = (y * height / h * width + x * width / ColorsWidth) * 4, to = (y * ColorsWidth + x) * 4;
                (small[to], small[to + 1], small[to + 2], small[to + 3]) = (_pixels[from], _pixels[from + 1], _pixels[from + 2], 255);
            }
        Task.Run(() => ColorsRead?.Invoke(ColorExtractor.Extract(small, ColorsWidth, h)));
    }

    public void Dispose()
    {
        ColorsRead = null;
        _quit = true;
        _asked.Set();
        _worker.Join();
        _frames.Dispose();
        _asked.Dispose();
        _shown?.Dispose();
        _ready?.Dispose();
        _spare?.Dispose();
    }
}
