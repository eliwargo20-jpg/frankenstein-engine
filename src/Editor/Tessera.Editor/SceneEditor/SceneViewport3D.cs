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
/// with a ground grid, light/camera markers, selection bounds and the handles of the current <see cref="Tool"/> on top.
/// <list type="bullet">
/// <item>Right drag (or Alt + left drag) orbits; middle drag (or Shift + right drag) pans; the wheel zooms; F frames the selection.</item>
/// <item>Click selects the object under the cursor, Ctrl or Shift + click adds or removes, dragging a box selects what it touches.</item>
/// <item>Dragging a handle moves, turns or resizes the selection (one undo step per drag). Ctrl snaps, Escape takes it back.</item>
/// </list>
/// </summary>
public sealed class SceneViewport3D : Control
{
    private enum Drag { None, Orbit, Pan, Axis, Pending, Box }

    private readonly SoftwareRenderer3D _renderer = new();
    private readonly RenderQueue3D _queue = new();
    private readonly RenderQueue2D _texts = new();
    private readonly SpritePainter _painter = new();
    private MeshLibrary _meshes = new();
    private readonly Materials.SurfacePictures _pictures = new();
    private MaterialLibrary _materials = new();
    private EditorSession? _session;
    private WriteableBitmap? _bitmap;
    private bool _dirty = true;

    private Vector3 _target = Vector3.Zero;
    private float _yaw = 35, _pitch = -25, _distance = 14;
    private Drag _drag;
    private Point _last, _press;
    /// <summary>Handle in use and under the mouse: 0 to 2 for X, Y and Z, 3 for the middle (resize everything), -1 for none.</summary>
    private int _axis = -1, _hoverAxis = -1;
    private const int Middle = 3;
    private TransformDrag? _transform;
    /// <summary>The handles as they were when the drag started: directions, and screen places of the middle and the tips.</summary>
    private Vector3[] _axes = [];
    private Point _dragCenter;
    private Avalonia.Vector _dragDirection;
    private double _turned;
    private IReadOnlyList<GameObject> _boxBase = [];
    private SceneTool _tool;

    /// <summary>Where the selected character can walk.</summary>
    public WalkableGround Ground { get; } = new();
    /// <summary>Plays animations of models in this view.</summary>
    public AnimationPreview Preview { get; } = new();
    /// <summary>The place in the middle of the view.</summary>
    public Vector3 ViewCenter => _target;

    private static readonly IPen SelectionPen = new Pen(Tokens.Accent, 1.5);
    private static readonly IBrush[] AxisBrushes = [Tokens.AxisX, Tokens.AxisY, Tokens.AxisZ];
    private static readonly IBrush HoverBrush = Tokens.Accent;
    private static readonly IBrush BoxBrush = Tokens.Tint(Tokens.AccentHex, 0.12);
    private static readonly IPen EdgePen = new Pen(Tokens.Background, 1.5); // so white handles show on white objects
    private static readonly IPen BoxPen = new Pen(Tokens.Accent, 1);

    public SceneViewport3D()
    {
        Focusable = true;
        ClipToBounds = true;
        _renderer.Highlight = d => IsInSelection(d.Object)
            ? new Color(d.Surface.BaseColor.R * 0.75f + 0.25f, d.Surface.BaseColor.G * 0.75f + 0.25f, d.Surface.BaseColor.B * 0.75f + 0.25f)
            : null;
        _renderer.Pictures = id => _session is null ? null : _pictures.Get(_session.Project.Assets, id);
        _renderer.ModelPictures = _pictures.Get;
        Preview.Shown = a => IsEffectivelyVisible && a.GameObject is { } o && _session is { } s && s.IsSelected(o) && ReferenceEquals(s.Scene.Find(o.Id), o) && o.Components.Contains(a);
        Preview.Moved += Invalidate;
    }

    public void Attach(EditorSession? session)
    {
        Preview.Stop();
        if (_session is not null)
        {
            _session.ObjectChanged -= OnChanged;
            _session.SelectionChanged -= OnSelection;
            _session.SceneStructureChanged -= Invalidate;
        }
        _session = session;
        _meshes = session is null ? new MeshLibrary() : MeshLibrary.Shared(session.Project.Assets);
        ReloadAssets();
        if (session is not null)
        {
            session.ObjectChanged += OnChanged;
            session.SelectionChanged += OnSelection;
            session.SceneStructureChanged += Invalidate;
        }
        ResetView();
    }

