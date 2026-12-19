using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tessera.EntityComponentSystem;
using Tessera.Editor.ProjectManager;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;
using AvColor = Avalonia.Media.Color;
using Color = Tessera.Core.Color;
using Point = Avalonia.Point;
using Vector = Avalonia.Vector;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// Editor view of 3D scenes. The scene is drawn by the engine's <see cref="SoftwareRenderer3D"/> through a free orbit camera,
/// with a ground grid, light/camera markers, selection bounds and a move gizmo on top.
/// <list type="bullet">
/// <item>Right drag (or Alt + left drag) orbits; middle drag (or Shift + right drag) pans; the wheel zooms; F frames the selection.</item>
/// <item>Click selects the object under the cursor. Drag a gizmo arrow to move along that axis (one undo step per drag).</item>
/// </list>
/// </summary>
public sealed class SceneViewport3D : Control
{
    private enum Drag { None, Orbit, Pan, Axis, Pending }

    private readonly SoftwareRenderer3D _renderer = new();
    private readonly RenderQueue3D _queue = new();
    private readonly RenderQueue2D _texts = new();
    private readonly GlyphPainter _glyphs = new();
    private readonly MeshLibrary _meshes = new();
    private MaterialLibrary _materials = new();
    private EditorSession? _session;
    private WriteableBitmap? _bitmap;
    private bool _dirty = true;

    private Vector3 _target = Vector3.Zero;
    private float _yaw = 35, _pitch = -25, _distance = 14;
    private Drag _drag;
    private Point _last, _press;
    private int _axis = -1, _hoverAxis = -1;
    private Vector3 _axisStartPos;
    private Point _axisStartMouse;

    private static readonly IPen SelectionPen = new Pen(Tokens.Warning, 1.5);
    private static readonly IBrush[] AxisBrushes = [Tokens.Error, Tokens.Success, Tokens.Blue];
    private static readonly IBrush HoverBrush = Tokens.Warning;

