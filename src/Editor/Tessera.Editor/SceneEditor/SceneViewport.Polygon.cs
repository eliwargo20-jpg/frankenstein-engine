using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Tessera.EntityComponentSystem;
using Tessera.Editor.ProjectManager;
using Tessera.Physics2D;
using AvPoint = Avalonia.Point;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// Shaping a <see cref="PolygonCollider2D"/> in the Scene view: with one object selected that has one, its corners get
/// handles. Drag a corner to move it, drag the small dot in the middle of an edge to add a corner there, Alt+click a
/// corner to remove it (at least 3 stay). Ctrl snaps to tenths of a unit. Each drag or removal is one undo step.
/// </summary>
public sealed partial class SceneViewport
{
    /// <summary>Corner being dragged (index into the points), or -1.</summary>
    private int _corner = -1;
    private PolygonCollider2D? _cornerPolygon;
    /// <summary>The corner (or edge middle, when <c>Insert</c>) under the mouse.</summary>
    private (int Index, bool Insert)? _cornerHover;

    private static readonly IBrush CornerBrush = Tokens.Accent;
    private static readonly IBrush InsertBrush = Tokens.Tint(Tokens.AccentHex, 0.45);
    private static readonly IPen OutlinePen = new Pen(Tokens.Tint(Tokens.AccentHex, 0.6), 1);
    private static readonly IPen BadOutlinePen = new Pen(Tokens.Error, 1.5, new DashStyle([4, 3], 0));

    /// <summary>The selected object's polygon, when exactly one object is selected and it has one.</summary>
    private (GameObject Object, PolygonCollider2D Polygon)? EditedPolygon()
    {
        if (_session is null || CanPaint || _session.Selection.Count != 1) return null;
        var o = _session.Selection[0];
        if (o.Scene != _session.Scene || o.Transform is null) return null;
        return o.GetComponent<PolygonCollider2D>() is { } p ? (o, p) : null;
    }

    private AvPoint CornerOnScreen(in Matrix4x4 m, PolygonCollider2D p, Vector2 local) => ToScreen(Vector2.Transform(p.Offset + local, m));

    /// <summary>The corner or edge middle under <paramref name="screen"/>.</summary>
    private (int Index, bool Insert)? CornerAt(AvPoint screen)
    {
        if (EditedPolygon() is not { } edit) return null;
        var m = ShownMatrix(_session!.Scene, edit.Object);
        var pts = edit.Polygon.Points;
        for (int i = 0; i < pts.Length; i++)
            if (Distance(screen, CornerOnScreen(m, edit.Polygon, pts[i])) <= 7) return (i, false);
        if (pts.Length >= PolygonPieces2D.MaxPoints) return null;
        for (int i = 0; i < pts.Length; i++)
            if (Distance(screen, CornerOnScreen(m, edit.Polygon, (pts[i] + pts[(i + 1) % pts.Length]) * 0.5f)) <= 6) return (i, true);
        return null;
    }

    private void DrawPolygonCorners(DrawingContext ctx)
    {
        if (EditedPolygon() is not { } edit) return;
        var m = ShownMatrix(_session!.Scene, edit.Object);
        var pts = edit.Polygon.Points;
        if (pts.Length == 0) return;
        bool usable = PolygonDecomposition2D.TryDecompose(pts, out _, out _, out var problem);
        var screen = new AvPoint[pts.Length];
        for (int i = 0; i < pts.Length; i++) screen[i] = CornerOnScreen(m, edit.Polygon, pts[i]);
        if (screen.Any(p => !IsFinite(p))) return;
        for (int i = 0; i < pts.Length; i++) ctx.DrawLine(usable ? OutlinePen : BadOutlinePen, screen[i], screen[(i + 1) % pts.Length]);
        if (pts.Length < PolygonPieces2D.MaxPoints)
            for (int i = 0; i < pts.Length; i++)
            {
                var mid = new AvPoint((screen[i].X + screen[(i + 1) % pts.Length].X) / 2, (screen[i].Y + screen[(i + 1) % pts.Length].Y) / 2);
                bool hot = _cornerHover == (i, true);
                ctx.DrawEllipse(hot ? HoverHandleBrush : InsertBrush, HandleEdge, mid, hot ? 5 : 3.5, hot ? 5 : 3.5);
            }
        for (int i = 0; i < pts.Length; i++)
        {
            bool hot = _corner == i || (_corner < 0 && _cornerHover == (i, false));
            double r = hot ? 6 : 4.5;
            ctx.DrawRectangle(hot ? HoverHandleBrush : CornerBrush, HandleEdge, new Rect(screen[i].X - r, screen[i].Y - r, r * 2, r * 2));
        }
        if (_corner >= 0 && _corner < screen.Length && _readout is not null)
            ctx.DrawText(Text(_readout, 13, Tokens.Text), new AvPoint(screen[_corner].X + 10, screen[_corner].Y + 10));
        var hint = usable
            ? "Shape: drag a corner to move it · drag an edge dot to add a corner · Alt+click a corner to remove it · Ctrl snaps"
            : $"This outline can't be used: {problem}";
        ctx.DrawText(Text(hint, 11, usable ? LabelBrush : HintBrush), new AvPoint(8, Bounds.Height - 38));
    }

