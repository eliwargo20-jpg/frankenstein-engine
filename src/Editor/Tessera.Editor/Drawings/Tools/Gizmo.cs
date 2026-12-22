using System.Numerics;
using Avalonia;
using Avalonia.Media;
using Tessera.Drawings;

namespace Tessera.Editor.Drawings.Tools;

/// <summary>The box with handles around what is selected: drag inside to move, a handle to stretch, the round one to turn.</summary>
public sealed class Gizmo
{
    private const float Reach = 7, TurnAway = 24;
    private Vector2 _side; // -1, 0 or 1 on both axes: which handle
    private bool _turn, _move;
    private Vector2 _start;
    private DrawBox _box;

    private static readonly Vector2[] Sides = [new(-1, -1), new(0, -1), new(1, -1), new(1, 0), new(1, 1), new(0, 1), new(-1, 1), new(-1, 0)];
    private static Vector2 Place(DrawBox b, Vector2 side) => b.Center + side * b.Size / 2;

    /// <summary>Starts a drag when the pointer is on the box or a handle.</summary>
    /// <param name="box">The box around the selection.</param>
    /// <param name="p">The pointer.</param>
    /// <param name="inside">Whether pressing inside the box moves.</param>
    public bool Begin(DrawBox box, DrawPointer p, bool inside = true)
    {
        (_box, _start, _turn, _move, _side) = (box, p.At, false, false, default);
        float reach = Reach * p.Pixel;
        if (Vector2.Distance(p.At, Turn(box, p.Pixel)) <= reach) return _turn = true;
        foreach (var s in Sides)
            if (Vector2.Distance(p.At, Place(box, s)) <= reach && (s.X == 0 || box.Size.X > 0.01f) && (s.Y == 0 || box.Size.Y > 0.01f)) { _side = s; return true; }
        return _move = inside && box.Grow(2 * p.Pixel).Contains(p.At);
    }

    /// <summary>Starts moving from anywhere.</summary>
    public void BeginMove(DrawBox box, DrawPointer p) => (_box, _start, _turn, _move, _side) = (box, p.At, false, true, default);

    public bool IsMoving => _move;

    private static Vector2 Turn(DrawBox b, float pixel) => new(b.Center.X, b.Min.Y - TurnAway * pixel);

    /// <summary>What the drag does so far.</summary>
    public Matrix3x2 Matrix(DrawPointer p)
    {
        var by = p.At - _start;
        if (_move)
        {
            if (p.Shift) by = Math.Abs(by.X) > Math.Abs(by.Y) ? by with { Y = 0 } : by with { X = 0 };
            return Matrix3x2.CreateTranslation(by);
        }
        if (_turn)
        {
            Vector2 a = _start - _box.Center, b = p.At - _box.Center;
            float angle = MathF.Atan2(b.Y, b.X) - MathF.Atan2(a.Y, a.X);
            if (p.Shift) { const float step = MathF.PI / 12; angle = MathF.Round(angle / step) * step; }
            return Matrix3x2.CreateRotation(angle, _box.Center);
        }
        var size = Vector2.Max(_box.Size, new(0.01f));
        var fix = p.Alt ? _box.Center : Place(_box, -_side); // the opposite side stays where it is
        var scale = new Vector2(_side.X == 0 ? 1 : (size.X * (p.Alt ? 0.5f : 1) + by.X * _side.X) / (size.X * (p.Alt ? 0.5f : 1)), _side.Y == 0 ? 1 : (size.Y * (p.Alt ? 0.5f : 1) + by.Y * _side.Y) / (size.Y * (p.Alt ? 0.5f : 1)));
        if (p.Shift && _side is { X: not 0, Y: not 0 }) scale = new(Math.Abs(scale.X - 1) > Math.Abs(scale.Y - 1) ? scale.X : scale.Y); // keep the form
        // Never exactly flat: it could not be made bigger again.
        scale = new(Math.Abs(scale.X) < 0.01f ? 0.01f : scale.X, Math.Abs(scale.Y) < 0.01f ? 0.01f : scale.Y);
        return Matrix3x2.CreateScale(scale, fix);
    }

    public static void Draw(DrawingContext ctx, ICanvasView view, DrawBox box)
    {
        IPen dark = new Pen(Tokens.Background, 3), light = new Pen(Tokens.Accent, 1);
        Point a = view.ToScreen(box.Min), b = view.ToScreen(box.Max), top = new((a.X + b.X) / 2, a.Y), turn = top - new Avalonia.Vector(0, TurnAway);
        foreach (var pen in new[] { dark, light }) { ctx.DrawRectangle(null, pen, new Rect(a, b)); ctx.DrawLine(pen, top, turn); }
        foreach (var s in Sides)
        {
            var p = view.ToScreen(Place(box, s));
            ctx.DrawRectangle(Tokens.Accent, new Pen(Tokens.Background, 1), new Rect(p.X - 4, p.Y - 4, 8, 8));
        }
        ctx.DrawEllipse(Tokens.Accent, new Pen(Tokens.Background, 1), turn, 5, 5);
    }
}