    public SceneViewport3D()
    {
        Focusable = true;
        ClipToBounds = true;
        _renderer.Highlight = d => _session?.Selected is { } sel && (d.Object == sel || IsDescendant(d.Object, sel))
            ? new Color(MathF.Min(1, d.Surface.BaseColor.R * 0.7f + 0.35f), MathF.Min(1, d.Surface.BaseColor.G * 0.7f + 0.3f), MathF.Min(1, d.Surface.BaseColor.B * 0.7f + 0.1f))
            : null;
    }

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.ObjectChanged -= OnChanged;
            _session.SelectionChanged -= OnSelection;
            _session.SceneStructureChanged -= Invalidate;
        }
        _session = session;
        ReloadAssets();
        if (session is not null)
        {
            session.ObjectChanged += OnChanged;
            session.SelectionChanged += OnSelection;
            session.SceneStructureChanged += Invalidate;
        }
        ResetView();
    }

    /// <summary>Re-reads materials and models (after files change on disk).</summary>
    public void ReloadAssets()
    {
        _materials = _session is null ? new MaterialLibrary() : MaterialLibrary.Load(_session.Project.RootPath, new IssueList());
        Invalidate();
    }

    private void OnChanged(GameObject? _, ChangeSource __) => Invalidate();
    private void OnSelection(GameObject? _) => Invalidate();

    public void Invalidate()
    {
        _dirty = true;
        InvalidateVisual();
    }

    public void ResetView()
    {
        _yaw = 35; _pitch = -25; _distance = 14; _target = Vector3.Zero;
        if (_session is not null)
        {
            _queue.Build(_session.Scene, _session.Project.Assets, _meshes, _materials);
            if (!_queue.Bounds.IsEmpty)
            {
                _target = _queue.Bounds.Center;
                _distance = Math.Clamp(_queue.Bounds.Size.Length() * 0.6f, 4, 400);
            }
        }
        Invalidate();
    }

    public void FrameSelection()
    {
        if (_session?.Selected is not { } sel) { ResetView(); return; }
        var b = BoundsOf(sel);
        _target = b.IsEmpty ? _session.Scene.GetWorldMatrix(sel).Translation : b.Center;
        _distance = Math.Clamp((b.IsEmpty ? 1 : b.Size.Length()) * 2.2f, 2, 400);
        Invalidate();
    }

    // ================================================================================================ camera

    private Vector3 Eye
    {
        get
        {
            float y = _yaw * MathF.PI / 180, p = _pitch * MathF.PI / 180;
            var dir = new Vector3(-MathF.Cos(p) * MathF.Sin(y), MathF.Sin(p), -MathF.Cos(p) * MathF.Cos(y)); // view direction
            return _target - dir * _distance;
        }
    }

    private Matrix4x4 View => Matrix4x4.CreateLookAt(Eye, _target, Vector3.UnitY);
    private Matrix4x4 Projection => Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, (float)Math.Max(1, Bounds.Width) / (float)Math.Max(1, Bounds.Height), 0.05f, 2000f);
    private Matrix4x4 ViewProj => View * Projection;

    private Point? ToScreen(Vector3 world) =>
        SoftwareRenderer3D.Project(world, ViewProj, (int)Bounds.Width, (int)Bounds.Height) is { } p ? new Point(p.X, p.Y) : null;

    private (Vector3 Origin, Vector3 Dir) Ray(Point screen)
    {
        Matrix4x4.Invert(ViewProj, out var inv);
        float nx = (float)(screen.X / Bounds.Width * 2 - 1), ny = (float)(1 - screen.Y / Bounds.Height * 2);
        var near = Vector4.Transform(new Vector4(nx, ny, 0, 1), inv);
        var far = Vector4.Transform(new Vector4(nx, ny, 1, 1), inv);
        var a = new Vector3(near.X, near.Y, near.Z) / near.W;
        var b = new Vector3(far.X, far.Y, far.Z) / far.W;
        return (a, Vector3.Normalize(b - a));
    }

    // ================================================================================================ rendering

    private string? _drawError;

    /// <summary>
    /// Draws the scene. An exception must not leave this method: Avalonia draws outside the editor's error handling, so it
    /// would close the editor. A problem is logged once and shown in the view instead.
    /// </summary>
    public override void Render(DrawingContext ctx)
    {
        try
        {
            RenderScene(ctx);
            _drawError = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_drawError != ex.Message) Debugging.Log.Error("viewport", $"The scene view could not be drawn completely: {ex.Message}");
            _drawError = ex.Message;
            ctx.DrawText(Text("Something in this scene could not be drawn. See the Console.", 12, Brushes.White), new Point(8, 28));
        }
    }

    private void RenderScene(DrawingContext ctx)
    {
        int w = Math.Max(1, (int)Bounds.Width), h = Math.Max(1, (int)Bounds.Height);
        if (_session is null)
        {
            ctx.FillRectangle(Tokens.Background, new Rect(Bounds.Size));
            return;
        }
        var scene = _session.Scene;
        if (_dirty || _bitmap is null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
        {
            _queue.Build(scene, _session.Project.Assets, _meshes, _materials);
            _renderer.Resize(w, h);
            var bg = CameraMath.FindMainCamera(scene)?.BackgroundColor ?? Color.FromBytes(0x1E, 0x24, 0x30);
            _renderer.Render(_queue, View, Projection, Eye, bg);
            DrawGrid();
            if (_bitmap is null || _bitmap.PixelSize.Width != w || _bitmap.PixelSize.Height != h)
            {
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (var fb = _bitmap.Lock())
            {
                // uint[] and int[] share a layout, so the CLR allows this cast; copy row by row in case rows are padded.
                var src = (int[])(object)_renderer.Pixels;
                for (int y = 0; y < h; y++)
                    System.Runtime.InteropServices.Marshal.Copy(src, y * w, fb.Address + y * fb.RowBytes, w);
            }
            _dirty = false;
        }
        ctx.DrawImage(_bitmap, new Rect(0, 0, w, h));

        DrawMarkers(ctx, scene);
        DrawTexts(ctx, scene);
        if (_session.Selected is { } sel)
        {
            DrawBounds(ctx, BoundsOf(sel));
            if (TextArea(sel) is { } area) ctx.DrawRectangle(null, SelectionPen, area);
            DrawGizmo(ctx, scene.GetWorldMatrix(sel).Translation);
        }
        var info = $"3D view  ·  {_renderer.TrianglesDrawn} triangles  ·  right drag: orbit  ·  middle drag: pan  ·  wheel: zoom  ·  F: frame selection";
        if (_queue.UsedDefaultLights) info += "  ·  no lights in the scene: showing a default sun";
        ctx.DrawText(Text(info, 11, Brushes.White), new Point(8, h - 20));
    }

    /// <summary>Texts as the game draws them over a 3D scene: labels that face the viewer. Screen texts use this view as the screen.</summary>
    private void DrawTexts(DrawingContext ctx, Scene scene)
    {
        _texts.Aspect = (float)(Math.Max(1, Bounds.Width) / Math.Max(1, Bounds.Height));
        _texts.Projection3D = ViewProj;
        _texts.Build(scene);
        foreach (var d in _texts.Sprites)
            if (d.Screen && d.TextureId == BuiltInFont.TextureId) _glyphs.Draw(ctx, d, TextPoint(d.C0), TextPoint(d.C2), TextPoint(d.C3));
    }

    private Point TextPoint(Vector2 p)
    {
        double unit = Bounds.Height / RenderQueue2D.ScreenHeight;
        return new Point(Bounds.Width / 2 + p.X * unit, Bounds.Height / 2 - p.Y * unit);
    }

    private Rect? TextArea(GameObject o) =>
        GlyphPainter.BoundsOf(_texts, o) is { } b ? new Rect(TextPoint(new Vector2(b.Min.X, b.Max.Y)), TextPoint(new Vector2(b.Max.X, b.Min.Y))) : null;

    /// <summary>Ground grid on y = 0, drawn into the frame with depth testing so meshes hide it.</summary>
    private void DrawGrid()
    {
        float step = _distance > 60 ? 10 : _distance > 20 ? 5 : 1;
        int lines = 20;
        float extent = step * lines;
        var vp = ViewProj;
        var c = new Vector3(MathF.Round(_target.X / step) * step, 0, MathF.Round(_target.Z / step) * step);
        var grid = new Color(1, 1, 1, 0.22f);
        var xAxis = new Color(0.95f, 0.35f, 0.35f, 0.8f);
        var zAxis = new Color(0.35f, 0.55f, 1f, 0.8f);
        for (int i = -lines; i <= lines; i++)
        {
            float o = i * step;
            _renderer.Line(new Vector3(c.X - extent, 0, c.Z + o), new Vector3(c.X + extent, 0, c.Z + o), vp, MathF.Abs(c.Z + o) < 1e-4f ? xAxis : grid);
            _renderer.Line(new Vector3(c.X + o, 0, c.Z - extent), new Vector3(c.X + o, 0, c.Z + extent), vp, MathF.Abs(c.X + o) < 1e-4f ? zAxis : grid);
        }
    }

    /// <summary>Draws a world-space line, clipped against the camera's near plane.</summary>
    private void Line3(DrawingContext ctx, IPen pen, Vector3 a, Vector3 b)
    {
        var vp = ViewProj;
        var ca = Vector4.Transform(new Vector4(a, 1), vp);
        var cb = Vector4.Transform(new Vector4(b, 1), vp);
        const float near = 0.05f;
        if (ca.W < near && cb.W < near) return;
        if (ca.W < near) ca = Vector4.Lerp(ca, cb, (near - ca.W) / (cb.W - ca.W));
        else if (cb.W < near) cb = Vector4.Lerp(cb, ca, (near - cb.W) / (ca.W - cb.W));
        Point S(Vector4 c) => new((c.X / c.W * 0.5 + 0.5) * Bounds.Width, (1 - (c.Y / c.W * 0.5 + 0.5)) * Bounds.Height);
        ctx.DrawLine(pen, S(ca), S(cb));
    }

    private void DrawMarkers(DrawingContext ctx, Scene scene)
    {
        foreach (var o in scene.Objects)
        {
            if (!scene.IsActiveInHierarchy(o)) continue;
            var light = o.GetComponent<Light>();
            var cam = o.GetComponent<Camera>();
            if (light is null && cam is null) continue;
            var world = scene.GetWorldMatrix(o);
            if (ToScreen(world.Translation) is not { } p) continue;
            bool selected = _session?.Selected == o;
            if (light is not null)
            {
                var brush = new SolidColorBrush(AvColor.FromRgb(light.Color.R8, light.Color.G8, light.Color.B8));
                ctx.DrawEllipse(brush, new Pen(selected ? Brushes.Orange : Brushes.Black, selected ? 2 : 1), p, 7, 7);
                if (light.LightType is LightType.Directional or LightType.Spot)
                {
                    var dir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
                    Line3(ctx, new Pen(brush, 2), world.Translation, world.Translation + dir * MathF.Max(1, _distance * 0.08f));
                }
                ctx.DrawText(Text(light.LightType.ToString(), 10, Brushes.White), p + new Point(9, -6));
            }
            if (cam is not null)
            {
                ctx.DrawRectangle(Brushes.White, new Pen(selected ? Brushes.Orange : Brushes.Black, selected ? 2 : 1), new Rect(p.X - 7, p.Y - 5, 14, 10), 2, 2);
                var fwd = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
                Line3(ctx, new Pen(Brushes.White, 1.5), world.Translation, world.Translation + fwd * MathF.Max(1, _distance * 0.1f));
                ctx.DrawText(Text("Camera", 10, Brushes.White), p + new Point(9, -6));
            }
        }
    }

    private void DrawBounds(DrawingContext ctx, BoundingBox b)
    {
        if (b.IsEmpty) return;
        Vector3 C(int i) => new((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
        int[][] edges = [[0, 1], [2, 3], [4, 5], [6, 7], [0, 2], [1, 3], [4, 6], [5, 7], [0, 4], [1, 5], [2, 6], [3, 7]];
        foreach (var e in edges) Line3(ctx, SelectionPen, C(e[0]), C(e[1]));
    }

    private float GizmoLength => MathF.Max(0.5f, _distance * 0.15f);

    private void DrawGizmo(DrawingContext ctx, Vector3 origin)
    {
        if (ToScreen(origin) is not { } o) return;
        for (int a = 0; a < 3; a++)
        {
            var axis = a == 0 ? Vector3.UnitX : a == 1 ? Vector3.UnitY : Vector3.UnitZ;
            if (ToScreen(origin + axis * GizmoLength) is not { } tip) continue;
            var brush = a == _hoverAxis || a == _axis ? HoverBrush : AxisBrushes[a];
            ctx.DrawLine(new Pen(brush, 3), o, tip);
            ctx.DrawEllipse(brush, null, tip, 6, 6);
            ctx.DrawText(Text(a == 0 ? "X" : a == 1 ? "Y" : "Z", 10, Brushes.White), tip + new Point(7, -7));
        }
        ctx.DrawEllipse(Brushes.White, null, o, 3, 3);
    }

    private static FormattedText Text(string s, double size, IBrush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter, Segoe UI, sans-serif"), size, brush);

    // ================================================================================================ picking

    private BoundingBox BoundsOf(GameObject o)
    {
        var b = BoundingBox.Empty;
        foreach (var d in _queue.Draws)
            if (d.Object == o || IsDescendant(d.Object, o)) b = b.Include(d.Mesh.Bounds.Transform(d.World));
        return b;
    }

    private bool IsDescendant(GameObject o, GameObject ancestor) =>
        _session is { } s && o.ParentId is not null && s.Scene.IsSelfOrAncestor(ancestor.Id, o.ParentId);

    private GameObject? Pick(Point screen)
    {
        if (_session is null) return null;
        for (int i = _texts.Sprites.Count - 1; i >= 0; i--) // texts are drawn over everything else
            if (_texts.Sprites[i] is { Screen: true, Owner: { } label } && TextArea(label) is { } area && area.Contains(screen)) return label;
        var (origin, dir) = Ray(screen);
        GameObject? best = null;
        float bestT = float.MaxValue;
        // Exact triangle test against meshes.
        foreach (var d in _queue.Draws)
        {
            var wb = d.Mesh.Bounds.Transform(d.World);
            if (!RayBox(origin, dir, wb, out _)) continue;
            if (!Matrix4x4.Invert(d.World, out var inv)) continue;
            var lo = Vector3.Transform(origin, inv);
            var ld = Vector3.TransformNormal(dir, inv);
            var m = d.Mesh;
            for (int i = d.Part.Start; i + 2 < d.Part.Start + d.Part.Count; i += 3)
            {
                if (!RayTriangle(lo, ld, m.Positions[m.Indices[i]], m.Positions[m.Indices[i + 1]], m.Positions[m.Indices[i + 2]], out var t)) continue;
                var hit = Vector3.Transform(lo + ld * t, d.World);
                var dist = Vector3.Distance(origin, hit);
                if (dist < bestT) { bestT = dist; best = d.Object; }
            }
        }
        // Lights and cameras by their screen markers.
        foreach (var o in _session.Scene.Objects)
        {
            if (o.GetComponent<Light>() is null && o.GetComponent<Camera>() is null) continue;
            var pos = _session.Scene.GetWorldMatrix(o).Translation;
            if (ToScreen(pos) is { } p && Point.Distance(p, screen) < 10)
            {
                var dist = Vector3.Distance(origin, pos);
                if (dist < bestT) { bestT = dist; best = o; }
            }
        }
        return best;
    }

    private static bool RayBox(Vector3 o, Vector3 d, BoundingBox b, out float t)
    {
        float tmin = 0, tmax = float.MaxValue;
        t = 0;
        for (int i = 0; i < 3; i++)
        {
            float oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z, di = i == 0 ? d.X : i == 1 ? d.Y : d.Z;
            float mn = i == 0 ? b.Min.X : i == 1 ? b.Min.Y : b.Min.Z, mx = i == 0 ? b.Max.X : i == 1 ? b.Max.Y : b.Max.Z;
            if (MathF.Abs(di) < 1e-9f) { if (oi < mn || oi > mx) return false; continue; }
            float t1 = (mn - oi) / di, t2 = (mx - oi) / di;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tmin = MathF.Max(tmin, t1); tmax = MathF.Min(tmax, t2);
            if (tmin > tmax) return false;
        }
        t = tmin;
        return true;
    }

    private static bool RayTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var e1 = b - a; var e2 = c - a;
        var p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f) return false;
        float inv = 1 / det;
        var s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 1e-5f;
    }

    private int GizmoAxisAt(Point screen)
    {
        if (_session?.Selected is not { } sel) return -1;
        var origin = _session.Scene.GetWorldMatrix(sel).Translation;
        if (ToScreen(origin) is not { } o) return -1;
        int best = -1;
        double bestD = 9;
        for (int a = 0; a < 3; a++)
        {
            var axis = a == 0 ? Vector3.UnitX : a == 1 ? Vector3.UnitY : Vector3.UnitZ;
            if (ToScreen(origin + axis * GizmoLength) is not { } tip) continue;
            var d = DistanceToSegment(screen, o, tip);
            if (d < bestD) { bestD = d; best = a; }
        }
        return best;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a; var ap = p - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = len2 < 1e-9 ? 0 : Math.Clamp((ap.X * ab.X + ap.Y * ab.Y) / len2, 0, 1);
        var c = a + ab * t;
        return Point.Distance(p, c);
    }

    // ================================================================================================ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        _press = _last = pt.Position;
        var props = pt.Properties;
        if (props.IsRightButtonPressed) _drag = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? Drag.Pan : Drag.Orbit;
        else if (props.IsMiddleButtonPressed) _drag = Drag.Pan;
        else if (props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) _drag = Drag.Orbit;
        else if (props.IsLeftButtonPressed && GizmoAxisAt(pt.Position) is var axis and >= 0 && _session?.Selected is { Transform: { } t })
        {
            _drag = Drag.Axis;
            _axis = axis;
            _axisStartPos = t.Position;
            _axisStartMouse = pt.Position;
            _session.BeginBatch($"Move {_session.Selected.Name}", ChangeSource.Viewport);
        }
        else if (props.IsLeftButtonPressed) _drag = Drag.Pending;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        var delta = pos - _last;
        _last = pos;
        switch (_drag)
        {
            case Drag.Orbit:
                _yaw -= (float)delta.X * 0.4f;
                _pitch = Math.Clamp(_pitch - (float)delta.Y * 0.4f, -89, 89);
                Invalidate();
                break;
            case Drag.Pan:
            {
                Matrix4x4.Invert(View, out var camWorld);
                var right = Vector3.TransformNormal(Vector3.UnitX, camWorld);
                var up = Vector3.TransformNormal(Vector3.UnitY, camWorld);
                float scale = _distance * 0.0016f;
                _target += (-right * (float)delta.X + up * (float)delta.Y) * scale;
                Invalidate();
                break;
            }
            case Drag.Axis when _session?.Selected is { Transform: { } t } sel:
            {
                var axis = _axis == 0 ? Vector3.UnitX : _axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
                var world = _session.Scene.GetWorldMatrix(sel).Translation;
                if (ToScreen(world) is not { } o || ToScreen(world + axis) is not { } tip) break;
                var screenAxis = tip - o;
                double len2 = screenAxis.X * screenAxis.X + screenAxis.Y * screenAxis.Y;
                if (len2 < 1) break;
                var mouse = pos - _axisStartMouse;
                float units = (float)((mouse.X * screenAxis.X + mouse.Y * screenAxis.Y) / len2);
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) units = MathF.Round(units * 4) / 4; // snap to 0.25
                var worldDelta = axis * units;
                var local = worldDelta;
                if (_session.Scene.Find(sel.ParentId) is { } parent && Matrix4x4.Invert(_session.Scene.GetWorldMatrix(parent), out var inv))
                    local = Vector3.TransformNormal(worldDelta, inv);
                var target = _axisStartPos + local;
                _session.ApplyInBatch(() => t.Position = target);
                Invalidate();
                break;
            }
            case Drag.None:
                var hover = GizmoAxisAt(pos);
                if (hover != _hoverAxis) { _hoverAxis = hover; InvalidateVisual(); }
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pos = e.GetPosition(this);
        if (_drag == Drag.Pending && Point.Distance(pos, _press) < 4 && _session is not null)
            _session.Select(Pick(pos));
        if (_drag == Drag.Axis) _session?.EndBatch();
        _drag = Drag.None;
        _axis = -1;
        e.Pointer.Capture(null);
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_drag == Drag.Axis) _session?.EndBatch();
        _drag = Drag.None;
        _axis = -1;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _distance = Math.Clamp(_distance * MathF.Pow(0.88f, (float)e.Delta.Y), 0.5f, 2000);
        Invalidate();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.F) { FrameSelection(); e.Handled = true; }
    }

    /// <summary>Orbits the view (for snapshots and tests).</summary>
    public void SetView(Vector3 target, float yaw, float pitch, float distance)
    {
        _target = target; _yaw = yaw; _pitch = pitch; _distance = distance;
        Invalidate();
    }
}
