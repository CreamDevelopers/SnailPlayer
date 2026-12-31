using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Windows.UI;

namespace SnailPlayer.App.Stage;

/// <summary>How the snail stands: withdrawn into its shell (Hide 1, paused) or crawling, its shell a turning record.</summary>
internal readonly record struct SnailPose(float Hide, float Stretch, float Nod, float Spin);

/// <summary>The player's snail: a soft body carrying a record. Drawn 100 units high, facing the way the music goes.</summary>
internal static class Snail
{
    private static readonly CanvasStrokeStyle Round = new() { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
    private static readonly Color Body = Color.FromArgb(255, 0xF6, 0xE9, 0xDC);
    private static readonly Color Disc = Color.FromArgb(255, 0x1B, 0x1D, 0x23);

    public static void Draw(CanvasDrawingSession ds, Vector2 foot, float height, float angle, Color label, SnailPose p)
    {
        var before = ds.Transform;
        ds.Transform = Matrix3x2.CreateScale(height / 100) * Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(foot) * before;
        var o = 1 - p.Hide;
        var tail = -58 * Mix(1, 0.62f, p.Hide) + 5 * p.Stretch * o;
        var chest = Mix(20, 44, o) + 5 * p.Stretch * o;
        var head = new Vector2(chest + 10 * o, Mix(-12, -50, o) + p.Nod * o);

        void Shape(Color c, float grow)
        {
            using (var b = new CanvasPathBuilder(ds))
            {
                b.BeginFigure(tail, -3);
                b.AddLine(chest - 14, -7);
                b.AddCubicBezier(new(chest + 6, -8), new(head.X - 8, head.Y + 26), head);
                b.EndFigure(CanvasFigureLoop.Open);
                using var g = CanvasGeometry.CreatePath(b);
                ds.DrawGeometry(g, c, 14 + grow, Round);
            }
            if (o > 0.05f)
            {
                var sway = 3 * p.Stretch;
                foreach (var (dx, dy) in new[] { (3f, -25f), (17f, -20f) })
                {
                    var eye = head + new Vector2(dx + sway, dy) * o;
                    ds.DrawLine(head + new Vector2(1, -3), eye, c, 4.5f + grow, Round);
                    ds.FillCircle(eye, 4.6f + grow / 2, c);
                }
            }
        }
        Shape(Body, 0);

        // the shell
        var at = new Vector2(-12, -44 + 3 * p.Stretch * o + 4 * p.Hide);
        const float r = 38;
        ds.FillCircle(at, r, Disc);
        foreach (var g in new[] { 33f, 28f, 23f }) ds.DrawCircle(at, g, Color.FromArgb(46, 255, 255, 255), 1.3f);
        // the light on the grooves stands still; the label's mark turns
        for (var i = 0; i < 2; i++)
        {
            using var b = new CanvasPathBuilder(ds);
            b.BeginFigure(at);
            b.AddArc(at, r - 2, r - 2, -2.2f + i * MathF.PI, 0.5f);
            b.EndFigure(CanvasFigureLoop.Closed);
            using var wedge = CanvasGeometry.CreatePath(b);
            ds.FillGeometry(wedge, Color.FromArgb(38, 255, 255, 255));
        }
        ds.FillCircle(at, 15.5f, label);
        var mark = new Vector2(MathF.Cos(p.Spin), MathF.Sin(p.Spin));
        ds.DrawLine(at + mark * 6.5f, at + mark * 12.5f, Color.FromArgb(220, 255, 255, 255), 3.4f, Round);
        ds.FillCircle(at, 2.8f, Body);
        ds.DrawCircle(at, r, Color.FromArgb(60, 255, 255, 255), 1.2f);
        ds.Transform = before;
    }

    private static float Mix(float a, float b, float t) => a + (b - a) * t;
}
