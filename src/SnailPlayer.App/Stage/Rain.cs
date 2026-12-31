using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.UI;
using Windows.UI;

namespace SnailPlayer.App.Stage;

/// <summary>Raindrops on the glass in front of the blurred cover: each shows it upside down, as a drop does.</summary>
internal sealed class Rain
{
    private sealed class Drop
    {
        public Vector2 P;
        public float R, Speed, Wait, Trail, Life;
    }

    private readonly Random _rng = new(7);
    private readonly List<Drop> _beads = [];
    private readonly List<Drop> _runners = [];
    private readonly List<Drop> _trails = [];
    private Vector2 _size;

    private float Next(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    private void Fill(Vector2 size)
    {
        _size = size;
        _beads.Clear();
        _runners.Clear();
        _trails.Clear();
        var n = (int)Math.Clamp(size.X * size.Y / 7000, 40, 220);
        for (var i = 0; i < n; i++) _beads.Add(Bead());
        for (var i = 0; i < Math.Max(4, n / 14); i++) _runners.Add(Runner(Next(0, size.Y)));
    }

    private Drop Bead() => new() { P = new(Next(0, _size.X), Next(0, _size.Y)), R = 1.2f + MathF.Pow((float)_rng.NextDouble(), 3) * 5.5f };

    private Drop Runner(float y) => new() { P = new(Next(0, _size.X), y), R = Next(5, 10), Wait = Next(0, 9) };

    /// <param name="energy">0..1 loudness: the louder, the sooner a drop lets go.</param>
    public void Step(Vector2 size, float dt, float energy)
    {
        if (Math.Abs(size.X - _size.X) > 1 || Math.Abs(size.Y - _size.Y) > 1) Fill(size);
        foreach (var t in _trails) t.Life -= dt;
        _trails.RemoveAll(t => t.Life <= 0);
        foreach (var d in _runners)
        {
            d.Wait -= dt * (0.5f + 2.2f * energy);
            if (d.Wait > 0) continue;
            d.Speed += (60 + 26 * d.R - d.Speed) * Math.Min(1, dt * 1.6f);
            var step = d.Speed * dt;
            d.P.Y += step;
            d.P.X += MathF.Sin(d.P.Y * 0.045f + d.R) * step * 0.09f;
            d.Trail += step;
            if (d.Trail > 22)
            {
                // leaves small beads behind, which dry
                d.Trail = Next(-34, 8);
                if (_trails.Count < 160) _trails.Add(new Drop { P = d.P - new Vector2(Next(-2.5f, 2.5f), d.R), R = Next(0.9f, 2.6f), Life = Next(2, 7) });
            }
            for (var i = 0; i < _beads.Count; i++)
                if (Math.Abs(_beads[i].P.X - d.P.X) < d.R && _beads[i].P.Y > d.P.Y && _beads[i].P.Y - d.P.Y < d.R * 1.2f)
                    _beads[i] = Bead();
            if (_rng.NextDouble() < dt * 0.22) (d.Wait, d.Speed) = (Next(0.6f, 3), 0);  // catches on the glass
            if (d.P.Y > _size.Y + 20) (d.P, d.R, d.Speed, d.Wait) = (new(Next(0, _size.X), -14), Next(5, 10), 0, Next(1, 9));
        }
    }

    public void Draw(CanvasDrawingSession ds, CanvasBitmap lens, float opacity)
    {
        using var brush = new CanvasImageBrush(ds, lens) { ExtendX = CanvasEdgeBehavior.Clamp, ExtendY = CanvasEdgeBehavior.Clamp, Opacity = opacity };
        var c = new Vector2((float)lens.Size.Width / 2, (float)lens.Size.Height / 2);
        foreach (var d in _beads) One(ds, brush, c, d, opacity);
        foreach (var d in _trails) ds.FillCircle(d.P, d.R, A(Colors.White, 0.2f * opacity * Math.Min(1, d.Life / 2)));
        foreach (var d in _runners) One(ds, brush, c, d, opacity);
    }

    private static void One(CanvasDrawingSession ds, CanvasImageBrush brush, Vector2 c, Drop d, float opacity)
    {
        var ry = d.R * (1.12f + Math.Min(0.5f, d.Speed / 500));
        if (d.R < 2)
        {
            ds.FillCircle(d.P, d.R, A(Colors.White, 0.2f * opacity));
            return;
        }
        var s = 2.6f * ry / (c.Y * 2);
        brush.Transform = Matrix3x2.CreateTranslation(-c) * Matrix3x2.CreateScale(-s) * Matrix3x2.CreateTranslation(d.P);
        ds.FillEllipse(d.P + new Vector2(0, 1.2f), d.R + 0.8f, ry + 0.8f, A(Colors.Black, 0.28f * opacity));
        ds.FillEllipse(d.P, d.R, ry, brush);
        ds.FillEllipse(d.P + new Vector2(-0.32f * d.R, -0.42f * ry), d.R * 0.24f, d.R * 0.17f, A(Colors.White, 0.75f * opacity));
    }

    private static Color A(Color c, float a) => Color.FromArgb((byte)(Math.Clamp(a, 0, 1) * 255), c.R, c.G, c.B);
}
