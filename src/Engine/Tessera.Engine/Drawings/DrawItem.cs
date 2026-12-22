using System.Numerics;
using Tessera.Core;

namespace Tessera.Drawings;

public enum PaintKind { None, Solid, Linear, Radial }

/// <summary>What a shape is filled with: nothing, one color, or a gradient from <paramref name="A"/> to <paramref name="B"/>.</summary>
/// <param name="Kind">One color, or a gradient along a line or from the middle.</param>
/// <param name="A">The color, or the first one of a gradient.</param>
/// <param name="B">The last color of a gradient.</param>
/// <param name="Angle">Direction of a straight gradient in degrees: 0 goes to the right, 90 goes down.</param>
public sealed record DrawPaint(PaintKind Kind, Rgba A = default, Rgba B = default, float Angle = 0)
{
    public static readonly DrawPaint None = new(PaintKind.None);
    public static DrawPaint Solid(Rgba color) => new(PaintKind.Solid, color, color);

    /// <summary>Where the gradient starts and ends in a shape with these bounds. A round one starts in the middle.</summary>
    public (Vector2 From, Vector2 To) Line(DrawBox box)
    {
        var half = box.Size / 2;
        if (Kind == PaintKind.Radial) return (box.Center, box.Center + new Vector2(Math.Max(0.01f, Math.Max(half.X, half.Y)), 0));
        var (sin, cos) = MathF.SinCos(Angle * MathF.PI / 180);
        var reach = new Vector2(cos, sin) * Math.Max(0.01f, Math.Abs(cos) * half.X + Math.Abs(sin) * half.Y);
        return (box.Center - reach, box.Center + reach);
    }

    /// <summary>The color at a point of a shape with these bounds.</summary>
    public Rgba At(Vector2 p, DrawBox box)
    {
        if (Kind is PaintKind.None) return default;
        if (Kind is PaintKind.Solid) return A;
        var (from, to) = Line(box);
        float length = Vector2.Distance(from, to), t = Math.Clamp(Kind == PaintKind.Radial ? Vector2.Distance(p, from) / length : Vector2.Dot(p - from, to - from) / (length * length), 0, 1);
        byte Mix(byte a, byte b) => (byte)MathF.Round(a + (b - a) * t);
        return new(Mix(A.R, B.R), Mix(A.G, B.G), Mix(A.B, B.B), Mix(A.A, B.A));
    }
}

public enum LineCap { Round, Flat, Square }
public enum LineJoin { Round, Sharp, Cut }
public enum LineDash { Solid, Dashed, Dotted }

/// <summary>How the outline of a shape is drawn. A width of 0 draws none.</summary>
public sealed record DrawStroke(Rgba Color, float Width, LineCap Cap = LineCap.Round, LineJoin Join = LineJoin.Round, LineDash Dash = LineDash.Solid)
{
    public static readonly DrawStroke None = new(Rgba.Black, 0);
    public bool Visible => Width > 0 && Color.A > 0;
    /// <summary>Length of the dashes and of the gaps between them, or null for an unbroken line.</summary>
    public (float On, float Off)? Dashes => Dash switch { LineDash.Dashed => (Width * 3, Width * 2.5f), LineDash.Dotted => (0.01f, Width * 2), _ => null };
}

/// <summary>Something in a vector layer that can be selected.</summary>
public abstract class DrawItem
{
    /// <summary>Stays the same while it is changed, moved between layers, undone and saved.</summary>
    public string Id { get; set; } = Ids.New();
    public float Opacity { get; set; } = 1;

    public abstract DrawBox? Bounds { get; }
    public abstract void Transform(Matrix3x2 m);
    public abstract bool Hit(Vector2 p, float tolerance);
    /// <summary>A copy that is changed apart from this one. It keeps the id.</summary>
    public abstract DrawItem Clone();

    /// <summary>A copy to put beside this one, with ids of its own.</summary>
    public DrawItem Copy()
    {
        var copy = Clone();
        foreach (var i in copy.AndInside()) i.Id = Ids.New();
        return copy;
    }

    /// <summary>This item and, for a group, everything in it.</summary>
    public virtual IEnumerable<DrawItem> AndInside() { yield return this; }

    protected static float ScaleOf(Matrix3x2 m) => MathF.Sqrt(Math.Abs(m.M11 * m.M22 - m.M12 * m.M21));
}