    /// <summary>Re-reads materials, their pictures and models (after files change on disk).</summary>
    public void ReloadAssets()
    {
        _materials = _session is null ? new MaterialLibrary() : MaterialLibrary.Load(_session.Project.RootPath, new IssueList());
        _painter.Clear();
        Invalidate();
    }

    /// <summary>Which handles the selection shows.</summary>
    public SceneTool Tool
    {
        get => _tool;
        set { if (_tool == value) return; EndDrag(); _tool = value; _hoverAxis = -1; InvalidateVisual(); }
    }

    private bool IsInSelection(GameObject o)
    {
        if (_session is not { Selection.Count: > 0 } s) return false;
        int guard = s.Scene.Objects.Count;
        for (GameObject? p = o; p is not null && guard-- >= 0; p = s.Scene.Find(p.ParentId))
            if (s.IsSelected(p)) return true;
        return false;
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
        if (_session is not { Selection.Count: > 0 }) { ResetView(); return; }
        var b = BoundingBox.Empty;
        foreach (var o in _session.Selection)
        {
            var own = BoundsOf(o);
            b = own.IsEmpty ? b.Include(_session.Scene.GetWorldMatrix(o).Translation) : b.Include(own);
        }
        _target = b.Center;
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
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            _queue.Build(scene, _session.Project.Assets, _meshes, _materials);
            _renderer.Resize(w, h);
            var bg = CameraMath.FindMainCamera(scene)?.BackgroundColor ?? Color.FromBytes(0x0A, 0x0A, 0x0A);
            _renderer.Render(_queue, View, Projection, Eye, bg);
            DrawGrid();
            DrawGround();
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
            Preview.Drawn(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds);
        }
        ctx.DrawImage(_bitmap, new Rect(0, 0, w, h));