    /// <summary>Starts dragging (or removes) a corner. False when the press is not on a corner handle.</summary>
    private bool PressCorner(AvPoint screen, KeyModifiers modifiers, IPointer pointer)
    {
        if (CornerAt(screen) is not { } at || EditedPolygon() is not { } edit) return false;
        var poly = edit.Polygon;
        if (modifiers.HasFlag(KeyModifiers.Alt))
        {
            if (at.Insert) return true;
            if (poly.Points.Length <= 3) return true; // a polygon needs 3 corners
            _session!.BeginBatch("Remove polygon corner", ChangeSource.Viewport);
            _session.ApplyInBatch(() => poly.Points = poly.Points.Where((_, i) => i != at.Index).ToArray());
            _session.EndBatch();
            _cornerHover = null;
            InvalidateVisual();
            return true;
        }
        _session!.BeginBatch(at.Insert ? "Add polygon corner" : "Move polygon corner", ChangeSource.Viewport);
        if (at.Insert)
        {
            var pts = poly.Points.ToList();
            pts.Insert(at.Index + 1, (pts[at.Index] + pts[(at.Index + 1) % pts.Count]) * 0.5f);
            _session.ApplyInBatch(() => poly.Points = pts.ToArray());
            _corner = at.Index + 1;
        }
        else _corner = at.Index;
        _cornerPolygon = poly;
        _drag = DragMode.Corner;
        _moved = false;
        pointer.Capture(this);
        InvalidateVisual();
        return true;
    }

    private void DragCorner(AvPoint screen, bool snap)
    {
        if (_session is null || EditedPolygon() is not { } edit || !ReferenceEquals(edit.Polygon, _cornerPolygon)
            || !_session.InBatch || _corner < 0 || _corner >= edit.Polygon.Points.Length)
        {
            EndDrag();
            return;
        }
        if (!Matrix4x4.Invert(ShownMatrix(_session.Scene, edit.Object), out var inverse)) return; // a zero scale: nowhere to put it
        _moved = true;
        var local = Vector2.Transform(ToWorld(screen), inverse) - edit.Polygon.Offset;
        if (snap) local = new Vector2(MathF.Round(local.X * 10) / 10, MathF.Round(local.Y * 10) / 10);
        if (!float.IsFinite(local.X) || !float.IsFinite(local.Y)) return;
        int index = _corner;
        var poly = edit.Polygon;
        _session.ApplyInBatch(() =>
        {
            var pts = (Vector2[])poly.Points.Clone();
            pts[index] = local;
            poly.Points = pts;
        });
        _readout = string.Create(CultureInfo.InvariantCulture, $"{local.X:0.##}, {local.Y:0.##}");
        InvalidateVisual();
    }

    /// <summary>Updates which corner the mouse is over. True when that changed.</summary>
    private bool HoverCorner(AvPoint screen)
    {
        var hover = CornerAt(screen);
        if (hover == _cornerHover) return false;
        _cornerHover = hover;
        return true;
    }
}
