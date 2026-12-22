using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.Drawings;

namespace Tessera.Editor.Drawings.Tools;

/// <summary>Where the pointer is.</summary>
/// <param name="At">Position in the drawing, in its pixels.</param>
/// <param name="Screen">Position on the canvas control.</param>
/// <param name="Pixel">Size of one screen pixel in the drawing.</param>
/// <param name="Keys">Keys that are held.</param>
/// <param name="Clicks">2 for the second press of a double click.</param>
/// <param name="View">The view, for tools that move it.</param>
public readonly record struct DrawPointer(Vector2 At, Point Screen, float Pixel, KeyModifiers Keys, int Clicks, ICanvasView View)
{
    public bool Shift => Keys.HasFlag(KeyModifiers.Shift);
    public bool Ctrl => Keys.HasFlag(KeyModifiers.Control);
    public bool Alt => Keys.HasFlag(KeyModifiers.Alt);
}

/// <summary>What tools may do with the view.</summary>
public interface ICanvasView
{
    double Zoom { get; }
    Point ToScreen(Vector2 p);
    void Pan(Avalonia.Vector by);
    void ZoomAt(Point screen, double factor);
}

/// <summary>One tool. Each one is a class of its own that changes the drawing through <see cref="DrawingEditor"/>.</summary>
public abstract class DrawTool(DrawingEditor editor)
{
    protected DrawingEditor Editor => editor;
    protected DrawOptions Options => editor.Options;

    public abstract string Name { get; }
    public abstract string Icon { get; }
    /// <summary>One or two short sentences for the tooltip.</summary>
    public abstract string Tip { get; }
    public abstract Key Key { get; }
    public virtual bool Vector => true;
    public virtual bool Bitmap => true;
    /// <summary>Chosen when a costume of this kind is opened for the first time.</summary>
    public virtual bool IsFirst => false;
    public virtual StandardCursorType Cursor => StandardCursorType.Cross;

    public bool Fits(CostumeKind kind) => kind == CostumeKind.Vector ? Vector : Bitmap;

    public virtual void Down(DrawPointer p) { }
    /// <summary>The pointer moved with the button held.</summary>
    public virtual void Move(DrawPointer p) { }
    public virtual void Up(DrawPointer p) { }
    /// <summary>The pointer moved without a button.</summary>
    public virtual void Hover(DrawPointer p) { }
    /// <summary>Another tool, costume or layer was chosen.</summary>
    public virtual void Leave() { }
    /// <summary>Returns true when the tool used the key.</summary>
    public virtual bool KeyDown(Key key, KeyModifiers keys) => false;
    /// <summary>Draws handles and guides over the canvas.</summary>
    public virtual void Draw(DrawingContext ctx, ICanvasView view) { }

    private static long _gestures;
    /// <summary>A key for <see cref="DrawingEditor.Edit"/> that makes everything up to the next press one undo step.</summary>
    protected static string NewGesture() => $"gesture{++_gestures}";

    public static IReadOnlyList<DrawTool> All(DrawingEditor e) =>
    [
        new SelectTool(e), new PointsTool(e), new AreaTool(e), new WandTool(e),
        new BrushTool(e), new PixelPencilTool(e), new FreehandTool(e), new PenTool(e), new PixelEraserTool(e), new ShapeEraserTool(e),
        new LineTool(e), new RectangleTool(e), new EllipseTool(e), new PolygonTool(e), new StarTool(e),
        new FillTool(e), new EyedropperTool(e), new TextTool(e), new HandTool(e), new ZoomTool(e),
    ];

    // ---- drawing helpers. Lines are black and white together, so they can be seen on every color.

    private static readonly IPen Dark = new Pen(Tokens.Background, 3), Light = new Pen(Tokens.Accent, 1), Thin = new Pen(Tokens.Background, 1);

    protected static void Line(DrawingContext ctx, Point a, Point b) { ctx.DrawLine(Dark, a, b); ctx.DrawLine(Light, a, b); }
    protected static void Handle(DrawingContext ctx, Point p, bool on = false, bool round = false)
    {
        var r = new Rect(p.X - 4, p.Y - 4, 8, 8);
        ctx.DrawRectangle(on ? Tokens.Background : Tokens.Accent, on ? new Pen(Tokens.Accent, 2) : Thin, r, round ? 4 : 0, round ? 4 : 0);
    }
    protected static void Outline(DrawingContext ctx, ICanvasView view, IEnumerable<DrawContour> contours)
    {
        foreach (var c in contours)
        {
            var points = c.Flatten().Select(view.ToScreen).ToList();
            if (points.Count < 2) continue;
            var g = new PolylineGeometry(points, false);
            ctx.DrawGeometry(null, Dark, g);
            ctx.DrawGeometry(null, Light, g);
        }
    }
    protected static void Box(DrawingContext ctx, ICanvasView view, DrawBox b)
    {
        var r = new Rect(view.ToScreen(b.Min), view.ToScreen(b.Max));
        ctx.DrawRectangle(null, Dark, r);
        ctx.DrawRectangle(null, Light, r);
    }
    /// <summary>A circle as wide as the brush, at the pointer.</summary>
    protected static void Circle(DrawingContext ctx, ICanvasView view, Vector2 at, float size)
    {
        double r = Math.Max(1.5, size / 2 * view.Zoom);
        var p = view.ToScreen(at);
        ctx.DrawEllipse(null, Dark, p, r, r);
        ctx.DrawEllipse(null, Light, p, r, r);
    }
}