/// <summary>A shape made of outlines. Rectangles, circles, stars and lines drawn by hand are all this, so all can be edited the same way.</summary>
public sealed class DrawPathItem : DrawItem
{
    public List<DrawContour> Contours { get; } = [];
    public DrawPaint Fill { get; set; } = DrawPaint.None;
    public DrawStroke Stroke { get; set; } = DrawStroke.None;

    public DrawPathItem() { }
    public DrawPathItem(IEnumerable<DrawContour> contours) => Contours.AddRange(contours);
    public DrawPathItem(params DrawContour[] contours) => Contours.AddRange(contours);

    /// <summary>Around the outline itself, without the width of the line.</summary>
    public override DrawBox? Bounds => DrawBox.Around(Contours.SelectMany(c => c.Flatten()));

    public override void Transform(Matrix3x2 m)
    {
        foreach (var c in Contours) for (int i = 0; i < c.Nodes.Count; i++) c.Nodes[i] = c.Nodes[i].Transform(m);
        Stroke = Stroke with { Width = Stroke.Width * ScaleOf(m) };
    }

    public override bool Hit(Vector2 p, float tolerance)
    {
        if (Bounds is not { } b || !b.Grow(tolerance + Stroke.Width / 2).Contains(p)) return false;
        if (Fill.Kind != PaintKind.None && DrawMath.Inside(Contours, p)) return true;
        float reach = tolerance + (Stroke.Visible ? Stroke.Width / 2 : 0);
        foreach (var c in Contours)
        {
            var points = c.Flatten();
            for (int i = 0; i + 1 < points.Count; i++) if (DrawMath.DistanceToLine(p, points[i], points[i + 1]) <= reach) return true;
        }
        return false;
    }

    public override DrawItem Clone()
    {
        var copy = new DrawPathItem(Contours.Select(c => c.Clone())) { Id = Id, Opacity = Opacity, Fill = Fill, Stroke = Stroke };
        return copy;
    }
}

/// <summary>Letters that stay editable.</summary>
public sealed class DrawTextItem : DrawItem
{
    /// <summary>Distance between two lines, for a font size of 1.</summary>
    public const float LineHeight = 1.2f;
    public string Text { get; set; } = "Text";
    public string Font { get; set; } = "Arial";
    public float FontSize { get; set; } = 32;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public Rgba Color { get; set; } = Rgba.Black;
    /// <summary>Where it is and how it is turned and stretched. The text itself starts at 0, 0.</summary>
    public Matrix3x2 Matrix { get; set; } = Matrix3x2.Identity;
    /// <summary>Width and height of the letters before <see cref="Matrix"/>. The view that draws the text measures it.</summary>
    public Vector2 Size { get; set; } = new(64, 38);

    private Vector2[] Corners() => [Vector2.Transform(default, Matrix), Vector2.Transform(new(Size.X, 0), Matrix), Vector2.Transform(Size, Matrix), Vector2.Transform(new(0, Size.Y), Matrix)];
    public override DrawBox? Bounds => DrawBox.Around(Corners());
    public override void Transform(Matrix3x2 m) => Matrix *= m;
    public override bool Hit(Vector2 p, float tolerance) =>
        Matrix3x2.Invert(Matrix, out var back) && new DrawBox(default, Size).Grow(tolerance).Contains(Vector2.Transform(p, back));
    public override DrawItem Clone() => new DrawTextItem { Id = Id, Opacity = Opacity, Text = Text, Font = Font, FontSize = FontSize, Bold = Bold, Italic = Italic, Color = Color, Matrix = Matrix, Size = Size };
}

/// <summary>Items that are selected and moved as one. Groups can be in groups.</summary>
public sealed class DrawGroupItem : DrawItem
{
    public List<DrawItem> Items { get; } = [];
    public DrawGroupItem() { }
    public DrawGroupItem(IEnumerable<DrawItem> items) => Items.AddRange(items);

    public override DrawBox? Bounds
    {
        get
        {
            DrawBox? all = null;
            foreach (var i in Items) if (i.Bounds is { } b) all = all?.Union(b) ?? b;
            return all;
        }
    }
    public override void Transform(Matrix3x2 m) { foreach (var i in Items) i.Transform(m); }
    public override bool Hit(Vector2 p, float tolerance) => Items.Any(i => i.Hit(p, tolerance));
    public override DrawItem Clone() => new DrawGroupItem(Items.Select(i => i.Clone())) { Id = Id, Opacity = Opacity };
    public override IEnumerable<DrawItem> AndInside() => Items.SelectMany(i => i.AndInside()).Prepend(this);
}