        DrawMarkers(ctx, scene);
        DrawTexts(ctx, scene);
        foreach (var sel in _session.Selection)
        {
            DrawBounds(ctx, BoundsOf(sel));
            if (TextArea(sel) is { } area) ctx.DrawRectangle(null, SelectionPen, area);
        }
        DrawHandles(ctx);
        if (_drag == Drag.Box) ctx.DrawRectangle(BoxBrush, BoxPen, new Rect(_press, _last).Normalize());
        if (Ground.Hint is { } hint) ctx.DrawText(Text(hint, 11, Tokens.Text), new Point(8, h - 38));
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
        _painter.Draw(ctx, _texts.Sprites.Where(d => d.Screen).ToList(), TextPoint, Bounds.Height / RenderQueue2D.ScreenHeight, Bounds.Size, _session!.Project);
    }

    private Point TextPoint(Vector2 p)
    {
        double unit = Bounds.Height / RenderQueue2D.ScreenHeight;
        return new Point(Bounds.Width / 2 + p.X * unit, Bounds.Height / 2 - p.Y * unit);
    }

    private Rect? TextArea(GameObject o) =>
        _texts.Ui(_session!.Scene).Find(o) is { } e ? new Rect(TextPoint(e.Rect.At(new Vector2(0, 1))), TextPoint(e.Rect.At(new Vector2(1, 0))))
        : GlyphPainter.BoundsOf(_texts, o) is { } b ? new Rect(TextPoint(new Vector2(b.Min.X, b.Max.Y)), TextPoint(new Vector2(b.Max.X, b.Min.Y))) : null;

    /// <summary>Ground grid on y = 0, drawn into the frame with depth testing so meshes hide it.</summary>
    private void DrawGrid()
    {
        float step = _distance > 60 ? 10 : _distance > 20 ? 5 : 1;
        int lines = 20;
        float extent = step * lines;
        var vp = ViewProj;
        var c = new Vector3(MathF.Round(_target.X / step) * step, 0, MathF.Round(_target.Z / step) * step);
        var grid = new Color(1, 1, 1, 0.22f);
        var xAxis = new Color(1, 1, 1, 0.8f);
        var zAxis = new Color(1, 1, 1, 0.8f);
        for (int i = -lines; i <= lines; i++)
        {
            float o = i * step;
            _renderer.Line(new Vector3(c.X - extent, 0, c.Z + o), new Vector3(c.X + extent, 0, c.Z + o), vp, MathF.Abs(c.Z + o) < 1e-4f ? xAxis : grid);
            _renderer.Line(new Vector3(c.X + o, 0, c.Z - extent), new Vector3(c.X + o, 0, c.Z + extent), vp, MathF.Abs(c.X + o) < 1e-4f ? zAxis : grid);
        }
    }

    /// <summary>A net over the ground where the selected character can walk, a little above it so that it shows.</summary>
    private void DrawGround()
    {
        Ground.Update(_session!);
        var vp = ViewProj;
        var up = new Vector3(0, 0.02f + _distance * 0.001f, 0);
        var color = Color.Parse(VisualScripting.BlockCategories.ColorOf(VisualScripting.BlockCategories.Movement)) with { A = 0.7f };
        foreach (var (a, b) in Ground.Lines) _renderer.Line(a + up, b + up, vp, color);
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
            bool selected = _session?.IsSelected(o) == true;
            if (light is not null)
            {
                var brush = new SolidColorBrush(AvColor.FromRgb(light.Color.R8, light.Color.G8, light.Color.B8));
                ctx.DrawEllipse(brush, new Pen(selected ? Tokens.Accent : Tokens.Background, selected ? 3 : 1), p, 7, 7);
                if (light.LightType is LightType.Directional or LightType.Spot)
                {
                    var dir = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, world));
                    Line3(ctx, new Pen(brush, 2), world.Translation, world.Translation + dir * MathF.Max(1, _distance * 0.08f));
                }
                ctx.DrawText(Text(light.LightType.ToString(), 10, Brushes.White), p + new Point(9, -6));
            }
            if (cam is not null)
            {
                ctx.DrawRectangle(Brushes.White, new Pen(selected ? Tokens.Accent : Tokens.Background, selected ? 3 : 1), new Rect(p.X - 7, p.Y - 5, 14, 10), 2, 2);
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

    private static readonly Vector3[] WorldAxes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];

    /// <summary>Where the handles are and which way they point, or null when nothing that can be moved is selected.</summary>
    private (Vector3 Origin, Vector3[] Axes)? Handles()
    {
        if (_session is null) return null;
        if (_drag == Drag.Axis && _transform is { } t && _tool != SceneTool.Move) return (t.Pivot, _axes);
        var roots = _session.SelectionRoots().Where(o => o.Transform is not null).ToList();
        if (roots.Count == 0) return null;
        // Resizing works along the object's own axes; several objects are only resized as a whole.
        var axes = _tool != SceneTool.Scale ? WorldAxes : roots is [var only] ? TransformDrag.Axes(_session.Scene.GetWorldMatrix(only)) : [];
        return (TransformDrag.Middle(roots.Select(o => _session.Scene.GetWorldMatrix(o).Translation)), axes);
    }

    /// <summary>Points on the ring for turning around an axis.</summary>
    private IEnumerable<Vector3> Ring(Vector3 origin, int axis)
    {
        Vector3 u = WorldAxes[(axis + 1) % 3], v = WorldAxes[(axis + 2) % 3];
        for (int i = 0; i <= 48; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / 48);
            yield return origin + (u * cos + v * sin) * GizmoLength;
        }
    }

    private void DrawHandles(DrawingContext ctx)
    {
        if (Handles() is not var (origin, axes) || ToScreen(origin) is not { } o) return;
        for (int a = 0; a < axes.Length; a++)
        {
            bool active = a == _axis || (_axis < 0 && a == _hoverAxis);
            var brush = active ? HoverBrush : AxisBrushes[a];
            double width = active ? 5 : 3;
            var name = a == 0 ? "X" : a == 1 ? "Y" : "Z";
            if (_tool == SceneTool.Rotate)
            {
                // The black edge first, all the way round, so it doesn't cut into the ring.
                foreach (var pen in new[] { new Pen(Tokens.Background, width + 2), new Pen(brush, width) })
                {
                    Vector3? last = null;
                    foreach (var p in Ring(origin, a))
                    {
                        if (last is { } from) Line3(ctx, pen, from, p);
                        last = p;
                    }
                }
                if (ToScreen(Ring(origin, a).ElementAt(6)) is { } at) ctx.DrawText(Text(name, 11, Tokens.Text), at + new Point(6, -6));
                continue;
            }
            if (ToScreen(origin + axes[a] * GizmoLength) is not { } tip) continue;
            ctx.DrawLine(new Pen(Tokens.Background, width + 2), o, tip);
            ctx.DrawLine(new Pen(brush, width), o, tip);
            if (_tool == SceneTool.Scale) ctx.DrawRectangle(brush, EdgePen, new Rect(tip.X - 6, tip.Y - 6, 12, 12));
            else ctx.DrawEllipse(brush, EdgePen, tip, 6, 6);
            ctx.DrawText(Text(name, 11, Tokens.Text), tip + new Point(8, -7));
        }
        if (_tool == SceneTool.Scale)
            ctx.DrawRectangle(_axis == Middle || (_axis < 0 && _hoverAxis == Middle) ? HoverBrush : Tokens.Warning, EdgePen, new Rect(o.X - 8, o.Y - 8, 16, 16));
        else ctx.DrawEllipse(Brushes.White, null, o, 3, 3);
    }

    private static FormattedText Text(string s, double size, IBrush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Inter, Segoe UI, sans-serif"), size, brush);

    // ================================================================================================ picking

    private BoundingBox BoundsOf(GameObject o)
    {
        var b = BoundingBox.Empty;
        foreach (var d in _queue.Draws)
            if (d.Object == o || IsDescendant(d.Object, o)) b = b.Include(d.Bounds);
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
            if (!RayBox(origin, dir, d.Bounds, out _)) continue;
            if (!Matrix4x4.Invert(d.World, out var inv)) continue;
            var lo = Vector3.Transform(origin, inv);
            var ld = Vector3.TransformNormal(dir, inv);
            var (m, points) = (d.Mesh, d.Points);
            for (int i = d.Part.Start; i + 2 < d.Part.Start + d.Part.Count; i += 3)
            {
                if (!RayTriangle(lo, ld, points[m.Indices[i]], points[m.Indices[i + 1]], points[m.Indices[i + 2]], out var t)) continue;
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
        if (Handles() is not var (origin, axes) || ToScreen(origin) is not { } o) return -1;
        if (_tool == SceneTool.Scale && Math.Abs(screen.X - o.X) <= 10 && Math.Abs(screen.Y - o.Y) <= 10) return Middle;
        int best = -1;
        double bestD = 9;
        for (int a = 0; a < axes.Length; a++)
        {
            double d = double.MaxValue;
            if (_tool == SceneTool.Rotate)
            {
                Point? last = null;
                foreach (var p in Ring(origin, a).Select(ToScreen))
                {
                    if (last is { } from && p is { } to) d = Math.Min(d, DistanceToSegment(screen, from, to));
                    last = p;
                }
            }
            else if (ToScreen(origin + axes[a] * GizmoLength) is { } tip) d = DistanceToSegment(screen, o, tip);
            if (d < bestD) { bestD = d; best = a; }
        }
        return best;
    }

    private void BeginHandle(int axis, Point at)
    {
        if (_session is null || Handles() is not var (origin, axes) || ToScreen(origin) is not { } center) return;
        _transform = new TransformDrag(_session.Scene, _session.SelectionRoots());
        _axes = axes;
        _axis = axis;
        _dragCenter = center;
        _turned = 0;
        _dragDirection = default;
        // How far, in pixels, one unit along the axis is on the screen.
        if (axis < axes.Length && _tool != SceneTool.Rotate && ToScreen(origin + axes[axis] * GizmoLength) is { } tip) _dragDirection = (tip - center) / GizmoLength;
        _drag = Drag.Axis;
        var verb = _tool switch { SceneTool.Rotate => "Rotate", SceneTool.Scale => "Resize", _ => "Move" };
        _session.BeginBatch($"{verb} {_transform.Title}", ChangeSource.Viewport);
    }

    private void DragHandle(Point pos, Point before, bool snap)
    {
        if (_session is null || _transform is not { } t) return;
        if (!_session.InBatch || !t.IsValid(_session.Scene)) { EndDrag(); return; } // something else changed the scene
        Avalonia.Vector mouse = pos - _press;
        double length2 = Avalonia.Vector.Dot(_dragDirection, _dragDirection);
        var units = length2 < 1 ? 0 : (float)(Avalonia.Vector.Dot(mouse, _dragDirection) / length2); // an axis pointing at the viewer can't be dragged
        switch (_tool)
        {
            case SceneTool.Move:
                var delta = _axes[_axis] * units;
                _session.ApplyInBatch(() => t.Move(delta, snap));
                break;
            case SceneTool.Rotate:
                // Follow the mouse around the middle. Seen from behind, the same movement turns the other way.
                var a = before - _dragCenter; var b = pos - _dragCenter;
                if (Math.Abs(a.X) + Math.Abs(a.Y) < 2 || Math.Abs(b.X) + Math.Abs(b.Y) < 2) break;
                var step = (Math.Atan2(a.Y, a.X) - Math.Atan2(b.Y, b.X)) * 180 / Math.PI;
                _turned += Math.IEEERemainder(step, 360) * (Vector3.Dot(WorldAxes[_axis], Eye - t.Pivot) >= 0 ? 1 : -1);
                _session.ApplyInBatch(() => t.Rotate(WorldAxes[_axis], (float)_turned, snap));
                break;
            default:
                var factor = _axis == Middle ? (float)(1 + (mouse.X - mouse.Y) / 100) : 1 + units / GizmoLength;
                _session.ApplyInBatch(() => t.Scale(factor, _axis == Middle ? -1 : _axis, flat: false, snap));
                break;
        }
        Invalidate();
    }

    private void EndDrag()
    {
        var wasTransform = _transform is not null;
        _transform = null;
        _drag = Drag.None;
        _axis = -1;
        if (wasTransform) _session?.EndBatch();
        InvalidateVisual();
    }

    private void SelectBox(Point to)
    {
        _session!.Select(_boxBase.Where(o => o.Scene == _session.Scene).Concat(ObjectsIn(new Rect(_press, to).Normalize())));
        InvalidateVisual();
    }

    /// <summary>Objects whose outline on the screen touches the box.</summary>
    private IEnumerable<GameObject> ObjectsIn(Rect box)
    {
        var scene = _session!.Scene;
        var inside = new HashSet<GameObject>();
        foreach (var d in _queue.Draws)
        {
            if (inside.Contains(d.Object)) continue;
            var b = d.Bounds;
            Rect? shown = null;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
                if (ToScreen(corner) is not { } p) { shown = null; break; } // partly behind the viewer, such as the ground
                var dot = new Rect(p, new Size(0, 0));
                shown = shown is { } s ? s.Union(dot) : dot;
            }
            if (shown is { } r && r.X <= box.Right && r.Right >= box.X && r.Y <= box.Bottom && r.Bottom >= box.Y) inside.Add(d.Object);
        }
        foreach (var o in scene.Objects)
            if (TextArea(o) is { } area ? area.Intersects(box)
                : (o.GetComponent<Light>() is not null || o.GetComponent<Camera>() is not null) && scene.IsActiveInHierarchy(o) && ToScreen(scene.GetWorldMatrix(o).Translation) is { } p && box.Contains(p))
                inside.Add(o);
        return scene.Objects.Where(inside.Contains).ToList();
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
        else if (props.IsLeftButtonPressed && GizmoAxisAt(pt.Position) is var axis and >= 0) BeginHandle(axis, pt.Position);
        else if (props.IsLeftButtonPressed) _drag = Drag.Pending;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        var before = _last;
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
            case Drag.Axis:
                DragHandle(pos, before, e.KeyModifiers.HasFlag(KeyModifiers.Control));
                break;
            case Drag.Pending when _session is not null && Point.Distance(pos, _press) >= 4:
                _boxBase = Extends(e) ? _session.Selection.ToList() : [];
                _drag = Drag.Box;
                SelectBox(pos);
                break;
            case Drag.Box when _session is not null:
                SelectBox(pos);
                break;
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
        {
            var hit = Pick(pos);
            if (!Extends(e)) _session.Select(hit);
            else if (hit is not null) _session.ToggleSelected(hit);
        }
        EndDrag();
        e.Pointer.Capture(null);
    }

    private static bool Extends(PointerEventArgs e) => e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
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
        else if (e.Key == Key.Escape && _drag == Drag.Axis) { _session?.CancelBatch(); EndDrag(); e.Handled = true; }
        else if (e.Key == Key.Escape && _drag == Drag.Box) { EndDrag(); _session?.Select(_boxBase); e.Handled = true; }
    }

    /// <summary>Orbits the view (for snapshots and tests).</summary>
    public void SetView(Vector3 target, float yaw, float pitch, float distance)
    {
        _target = target; _yaw = yaw; _pitch = pitch; _distance = distance;
        Invalidate();
    }
}
