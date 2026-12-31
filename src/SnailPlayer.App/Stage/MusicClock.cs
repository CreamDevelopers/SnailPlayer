using System.Diagnostics;

namespace SnailPlayer.App.Stage;

/// <summary>
/// The music's position between the engine's steps (audio blocks of ~10 ms): it runs on smoothly at the playback
/// speed and is pulled gently towards the engine; a pause, a seek or a loop follows the engine at once.
/// </summary>
internal sealed class MusicClock
{
    private readonly Queue<(long At, double Pos)> _history = new();
    private double _pos, _shown;
    private long _at;

    public double Now(double engine, long now, double speed)
    {
        _history.Enqueue((now, engine));
        while (_history.Count > 2 && Seconds(now - _history.Peek().At) > 0.15) _history.Dequeue();
        var (at0, pos0) = _history.Peek();
        var span = Seconds(now - at0);
        var steady = span > 0.1 && Math.Abs((engine - pos0) / span - speed) < 0.12;
        var dt = Seconds(now - _at);
        _at = now;
        _pos += dt * speed;
        var error = engine - _pos;
        if (!steady || Math.Abs(error) > 0.06) return _pos = _shown = engine;
        _pos += error * (1 - Math.Exp(-dt * 2));
        return _shown = Math.Max(_shown, _pos);
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
}
