using SnailPlayer.Interop;

namespace SnailPlayer.App.Services;

/// <summary>The loudness of a whole song as 0..1 steps: the hill the snail climbs.</summary>
internal static class Waveform
{
    private const int Steps = 220;
    private static readonly Dictionary<string, float[]> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<float[]?> ReadAsync(string path, TimeSpan duration, CancellationToken ct)
    {
        lock (Cache) if (Cache.TryGetValue(path, out var known)) return known;
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromHours(2)) return null;
        var wave = await Task.Run(() => Read(path, duration, ct), ct);
        if (wave is not null)
            lock (Cache)
            {
                if (Cache.Count > 200) Cache.Clear();
                Cache[path] = wave;
            }
        return wave;
    }

    private static float[]? Read(string path, TimeSpan duration, CancellationToken ct)
    {
        try
        {
            using var d = new AudioDecoder(path);
            var channels = Math.Max(1, d.Info.Channels);
            var total = duration.TotalSeconds * d.Info.SampleRate;
            var sum = new double[Steps];
            var count = new long[Steps];
            var buffer = new float[8192 * channels];
            long frame = 0;
            int n;
            while ((n = d.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                var i = (int)Math.Min(Steps - 1, frame / total * Steps);
                for (var k = 0; k < n * channels; k += 4) sum[i] += buffer[k] * buffer[k];
                count[i] += n * channels / 4;
                frame += n;
            }
            var rms = sum.Select((s, i) => count[i] > 0 ? Math.Sqrt(s / count[i]) : 0).ToArray();
            var top = Math.Max(1e-4, rms.Order().ElementAt(Steps * 97 / 100));
            var v = rms.Select(x => (float)Math.Pow(Math.Clamp(x / top, 0, 1), 1.4)).ToArray();
            // hills, not spikes
            for (var pass = 0; pass < 3; pass++)
                v = [.. v.Select((x, i) => (v[Math.Max(0, i - 1)] + 2 * x + v[Math.Min(Steps - 1, i + 1)]) / 4)];
            float lo = v.Min(), hi = Math.Max(lo + 0.05f, v.Max());
            return [.. v.Select(x => (x - lo) / (hi - lo))];
        }
        catch (EngineException)
        {
            return null;
        }
    }
}
