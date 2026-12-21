using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Tessera.AssetManagement;
using Tessera.Editor.Effects;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Rendering2D;
using Tessera.Tilemaps;
using AvPoint = Avalonia.Point;
using AvColor = Avalonia.Media.Color;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// The 2D scene view: draws sprites, the game camera frame and a grid, and lets the user select and move objects.
/// Controls: click selects, Ctrl or Shift + click adds or removes, dragging over empty space selects everything the box
/// touches. Drag an object to move the selection, or use the handles of the current <see cref="Tool"/>. Ctrl snaps, Escape
/// takes the drag back. Middle/right drag or Space+drag to pan, mouse wheel to zoom, F to frame the selection, Home to reset the view.
/// Uses the same <see cref="CameraMath"/> as the runtime so the editor matches what the game shows.
/// <para>Gizmos: collider outlines of the selected object (or of every object with <see cref="ShowAllColliders"/>),
/// the cell grid of a selected <see cref="Tilemap"/> and the bounds rectangle of a selected <see cref="CameraFollow2D"/>.</para>
/// <para>Tile painting (<see cref="PaintMode"/> with a Tilemap selected): left-drag paints <see cref="PaintTile"/>,
/// right-drag (or left-drag with <see cref="Eraser"/>) erases, middle drag or Space+drag still pans. One stroke is one
/// undo step. Escape leaves paint mode.</para>
/// </summary>
public sealed partial class SceneViewport : Control
{
    private enum DragMode { None, Pan, Box, Move, MoveX, MoveY, Rotate, Scale, ScaleX, ScaleY, Paint, Erase, Corner }

    /// <summary>Most cells a single paint step may grow the map by on one axis (guards against a stray click far away).</summary>
    private const int MaxGrowPerStep = 256;

    private EditorSession? _session;
    private Vector2 _viewCenter;
    private double _pixelsPerUnit = 60;
    private DragMode _drag;
    private AvPoint _dragStartScreen;
    private TransformDrag? _transform;
    private DragMode _hover;
    /// <summary>False until the mouse has moved far enough to be a drag and not a click.</summary>
    private bool _moved;
    /// <summary>The selected object under a press. Releasing without a drag selects it alone, or takes it out.</summary>
    private (GameObject Object, bool Toggle)? _clicked;
    private IReadOnlyList<GameObject> _boxBase = [];
    private AvPoint _boxEnd;
    private string? _readout;
    private SceneTool _tool;
    private Avalonia.Vector _scaleAxis;
    private bool _spaceDown;
    private readonly Dictionary<string, Bitmap?> _bitmaps = new();
    private readonly Tessera.Rendering2D.RenderQueue2D _queue = new();
    private readonly GlyphPainter _glyphs = new();
    private readonly ParticlePainter _particles = new();
    private readonly HashSet<ParticleSystem2D> _previewed = new();
    private readonly DispatcherTimer _previewTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly System.Diagnostics.Stopwatch _previewClock = new();
    private readonly List<StaticCollider2D> _providerBoxes = new();
    private readonly Dictionary<Tessera.Core.Color, IPen> _linePens = new();
    private readonly List<(int Column, int Row)> _strokeCells = new();
    private bool _showAllColliders;
    private bool _paintMode;
    private bool _eraser;
    private int _paintTile;
    private int _strokeId;
    private (int Column, int Row)? _lastCell;
    private (int Column, int Row)? _hoverCell;
    private string? _paintHint;

    private static readonly IBrush Background = Tokens.Background;
    private static readonly IPen GridMinor = new Pen(Tokens.Panel, 1);
    private static readonly IPen GridMajor = new Pen(Tokens.Tint(Tokens.BorderHex, 0.75), 1);
    private static readonly IPen AxisX = new Pen(Tokens.Tint(Tokens.TextHex, 0.45), 1.5);
    private static readonly IPen AxisY = new Pen(Tokens.Tint(Tokens.TextHex, 0.45), 1.5);
    private static readonly IPen CameraPen = new Pen(Tokens.Text, 1, new DashStyle([4, 4], 0));
    private static readonly IPen SelectionPen = new Pen(Tokens.Accent, 2);
    /// <summary>Black edges around white lines, so that they show on white objects too.</summary>
    private static readonly IPen SelectionEdge = new Pen(Tokens.Background, 5);
    private static readonly IPen HandleEdge = new Pen(Tokens.Background, 1.5);
    private static readonly IBrush BoxBrush = Tokens.Tint(Tokens.AccentHex, 0.12);
    private static readonly IPen BoxPen = new Pen(Tokens.Accent, 1);
    private static readonly IBrush HandleBrush = Tokens.Tint(Tokens.AccentHex, 0.75);
    private static readonly IBrush HoverHandleBrush = Tokens.Text;
    private static readonly IBrush GizmoX = Tokens.AxisX;
    private static readonly IBrush GizmoY = Tokens.AxisY;
    private static readonly IBrush MarkerBrush = Tokens.Muted;
    private static readonly IBrush LabelBrush = Tokens.Muted;
    private static readonly IPen TilemapPen = new Pen(Tokens.Purple, 1.5);
    private static readonly IPen TilemapCellPen = new Pen(Tokens.Tint(Tokens.PurpleHex, 0.25), 1);
    private static readonly IBrush TilemapLabelBrush = Tokens.Purple;
    private static readonly IPen HoverPen = new Pen(Tokens.Text, 1.5);
    private static readonly IBrush HoverPaintBrush = Tokens.Tint(Tokens.AccentHex, 0.25);
    private static readonly IBrush HoverEraseBrush = Tokens.Tint(Tokens.BackgroundHex, 0.75);
    private static readonly IPen BoundsPen = new Pen(Tokens.Warning, 1.5, new DashStyle([6, 3], 0));
    private static readonly IPen BoundsOffPen = new Pen(Tokens.Tint(Tokens.WarningHex, 0.5), 1, new DashStyle([2, 4], 0));
    private static readonly IBrush BoundsLabelBrush = Tokens.Warning;
    private static readonly IBrush HintBrush = Tokens.Warning;

    public SceneViewport()
    {
        _previewTimer.Tick += OnPreviewTick;
        Focusable = true;
        ClipToBounds = true;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = _session is not null && e.Data.Contains(AssetBrowser.AssetBrowserView.PrefabDragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (_session is null || e.Data.Get(AssetBrowser.AssetBrowserView.PrefabDragFormat) is not string id || _session.Prefabs.Get(id) is not { } prefab) return;
            _session.PlacePrefab(prefab, ToWorld(e.GetPosition(this)));
            Focus();
        });
    }

    /// <summary>The world point at the middle of the view (where "Place in Scene" puts things).</summary>
    public Vector2 ViewCenter => ToWorld(new AvPoint(Bounds.Width / 2, Bounds.Height / 2));

    /// <summary>Shown as a hint overlay (e.g. "3D view: Phase 5").</summary>
    public string? Banner { get; set; }

    /// <summary>Which handles the selection shows.</summary>
    public SceneTool Tool
    {
        get => _tool;
        set { if (_tool == value) return; if (_transform is not null) EndDrag(); _tool = value; _hover = DragMode.None; InvalidateVisual(); }
    }

    /// <summary>Draw the outline of every collider in the scene (not only the selected object's).</summary>
    public bool ShowAllColliders
    {
        get => _showAllColliders;
        set { _showAllColliders = value; InvalidateVisual(); }
    }

    /// <summary>When true and a Tilemap object is selected, dragging in the view paints tiles instead of moving objects.</summary>
    public bool PaintMode
    {
        get => _paintMode;
        set { if (_paintMode == value) return; _paintMode = value; _hoverCell = null; _paintHint = null; InvalidateVisual(); PaintStateChanged?.Invoke(); }
    }

    /// <summary>When true, the left button erases too (the right button always erases in paint mode).</summary>
    public bool Eraser
    {
        get => _eraser;
        set { if (_eraser == value) return; _eraser = value; InvalidateVisual(); PaintStateChanged?.Invoke(); }
    }

    /// <summary>Tile index (sprite-sheet frame, 0 or more) painted by the left button.</summary>
    public int PaintTile
    {
        get => _paintTile;
        set { value = Math.Max(0, value); if (_paintTile == value) return; _paintTile = value; InvalidateVisual(); PaintStateChanged?.Invoke(); }
    }

    /// <summary>Raised when <see cref="PaintMode"/>, <see cref="Eraser"/> or <see cref="PaintTile"/> changes (the palette follows).</summary>
    public event Action? PaintStateChanged;

    /// <summary>The selected object's Tilemap, if it has one and nothing else is selected.</summary>
    public Tilemap? SelectedTilemap => _session is { Selection: [{ Scene: not null } sel] } ? sel.GetComponent<Tilemap>() : null;

    private bool CanPaint => _paintMode && SelectedTilemap is not null;

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.ObjectChanged -= OnObjectChanged;
            _session.SelectionChanged -= OnSelectionChanged;
            _session.SceneStructureChanged -= InvalidateVisual;
        }
        _session = session;
        foreach (var b in _bitmaps.Values) b?.Dispose();
        _bitmaps.Clear();
        foreach (var tb in _tinted.Values) tb?.Dispose();
        _tinted.Clear();
        _particles.Clear();
        UpdatePreviews();
        if (session is not null)
        {
            session.ObjectChanged += OnObjectChanged;
            session.SelectionChanged += OnSelectionChanged;
            session.SceneStructureChanged += InvalidateVisual;
        }
        ResetView();
    }

    private void OnObjectChanged(GameObject? _, ChangeSource __) { UpdatePreviews(); InvalidateVisual(); }

    /// <summary>The effects as they are being edited. Selected particle systems play with them in the scene view.</summary>
    public EffectStore? Effects { get; set; }

    /// <summary>Plays the particle systems of selected objects, and stops those that are no longer selected.</summary>
    private void UpdatePreviews()
    {
        HashSet<ParticleSystem2D> now = _session is null || Effects is null ? [] : _session.Selection.Where(o => o.Scene == _session.Scene && _session.Scene.IsActiveInHierarchy(o))
            .SelectMany(o => o.Components.OfType<ParticleSystem2D>()).Where(p => !p.Effect.IsEmpty).ToHashSet();
        foreach (var old in _previewed) if (!now.Contains(old)) old.EndPreview();
        _previewed.Clear();
        _previewed.UnionWith(now);
        if (_previewed.Count > 0 == _previewTimer.IsEnabled) return;
        _previewTimer.IsEnabled = _previewed.Count > 0;
        _previewClock.Restart();
    }

    private TimeSpan _drawTime; // what drawing the scene took last time

    private void OnPreviewTick(object? sender, EventArgs e)
    {
        float seconds = Math.Min(0.05f, (float)_previewClock.Elapsed.TotalSeconds);
        _previewClock.Restart();
        if (!IsEffectivelyVisible || Effects is null) return;
        foreach (var p in _previewed) if (p.GameObject?.Scene is not null) p.Preview(Effects.Library, seconds);
        InvalidateVisual();
        ParticlePainter.Rest(_previewTimer, _previewClock.Elapsed + _drawTime);
    }

    private void OnSelectionChanged(GameObject? selected)
    {
        _hoverCell = null;
        _paintHint = null;
        // Selecting something that is not a tilemap ends paint mode, so the next tilemap selection starts in select/move mode.
        if (_paintMode && _drag == DragMode.None && selected?.GetComponent<Tilemap>() is null) PaintMode = false;
        UpdatePreviews();
        InvalidateVisual();
    }

    /// <summary>Forgets cached textures (after assets change on disk).</summary>
    public void ReloadTextures()
    {
        foreach (var b in _bitmaps.Values) b?.Dispose();
        _bitmaps.Clear();
        foreach (var tb in _tinted.Values) tb?.Dispose();
        _tinted.Clear();
        _particles.Clear();
        InvalidateVisual();
    }

    public void ResetView()
    {
        _viewCenter = Vector2.Zero;
        _pixelsPerUnit = 60;
        var cam = _session is null ? null : CameraMath.FindMainCamera(_session.Scene);
        if (cam?.GameObject is { } co && _session is not null)
        {
            var w = _session.Scene.GetWorldMatrix(co);
            _viewCenter = new Vector2(w.M41, w.M42);
            if (Bounds.Height > 0) _pixelsPerUnit = Math.Clamp(Bounds.Height * 0.8 / (2 * cam.OrthographicSize), 2, 2000);
        }
        InvalidateVisual();
    }

    /// <summary>
    /// Where the view shows an object. The same as its world matrix, except for text fixed to the screen: that is drawn
    /// inside the camera frame, where the game will show it.
    /// </summary>
    private Matrix4x4 ShownMatrix(Scene scene, GameObject o) => scene.GetWorldMatrix(o) * ScreenPlacement(o);

    private Matrix4x4 ScreenPlacement(GameObject o) =>
        o.GetComponent<TextRenderer>() is { Anchor: not TextAnchor.World } text && o.GetComponent<SpriteRenderer>() is null
            ? _queue.ScreenPlacement(TextRenderer.AnchorPoint(text.Anchor)) : Matrix4x4.Identity;

    private float GameAspect => _session?.Project.Settings.Window is { Width: > 0, Height: > 0 } w ? (float)w.Width / w.Height : 16f / 9f;

    private void BuildQueue(Scene scene)
    {
        _queue.Assets = _session?.Project.Assets;
        _queue.Aspect = GameAspect;
        _queue.ScreenInWorld = true;
        if (Bounds.Width > 0)
        {
            var (min, max) = (ToWorld(new AvPoint(0, Bounds.Height)), ToWorld(new AvPoint(Bounds.Width, 0)));
            _queue.View = new Vector4(min.X, min.Y, max.X, max.Y);
        }
        _queue.Build(scene);
    }

    public void FrameSelection()
    {
        if (_session?.Selected is not { } sel) return;
        if (_session.Selection.Count > 1) { FrameObjects(_session.Selection); return; }
        var w = ShownMatrix(_session.Scene, sel);
        _viewCenter = new Vector2(w.M41, w.M42);
        if (sel.GetComponent<Tilemap>() is { Columns: >= 1 } map && map.Rows > 0 && Bounds.Height > 0
            && float.IsFinite(map.CellSize.X) && float.IsFinite(map.CellSize.Y))
        {
            var half = new Vector2(map.Columns * map.CellSize.X, -map.Rows * map.CellSize.Y) * 0.5f;
            var center = Vector2.Transform(half, w);
            var extent = Math.Max(Math.Abs(half.X * w.M11) * 2, Math.Abs(half.Y * w.M22) * 2) + 1;
            if (float.IsFinite(center.X) && float.IsFinite(center.Y) && float.IsFinite(extent))
            {
                _viewCenter = center;
                _pixelsPerUnit = Math.Clamp(Math.Min(Bounds.Width, Bounds.Height) * 0.9 / extent, 2, 2000);
            }
            InvalidateVisual();
            return;
        }
        var sprite = sel.GetComponent<SpriteRenderer>();
        if (sprite is not null && Bounds.Height > 0)
        {
            var size = Math.Max(sprite.Size.X * Math.Abs(w.M11) + 1, sprite.Size.Y * Math.Abs(w.M22) + 1);
            _pixelsPerUnit = Math.Clamp(Math.Min(Bounds.Width, Bounds.Height) * 0.5 / size, 2, 2000);
        }
        InvalidateVisual();
    }

    private void FrameObjects(IEnumerable<GameObject> objects)
    {
        BuildQueue(_session!.Scene);
        var set = objects.ToHashSet();
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        void Add(Vector2 p) { if (float.IsFinite(p.X) && float.IsFinite(p.Y)) (min, max) = (Vector2.Min(min, p), Vector2.Max(max, p)); }
        foreach (var o in set) { var m = ShownMatrix(_session.Scene, o); Add(new Vector2(m.M41, m.M42)); }
        foreach (var d in _queue.Sprites)
            if (d is { Owner: not null, Batched: false } && set.Contains(d.Owner)) { Add(d.C0); Add(d.C1); Add(d.C2); Add(d.C3); }
        if (min.X > max.X || Bounds.Height <= 0) return;
        _viewCenter = (min + max) / 2;
        var size = max - min + Vector2.One;
        _pixelsPerUnit = Math.Clamp(Math.Min(Bounds.Width / size.X, Bounds.Height / size.Y) * 0.8, 2, 2000);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------------------------------------- transforms

    private AvPoint ToScreen(Vector2 world) => new(
        Bounds.Width / 2 + (world.X - _viewCenter.X) * _pixelsPerUnit,
        Bounds.Height / 2 - (world.Y - _viewCenter.Y) * _pixelsPerUnit);

    private Vector2 ToWorld(AvPoint screen) => new(
        (float)((screen.X - Bounds.Width / 2) / _pixelsPerUnit + _viewCenter.X),
        (float)(-(screen.Y - Bounds.Height / 2) / _pixelsPerUnit + _viewCenter.Y));

    // ------------------------------------------------------------------------------------------------- rendering

    private string? _drawError;

    /// <summary>
    /// Draws the scene. An exception must not leave this method: Avalonia draws outside the editor's error handling, so it
    /// would close the editor. A problem is logged once and shown in the view instead.
    /// </summary>
    public override void Render(DrawingContext ctx)
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            RenderScene(ctx);
            _drawTime = System.Diagnostics.Stopwatch.GetElapsedTime(began);
            _drawError = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_drawError != ex.Message) Debugging.Log.Error("viewport", $"The scene view could not be drawn completely: {ex.Message}");
            _drawError = ex.Message;
            ctx.DrawText(Text("Something in this scene could not be drawn. See the Console.", 12, LabelBrush), new AvPoint(8, 28));
        }
    }

    private void RenderScene(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(Background, bounds);
        DrawGrid(ctx);
        if (_session is null) return;
        var scene = _session.Scene;

        BuildQueue(scene);
        for (int i = 0; i < _queue.Sprites.Count; i++)
        {
            var d = _queue.Sprites[i];
            if (d.Batched)
            {
                int end = i + 1;
                while (end < _queue.Sprites.Count && _queue.Sprites[end].Batched) end++;
                _particles.Draw(ctx, _queue.Sprites, i, end, ToScreen(Vector2.Zero), _pixelsPerUnit, Bounds.Size, _session.Project);
                i = end - 1;
                continue;
            }
            var s0 = ToScreen(d.C0); var s1 = ToScreen(d.C1); var s2 = ToScreen(d.C2); var s3 = ToScreen(d.C3);
            // Cull quads that are entirely off-screen (large tilemaps).
            double minX = Math.Min(Math.Min(s0.X, s1.X), Math.Min(s2.X, s3.X)), maxX = Math.Max(Math.Max(s0.X, s1.X), Math.Max(s2.X, s3.X));
            double minY = Math.Min(Math.Min(s0.Y, s1.Y), Math.Min(s2.Y, s3.Y)), maxY = Math.Max(Math.Max(s0.Y, s1.Y), Math.Max(s2.Y, s3.Y));
            if (maxX < 0 || maxY < 0 || minX > Bounds.Width || minY > Bounds.Height) continue;
            if (d.TextureId == BuiltInFont.TextureId) { _glyphs.Draw(ctx, d, s0, s2, s3); continue; }
            var bmp = GetBitmap(d.TextureId, out var filter, out var meta);
            var c = d.Color;
            if (bmp is not null && (c.R8 != 255 || c.G8 != 255 || c.B8 != 255)) bmp = GetTinted(d.TextureId!, bmp, c);
            if (bmp is null)
            {
                ctx.DrawGeometry(new SolidColorBrush(AvColor.FromArgb(c.A8, c.R8, c.G8, c.B8)), null, Quad(s0, s1, s2, s3));
                continue;
            }
            // Map source pixels onto the quad: x axis along the top edge, y axis down the left edge.
            var (tl, tr, bl) = (d.FlipX, d.FlipY) switch
            {
                (false, false) => (s3, s2, s0),
                (true, false) => (s2, s3, s1),
                (false, true) => (s0, s1, s3),
                (true, true) => (s1, s0, s2),
            };
            var src = SpriteSheet.Resolve(d, meta, bmp.PixelSize.Width, bmp.PixelSize.Height);
            double w = src.Width, h = src.Height;
            if (w <= 0 || h <= 0) continue;
            var m = new Matrix((tr.X - tl.X) / w, (tr.Y - tl.Y) / w, (bl.X - tl.X) / h, (bl.Y - tl.Y) / h, tl.X, tl.Y);
            using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = filter == TextureFilter.Point ? Avalonia.Media.Imaging.BitmapInterpolationMode.None : Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
            using (ctx.PushTransform(m))
            using (ctx.PushOpacity(c.A))
                ctx.DrawImage(bmp, new Rect(src.X, src.Y, w, h), new Rect(0, 0, w, h));
        }
        // Collider outlines: all of them, or only the selected object's. A gizmo must never break the frame.
        try
        {
            if (_showAllColliders) PhysicsDebugDraw.AddColliders(scene, _queue);
            else
                foreach (var owner in _session.Selection)
                    if (owner.Scene == scene && scene.IsActiveInHierarchy(owner)) AddColliderLines(scene, owner);
        }
        catch (Exception ex) { Debugging.Log.Warn("viewport", $"Collider outlines skipped: {ex.Message}"); }
        foreach (var line in _queue.Lines)
        {
            var a = ToScreen(line.A); var b = ToScreen(line.B);
            if (IsFinite(a) && IsFinite(b)) ctx.DrawLine(LinePen(line.Color), a, b);
        }

        // Markers for objects that draw nothing (cameras, empties).
        var drawn = new HashSet<GameObject>();
        foreach (var d in _queue.Sprites) if (d is { Owner: not null, Batched: false }) drawn.Add(d.Owner);
        foreach (var o in scene.Objects)
        {
            if (!scene.IsActiveInHierarchy(o) || drawn.Contains(o)) continue;
            var wm = ShownMatrix(scene, o);
            var p = ToScreen(new Vector2(wm.M41, wm.M42));
            if (o.GetComponent<Camera>() is { } cam) DrawCameraFrame(ctx, scene, o, cam);
            ctx.DrawEllipse(MarkerBrush, null, p, 4, 4);
            ctx.DrawText(Text(o.Name, 11, LabelBrush), new AvPoint(p.X + 7, p.Y - 7));
        }

        if (_session.Selected is { } sel && sel.Scene == scene)
        {
            if (sel.GetComponent<Tilemap>() is { } map) DrawTilemapGrid(ctx, scene, sel, map);
            if (sel.GetComponent<CameraFollow2D>() is { } follow) DrawFollowBounds(ctx, follow);
            foreach (var o in _session.Selection) if (o.Scene == scene) DrawSelection(ctx, scene, o, drawn.Contains(o));
            if (!CanPaint) DrawHandles(ctx);
            DrawPolygonCorners(ctx);
            if (_tool == SceneTool.Rotate && _session.Selection.Any(o => o.GetComponent<Rigidbody2D>() is { BodyType: BodyType2D.Dynamic, CanRotate: false }))
                ctx.DrawText(Text("Collision shapes turn too. In the game it keeps this angle; turn on Can Rotate in its Rigidbody2D to let it tip over and roll.", 11, HintBrush), new AvPoint(8, Bounds.Height - 38));
        }
        if (_drag == DragMode.Box && _moved) ctx.DrawRectangle(BoxBrush, BoxPen, new Rect(_dragStartScreen, _boxEnd).Normalize());

        if (CanPaint)
        {
            var mode = _eraser ? "Erase" : $"Paint tile {_paintTile}";
            ctx.DrawText(Text($"{mode}  ·  left-drag {(_eraser ? "erases" : "paints")}, right-drag erases, middle or Space+drag pans, Esc leaves paint mode", 11, LabelBrush),
                new AvPoint(8, Bounds.Height - 38));
            if (_paintHint is not null) ctx.DrawText(Text(_paintHint, 11, HintBrush), new AvPoint(8, Bounds.Height - 56));
        }

        var zoom = Text($"{_pixelsPerUnit / 60 * 100:F0}%   {(_session.Scene.Dimension == SceneDimension.TwoD ? "2D" : "3D (XY)")}", 11, LabelBrush);
        ctx.DrawText(zoom, new AvPoint(8, Bounds.Height - 20));
        if (Banner is not null) ctx.DrawText(Text(Banner, 12, LabelBrush), new AvPoint(8, 8));
    }

    private void DrawGrid(DrawingContext ctx)
    {
        var step = 1.0;
        while (step * _pixelsPerUnit < 12) step *= 5;
        while (step * _pixelsPerUnit > 120) step /= 5;
        var min = ToWorld(new AvPoint(0, Bounds.Height));
        var max = ToWorld(new AvPoint(Bounds.Width, 0));
        var x0 = Math.Floor(min.X / step) * step;
        for (var x = x0; x <= max.X; x += step)
        {
            var sx = ToScreen(new Vector2((float)x, 0)).X;
            var major = Math.Abs(Math.Round(x / (step * 5)) * step * 5 - x) < step * 0.01;
            ctx.DrawLine(major ? GridMajor : GridMinor, new AvPoint(sx, 0), new AvPoint(sx, Bounds.Height));
        }
        var y0 = Math.Floor(min.Y / step) * step;
        for (var y = y0; y <= max.Y; y += step)
        {
            var sy = ToScreen(new Vector2(0, (float)y)).Y;
            var major = Math.Abs(Math.Round(y / (step * 5)) * step * 5 - y) < step * 0.01;
            ctx.DrawLine(major ? GridMajor : GridMinor, new AvPoint(0, sy), new AvPoint(Bounds.Width, sy));
        }
        var origin = ToScreen(Vector2.Zero);
        ctx.DrawLine(AxisX, new AvPoint(0, origin.Y), new AvPoint(Bounds.Width, origin.Y));
        ctx.DrawLine(AxisY, new AvPoint(origin.X, 0), new AvPoint(origin.X, Bounds.Height));
    }

    private void DrawCameraFrame(DrawingContext ctx, Scene scene, GameObject o, Camera cam)
    {
        if (cam.Projection != CameraProjection.Orthographic || _session is null) return;
        var ws = _session.Project.Settings.Window;
        var h = cam.OrthographicSize; var w = h * GameAspect;
        var wm = scene.GetWorldMatrix(o);
        var c = new Vector2(wm.M41, wm.M42);
        var a = ToScreen(c + new Vector2(-w, h)); var b = ToScreen(c + new Vector2(w, -h));
        ctx.DrawRectangle(null, CameraPen, new Rect(a, b));
        ctx.DrawText(Text($"{o.Name} ({ws.Width}x{ws.Height})", 11, LabelBrush), new AvPoint(a.X, a.Y - 18)); // outside the frame, where it cannot cover on-screen text
    }

    /// <summary>Adds the outlines of one object's colliders (and tilemap collision boxes) to the line queue.</summary>
    private void AddColliderLines(Scene scene, GameObject obj)
    {
        PhysicsDebugDraw.AddJoints(scene, _queue, obj);
        PhysicsGeometry2D.GetFrame(scene, obj, out var pos, out var scale, out var angle);
        if (!PhysicsGeometry2D.IsFinite(pos)) return;
        var bodyColor = obj.GetComponent<Rigidbody2D>()?.BodyType switch
        {
            BodyType2D.Dynamic => PhysicsDebugDraw.DynamicColor,
            BodyType2D.Kinematic => PhysicsDebugDraw.KinematicColor,
            _ => PhysicsDebugDraw.StaticColor,
        };
        foreach (var comp in obj.Components)
        {
            if (comp is Collider2D col && PhysicsGeometry2D.TryGetShape(col, scale, out ColliderShape2D shape, out _))
                PhysicsDebugDraw.AddShape(_queue, shape, pos, angle, col.IsTrigger ? PhysicsDebugDraw.TriggerColor : bodyColor, col.OneWay && !col.IsTrigger);
            if (comp is IStaticColliderProvider2D provider)
            {
                _providerBoxes.Clear();
                provider.GetStaticColliders(scene, _providerBoxes);
                foreach (var box in _providerBoxes)
                {
                    var half = Vector2.Abs(box.Size) * 0.5f;
                    if (!PhysicsGeometry2D.IsFinite(box.Center) || !PhysicsGeometry2D.IsFinite(half)) continue;
                    PhysicsDebugDraw.AddBox(_queue, box.Center - half, box.Center + half, box.IsTrigger ? PhysicsDebugDraw.TriggerColor : PhysicsDebugDraw.StaticColor);
                }
            }
        }
    }

    private IPen LinePen(Tessera.Core.Color c)
    {
        if (_linePens.TryGetValue(c, out var pen)) return pen;
        if (_linePens.Count > 64) _linePens.Clear();
        // Collision shapes: white lines, dashed for areas that only notice a touch (triggers).
        pen = new Pen(Tokens.Text, 1.5, c == PhysicsDebugDraw.TriggerColor ? new DashStyle([3, 3], 0) : null);
        _linePens[c] = pen;
        return pen;
    }

    /// <summary>Outline and cell lines of a tilemap, plus the cell under the cursor while painting.</summary>
    private void DrawTilemapGrid(DrawingContext ctx, Scene scene, GameObject owner, Tilemap map)
    {
        var cs = map.CellSize;
        int cols = map.Columns, rows = map.Rows;
        if (cols < 1 || !(cs.X > 0) || !(cs.Y > 0) || !float.IsFinite(cs.X) || !float.IsFinite(cs.Y)) return;
        var m = scene.GetWorldMatrix(owner);
        AvPoint P(float c, float r) => ToScreen(Vector2.Transform(new Vector2(c * cs.X, -r * cs.Y), m));
        var tl = P(0, 0); var tr = P(cols, 0); var br = P(cols, rows); var bl = P(0, rows);
        if (!IsFinite(tl) || !IsFinite(tr) || !IsFinite(br) || !IsFinite(bl)) return;

        var cellW = Distance(tl, P(1, 0)); var cellH = Distance(tl, P(0, 1));
        if (Math.Min(cellW, cellH) >= 6 && cols + rows <= 1024)
        {
            for (int c = 1; c < cols; c++) ctx.DrawLine(TilemapCellPen, P(c, 0), P(c, rows));
            for (int r = 1; r < rows; r++) ctx.DrawLine(TilemapCellPen, P(0, r), P(cols, r));
        }
        ctx.DrawGeometry(null, TilemapPen, Quad(tl, tr, br, bl));
        ctx.DrawText(Text($"{owner.Name}  {cols} x {rows} tiles", 11, TilemapLabelBrush), new AvPoint(tl.X + 2, tl.Y - 16));

        if (CanPaint && _hoverCell is { } h && h.Column >= 0 && h.Row >= 0 && h.Column < 100000 && h.Row < 100000)
        {
            var erasing = _eraser || _drag == DragMode.Erase;
            var quad = Quad(P(h.Column, h.Row), P(h.Column + 1, h.Row), P(h.Column + 1, h.Row + 1), P(h.Column, h.Row + 1));
            ctx.DrawGeometry(erasing ? HoverEraseBrush : HoverPaintBrush, HoverPen, quad);
        }
    }

    /// <summary>The level bounds a CameraFollow2D keeps the camera inside (dimmed when useBounds is off).</summary>
    private void DrawFollowBounds(DrawingContext ctx, CameraFollow2D follow)
    {
        var min = follow.BoundsMin; var max = follow.BoundsMax;
        if (!PhysicsGeometry2D.IsFinite(min) || !PhysicsGeometry2D.IsFinite(max)) return;
        var a = ToScreen(min); var b = ToScreen(max);
        var rect = new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        ctx.DrawRectangle(null, follow.UseBounds ? BoundsPen : BoundsOffPen, rect);
        ctx.DrawText(Text(follow.UseBounds ? "Camera bounds" : "Camera bounds (useBounds is off)", 11, BoundsLabelBrush), new AvPoint(rect.X + 4, rect.Y + 4));
    }

    private static bool IsFinite(AvPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y);

    private static double Distance(AvPoint a, AvPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void DrawSelection(DrawingContext ctx, Scene scene, GameObject sel, bool visible)
    {
        var wm = ShownMatrix(scene, sel);
        if (GlyphPainter.BoundsOf(_queue, sel) is { } text)
        {
            var area = new Rect(ToScreen(text.Min), ToScreen(text.Max)).Normalize();
            ctx.DrawRectangle(null, SelectionEdge, area);
            ctx.DrawRectangle(null, SelectionPen, area);
        }
        if (sel.GetComponent<SpriteRenderer>() is { } sprite)
        {
            Span<Vector2> corners = stackalloc Vector2[4];
            CameraMath.SpriteCorners(wm, sprite.Size, sprite.Pivot, corners);
            var outline = Quad(ToScreen(corners[0]), ToScreen(corners[1]), ToScreen(corners[2]), ToScreen(corners[3]));
            ctx.DrawGeometry(null, SelectionEdge, outline);
            ctx.DrawGeometry(null, SelectionPen, outline);
        }
        if (!visible) ctx.DrawEllipse(null, SelectionPen, ToScreen(new Vector2(wm.M41, wm.M42)), 8, 8); // cameras and empty objects
    }

    // ------------------------------------------------------------------------------------------------- handles

    /// <summary>Length of the arrows and radius of the ring, in pixels.</summary>
    private const double HandleLength = 60;

    /// <summary>Where the handles are, or null when nothing that can be moved is selected.</summary>
    private AvPoint? HandleCenter()
    {
        if (_session is null) return null;
        if (_transform is { } t && _moved && (_drag is DragMode.Rotate or DragMode.Scale or DragMode.ScaleX or DragMode.ScaleY))
            return ToScreen(new Vector2(t.Pivot.X, t.Pivot.Y)); // stays put while turning and resizing
        var places = _session.SelectionRoots().Where(o => o.Transform is not null).Select(o => ShownMatrix(_session.Scene, o).Translation).ToList();
        if (places.Count == 0) return null;
        var middle = TransformDrag.Middle(places);
        var p = ToScreen(new Vector2(middle.X, middle.Y));
        return IsFinite(p) ? p : null;
    }

    /// <summary>Screen directions of the X and Y scale handles: the object's own axes. Several objects are only resized as a whole.</summary>
    private (Avalonia.Vector X, Avalonia.Vector Y)? ScaleAxes()
    {
        if (_session?.SelectionRoots() is not [var only]) return null;
        var axes = TransformDrag.Axes(ShownMatrix(_session.Scene, only));
        static Avalonia.Vector Direction(Vector3 v) => new Avalonia.Vector(v.X, -v.Y) is { Length: > 0.05 } d ? d.Normalize() : default;
        return (Direction(axes[0]), Direction(axes[1]));
    }

    private static void HandleLine(DrawingContext ctx, IBrush brush, double width, AvPoint a, AvPoint b)
    {
        ctx.DrawLine(new Pen(Tokens.Background, width + 3), a, b);
        ctx.DrawLine(new Pen(brush, width), a, b);
    }

    private void DrawHandles(DrawingContext ctx)
    {
        if (HandleCenter() is not { } p) return;
        IBrush Color(DragMode mode, IBrush normal) => _drag == mode || (_drag == DragMode.None && _hover == mode) ? HoverHandleBrush : normal;
        switch (_tool)
        {
            case SceneTool.Move: // X arrow (red), Y arrow (green), center square (free move)
                IBrush x = Color(DragMode.MoveX, GizmoX), y = Color(DragMode.MoveY, GizmoY);
                HandleLine(ctx, x, _hover == DragMode.MoveX || _drag == DragMode.MoveX ? 4 : 2.5, p, new AvPoint(p.X + 56, p.Y));
                ctx.DrawGeometry(x, HandleEdge, Tri(new AvPoint(p.X + 66, p.Y), new AvPoint(p.X + 54, p.Y - 6), new AvPoint(p.X + 54, p.Y + 6)));
                HandleLine(ctx, y, _hover == DragMode.MoveY || _drag == DragMode.MoveY ? 4 : 2.5, p, new AvPoint(p.X, p.Y - 56));
                ctx.DrawGeometry(y, HandleEdge, Tri(new AvPoint(p.X, p.Y - 66), new AvPoint(p.X - 6, p.Y - 54), new AvPoint(p.X + 6, p.Y - 54)));
                ctx.DrawRectangle(HandleBrush, HandleEdge, new Rect(p.X - 6, p.Y - 6, 12, 12));
                break;
            case SceneTool.Rotate:
                ctx.DrawEllipse(null, new Pen(Tokens.Background, 6), p, HandleLength, HandleLength);
                ctx.DrawEllipse(null, new Pen(Color(DragMode.Rotate, Tokens.AxisY), _hover == DragMode.Rotate || _drag == DragMode.Rotate ? 4 : 2.5), p, HandleLength, HandleLength);
                ctx.DrawEllipse(HandleBrush, HandleEdge, p, 4, 4);
                if (_session!.SelectionRoots() is [var only])
                {
                    // A line from the middle to the object's own "right" shows how far it is turned.
                    var right = TransformDrag.Axes(ShownMatrix(_session.Scene, only))[0];
                    var end = new AvPoint(p.X + right.X * HandleLength, p.Y - right.Y * HandleLength);
                    HandleLine(ctx, Tokens.Accent, 1.5, p, end);
                    ctx.DrawEllipse(Tokens.Accent, HandleEdge, end, 6, 6);
                }
                break;
            case SceneTool.Scale:
                if (ScaleAxes() is { } axes)
                    foreach (var (d, mode, brush) in new[] { (axes.X, DragMode.ScaleX, GizmoX), (axes.Y, DragMode.ScaleY, GizmoY) })
                    {
                        if (d == default) continue;
                        var c = Color(mode, brush);
                        HandleLine(ctx, c, _hover == mode || _drag == mode ? 4 : 2.5, p, p + d * HandleLength);
                        ctx.DrawRectangle(c, HandleEdge, new Rect(p + d * HandleLength - new Avalonia.Vector(6, 6), new Size(12, 12)));
                    }
                ctx.DrawRectangle(Color(DragMode.Scale, Tokens.Warning), HandleEdge, new Rect(p.X - 8, p.Y - 8, 16, 16));
                break;
        }
        if (_readout is not null && _drag is not (DragMode.None or DragMode.Corner)) ctx.DrawText(Text(_readout, 13, Tokens.Text), new AvPoint(p.X + 12, p.Y + 12));
    }

    /// <summary>The handle under the mouse.</summary>
    private DragMode HandleAt(AvPoint screen)
    {
        if (CanPaint || HandleCenter() is not { } p) return DragMode.None;
        var d = screen - p;
        switch (_tool)
        {
            case SceneTool.Move:
                if (Math.Abs(d.X) <= 8 && Math.Abs(d.Y) <= 8) return DragMode.Move;
                if (d.X > 8 && d.X < 70 && Math.Abs(d.Y) < 8) return DragMode.MoveX;
                if (-d.Y > 8 && -d.Y < 70 && Math.Abs(d.X) < 8) return DragMode.MoveY;
                break;
            case SceneTool.Rotate:
                if (Math.Abs(Distance(screen, p) - HandleLength) <= 8) return DragMode.Rotate;
                break;
            case SceneTool.Scale:
                if (Math.Abs(d.X) <= 10 && Math.Abs(d.Y) <= 10) return DragMode.Scale;
                if (ScaleAxes() is not { } axes) break;
                foreach (var (axis, mode) in new[] { (axes.X, DragMode.ScaleX), (axes.Y, DragMode.ScaleY) })
                    if (axis != default && Along(d, axis) is > 8 and < HandleLength + 10 && Math.Abs(d.X * axis.Y - d.Y * axis.X) < 8) return mode;
                break;
        }
        return DragMode.None;
    }

    private static double Along(AvPoint d, Avalonia.Vector axis) => d.X * axis.X + d.Y * axis.Y;

    private Bitmap? GetBitmap(string? assetId, out TextureFilter filter, out AssetMeta? meta)
    {
        filter = TextureFilter.Linear;
        meta = null;
        if (string.IsNullOrEmpty(assetId) || _session is null) return null;
        var entry = _session.Project.Assets.Get(assetId);
        if (entry is null) return null;
        filter = entry.Meta.Filter;
        meta = entry.Meta;
        if (_bitmaps.TryGetValue(assetId, out var b)) return b;
        try { b = new Bitmap(entry.FullPath); }
        catch (Exception ex) { Debugging.Log.Warn("viewport", $"Cannot load {entry.RelativePath}: {ex.Message}"); b = null; }
        _bitmaps[assetId] = b;
        return b;
    }

    private readonly Dictionary<(string Id, uint Rgb), Bitmap?> _tinted = new();

    /// <summary>
    /// The runtime multiplies texture colour by the sprite's tint; Avalonia can only apply opacity, so tinted textures are
    /// drawn from a cached copy whose pixels are pre-multiplied by the tint's RGB (alpha is applied separately).
    /// </summary>
    private Bitmap GetTinted(string assetId, Bitmap source, Tessera.Core.Color tint)
    {
        var key = (assetId, (uint)(tint.R8 << 16 | tint.G8 << 8 | tint.B8));
        if (_tinted.TryGetValue(key, out var cached)) return cached ?? source;
        if (_tinted.Count >= 128) { foreach (var b in _tinted.Values) b?.Dispose(); _tinted.Clear(); }
        WriteableBitmap? result = null;
        try
        {
            var size = source.PixelSize;
            result = new WriteableBitmap(size, source.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            using var fb = result.Lock();
            source.CopyPixels(fb, Avalonia.Platform.AlphaFormat.Premul);
            int stride = fb.RowBytes, bytes = stride * size.Height;
            var px = new byte[bytes];
            System.Runtime.InteropServices.Marshal.Copy(fb.Address, px, 0, bytes);
            int rb = tint.R8, gb = tint.G8, bb = tint.B8;
            for (int y = 0; y < size.Height; y++)
                for (int i = y * stride, end = i + size.Width * 4; i < end; i += 4)
                {
                    px[i] = (byte)(px[i] * bb / 255);         // B
                    px[i + 1] = (byte)(px[i + 1] * gb / 255); // G
                    px[i + 2] = (byte)(px[i + 2] * rb / 255); // R
                }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, fb.Address, bytes);
        }
        catch (Exception ex)
        {
            Debugging.Log.Warn("viewport", $"Tint preview unavailable: {ex.Message}");
            result?.Dispose();
            result = null;
        }
        _tinted[key] = result;
        return result ?? source;
    }

    private static StreamGeometry Quad(AvPoint a, AvPoint b, AvPoint c, AvPoint d)
    {
        var g = new StreamGeometry();
        using var s = g.Open();
        s.BeginFigure(a, true); s.LineTo(b); s.LineTo(c); s.LineTo(d); s.EndFigure(true);
        return g;
    }

    private static StreamGeometry Tri(AvPoint a, AvPoint b, AvPoint c)
    {
        var g = new StreamGeometry();
        using var s = g.Open();
        s.BeginFigure(a, true); s.LineTo(b); s.LineTo(c); s.EndFigure(true);
        return g;
    }

    private static FormattedText Text(string s, double size, IBrush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);

    // ------------------------------------------------------------------------------------------------- input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_session is null) return;
        var pt = e.GetCurrentPoint(this);
        _dragStartScreen = pt.Position;
        var painting = CanPaint;
        // In paint mode the right button erases, so panning is middle drag or Space+drag only.
        if (pt.Properties.IsMiddleButtonPressed || (pt.Properties.IsLeftButtonPressed && _spaceDown) || (pt.Properties.IsRightButtonPressed && !painting))
        {
            _drag = DragMode.Pan;
            e.Pointer.Capture(this);
            return;
        }
        if (painting && (pt.Properties.IsLeftButtonPressed || pt.Properties.IsRightButtonPressed))
        {
            _drag = pt.Properties.IsRightButtonPressed || _eraser ? DragMode.Erase : DragMode.Paint;
            _strokeId++;
            _lastCell = null;
            // One undo step per stroke, snapshotted only at the start and end (not on every pointer move).
            _session.BeginBatch(_drag == DragMode.Erase ? "Erase tiles" : "Paint tiles", ChangeSource.TilePaint);
            e.Pointer.Capture(this);
            PaintTo(pt.Position);
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (PressCorner(pt.Position, e.KeyModifiers, e.Pointer)) return; // polygon corners sit on top of everything

        var extend = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var handle = HandleAt(pt.Position); // handles first
        var hit = handle is DragMode.None or DragMode.Move ? HitTest(ToWorld(pt.Position)) : null;
        _moved = false;
        _readout = null;
        _clicked = hit is not null && _session.IsSelected(hit) ? (hit, extend) : null;
        e.Pointer.Capture(this);
        if (handle == DragMode.None && hit is null)
        {
            _boxBase = extend ? _session.Selection.ToList() : [];
            _boxEnd = pt.Position;
            _drag = DragMode.Box;
            _session.Select(_boxBase);
            return;
        }
        if (handle == DragMode.None && !_session.IsSelected(hit!)) _session.Select(extend ? [.. _session.Selection, hit!] : [hit!]);
        _drag = handle == DragMode.None ? DragMode.Move : handle;
        _scaleAxis = ScaleAxes() is { } axes ? _drag == DragMode.ScaleY ? axes.Y : axes.X : default;
        _transform = new TransformDrag(_session.Scene, _session.SelectionRoots(), ScreenPlacement);
    }

    /// <summary>One step of dragging the selection or a handle.</summary>
    private void DragTransform(AvPoint pos, bool snap)
    {
        if (_session is null || _transform is not { Count: > 0 } t) return;
        if (!_moved)
        {
            if (Distance(pos, _dragStartScreen) < 3) return;
            _moved = true;
            var verb = _drag switch { DragMode.Rotate => "Rotate", DragMode.Scale or DragMode.ScaleX or DragMode.ScaleY => "Resize", _ => "Move" };
            _session.BeginBatch($"{verb} {t.Title}", ChangeSource.Viewport);
        }
        // Something else changed the scene (undo, a shortcut): this drag is over.
        if (!_session.InBatch || !t.IsValid(_session.Scene)) { EndDrag(); return; }
        var center = ToScreen(new Vector2(t.Pivot.X, t.Pivot.Y));
        Avalonia.Vector from = _dragStartScreen - center, to = pos - center;
        Action step;
        switch (_drag)
        {
            case DragMode.Rotate:
                var angle = (float)((Math.Atan2(from.Y, from.X) - Math.Atan2(to.Y, to.X)) * 180 / Math.PI); // the screen's Y points down
                step = () => t.Rotate(Vector3.UnitZ, angle, snap);
                break;
            case DragMode.Scale:
                var grow = (float)(1 + (to.X - from.X - (to.Y - from.Y)) / 100);
                step = () => t.Scale(grow, -1, flat: true, snap);
                break;
            case DragMode.ScaleX or DragMode.ScaleY:
                var x = _drag == DragMode.ScaleX;
                var factor = (float)(Avalonia.Vector.Dot(to, _scaleAxis) / Avalonia.Vector.Dot(from, _scaleAxis));
                step = () => t.Scale(factor, x ? 0 : 1, flat: true, snap);
                break;
            default:
                var delta = new Vector3(ToWorld(pos) - ToWorld(_dragStartScreen), 0);
                if (_drag == DragMode.MoveX) delta.Y = 0;
                if (_drag == DragMode.MoveY) delta.X = 0;
                step = () => t.Move(delta, snap);
                break;
        }
        _session.ApplyInBatch(step);
        _readout = _session.SelectionRoots() is not [{ Transform: { } one }] ? null : _drag switch
        {
            DragMode.Rotate => $"{one.Rotation.Z.ToString("0.#", CultureInfo.InvariantCulture)}°",
            DragMode.Scale or DragMode.ScaleX or DragMode.ScaleY => string.Create(CultureInfo.InvariantCulture, $"{one.Scale.X:0.##} x {one.Scale.Y:0.##}"),
            _ => null,
        };
    }

    /// <summary>Selects everything the box touches, in addition to what was selected before.</summary>
    private void DragBox(AvPoint pos)
    {
        _boxEnd = pos;
        if (!_moved && Distance(pos, _dragStartScreen) < 3) return;
        _moved = true;
        var a = ToWorld(_dragStartScreen); var b = ToWorld(pos);
        _session!.Select(_boxBase.Where(o => o.Scene == _session.Scene).Concat(ObjectsIn(Vector2.Min(a, b), Vector2.Max(a, b))));
        InvalidateVisual();
    }

    private IEnumerable<GameObject> ObjectsIn(Vector2 min, Vector2 max)
    {
        var scene = _session!.Scene;
        BuildQueue(scene);
        var drawn = new HashSet<GameObject>();
        var inside = new HashSet<GameObject>();
        foreach (var d in _queue.Sprites)
        {
            if (d.Owner is null || d.Batched) continue;
            if (drawn.Add(d.Owner) && GlyphPainter.BoundsOf(_queue, d.Owner) is { } text
                && text.Min.X <= max.X && text.Max.X >= min.X && text.Min.Y <= max.Y && text.Max.Y >= min.Y) inside.Add(d.Owner);
            if (!inside.Contains(d.Owner) && d.TextureId != BuiltInFont.TextureId && Touches([d.C0, d.C1, d.C2, d.C3], min, max)) inside.Add(d.Owner);
        }
        foreach (var o in scene.Objects)
        {
            if (drawn.Contains(o) || !scene.IsActiveInHierarchy(o)) continue;
            var p = ShownMatrix(scene, o).Translation;
            if (p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y) inside.Add(o);
        }
        return scene.Objects.Where(inside.Contains).ToList();
    }

    /// <summary>Whether a four-sided shape and an upright box overlap: they don't if a line along one of their sides separates them.</summary>
    public static bool Touches(Vector2[] quad, Vector2 min, Vector2 max)
    {
        Vector2[] box = [min, new(max.X, min.Y), max, new(min.X, max.Y)];
        foreach (var axis in new[] { Vector2.UnitX, Vector2.UnitY, Side(0), Side(1), Side(2), Side(3) })
        {
            if (axis.LengthSquared() < 1e-12f) continue;
            if (quad.Max(p => Vector2.Dot(p, axis)) < box.Min(p => Vector2.Dot(p, axis)) || quad.Min(p => Vector2.Dot(p, axis)) > box.Max(p => Vector2.Dot(p, axis))) return false;
        }
        return true;
        Vector2 Side(int i) { var s = quad[(i + 1) % 4] - quad[i]; return new Vector2(-s.Y, s.X); }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session is null) return;
        var pos = e.GetPosition(this);
        if (CanPaint && SelectedTilemap is { } hoverMap)
        {
            (int, int)? cell = hoverMap.WorldToCell(_session.Scene, ToWorld(pos));
            if (cell != _hoverCell) { _hoverCell = cell; InvalidateVisual(); }
        }
        if (_drag == DragMode.None)
        {
            var hover = HandleAt(pos);
            bool corner = HoverCorner(pos);
            if (hover != _hover || corner) { _hover = hover; InvalidateVisual(); }
            return;
        }
        if (_drag == DragMode.Corner) { DragCorner(pos, e.KeyModifiers.HasFlag(KeyModifiers.Control)); return; }
        if (_drag == DragMode.Pan)
        {
            var delta = pos - _dragStartScreen;
            _viewCenter -= new Vector2((float)(delta.X / _pixelsPerUnit), (float)(-delta.Y / _pixelsPerUnit));
            _dragStartScreen = pos;
            InvalidateVisual();
            return;
        }
        if (_drag is DragMode.Paint or DragMode.Erase) { PaintTo(pos); return; }
        if (_drag == DragMode.Box) { DragBox(pos); return; }
        DragTransform(pos, e.KeyModifiers.HasFlag(KeyModifiers.Control));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var clicked = _moved || _drag == DragMode.None ? null : _clicked;
        EndDrag();
        if (clicked is { } c && _session is not null && _session.IsSelected(c.Object))
        {
            if (c.Toggle) _session.ToggleSelected(c.Object); else _session.Select(c.Object);
        }
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// Capture can be lost mid-drag (Alt+Tab, a dialog opening) without a release event. End the stroke or drag then too,
    /// otherwise plain mouse moves would keep painting or moving the object.
    /// </summary>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    private void EndDrag()
    {
        var wasStroke = _drag is DragMode.Paint or DragMode.Erase;
        if (_drag == DragMode.Corner)
        {
            _corner = -1;
            _cornerPolygon = null;
            _session?.EndBatch(); // the whole corner drag is one undo step
        }
        var wasTransform = _transform is not null && _moved;
        _drag = DragMode.None;
        _lastCell = null;
        _transform = null;
        _clicked = null;
        _readout = null;
        _moved = false;
        if (wasTransform) _session?.EndBatch(); // the whole drag is one undo step
        InvalidateVisual();
        if (!wasStroke) return;
        _session?.EndBatch(); // pushes the stroke as one undo step
        // The inspector skips rebuilding during a stroke; refresh it once now.
        _session?.NotifyChanged(ChangeSource.Viewport);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hoverCell is not null && _drag == DragMode.None) { _hoverCell = null; InvalidateVisual(); }
    }

    /// <summary>
    /// Paints (or erases) every cell on the line from the previous stroke position to <paramref name="screen"/>, so a
    /// fast drag leaves no gaps. All edits of one stroke share a coalesce key and therefore form one undo step.
    /// </summary>
    private void PaintTo(AvPoint screen)
    {
        if (_session is null || SelectedTilemap is not { } map) return;
        var erase = _drag == DragMode.Erase;
        var cell = map.WorldToCell(_session.Scene, ToWorld(screen));
        var from = _lastCell ?? cell;
        _lastCell = cell;
        _hoverCell = cell;
        _strokeCells.Clear();
        _paintHint = null;

        int x0 = from.Column, y0 = from.Row, x1 = cell.Column, y1 = cell.Row;
        long dx = Math.Abs((long)x1 - x0), dy = Math.Abs((long)y1 - y0);
        if (dx + dy > 4096) { x0 = x1; y0 = y1; dx = dy = 0; } // absurd jump: only the end cell
        int sx = x0 < x1 ? 1 : -1, sy = y0 < y1 ? 1 : -1;
        long err = dx - dy;
        while (true)
        {
            ConsiderCell(map, x0, y0, erase);
            if (x0 == x1 && y0 == y1) break;
            long e2 = 2 * err;
            if (e2 > -dy) { err -= dy; x0 += sx; }
            if (e2 < dx) { err += dx; y0 += sy; }
        }
        if (_strokeCells.Count == 0) { InvalidateVisual(); return; }

        int value = erase ? -1 : _paintTile;
        _session.ApplyInBatch(() =>
        {
            foreach (var (c, r) in _strokeCells) map.SetTile(c, r, value);
        });
    }

    /// <summary>Queues a cell for the current paint step if painting/erasing it would change the map.</summary>
    private void ConsiderCell(Tilemap map, int column, int row, bool erase)
    {
        if (erase)
        {
            if (map.InBounds(column, row) && map.GetTile(column, row) != -1) _strokeCells.Add((column, row));
            return;
        }
        if (column < 0 || row < 0)
        {
            _paintHint = "Tiles cannot be painted left of or above the map's top-left corner. Move the Tilemap object, then paint.";
            return;
        }
        int cols = Math.Max(map.Columns, 1), rows = map.Rows;
        if (column >= cols + MaxGrowPerStep || row >= rows + MaxGrowPerStep
            || Math.Max(column + 1, cols) > Tilemap.MaxColumns
            || (long)Math.Max(column + 1, cols) * Math.Max(row + 1, rows) > Tilemap.MaxCells)
        {
            _paintHint = $"Too far outside the map: one step can grow it by at most {MaxGrowPerStep} cells (limit {Tilemap.MaxColumns} columns, {Tilemap.MaxCells} cells).";
            return;
        }
        if (map.GetTile(column, row) != _paintTile) _strokeCells.Add((column, row));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        var before = ToWorld(pos);
        _pixelsPerUnit = Math.Clamp(_pixelsPerUnit * Math.Pow(1.15, e.Delta.Y), 2, 2000);
        var after = ToWorld(pos);
        _viewCenter += before - after; // zoom around the cursor
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Space) { _spaceDown = true; e.Handled = true; }
        else if (e.Key == Key.F) { FrameSelection(); e.Handled = true; }
        else if (e.Key == Key.Home) { ResetView(); e.Handled = true; }
        else if (e.Key == Key.Escape && _drag == DragMode.Box) { var before = _boxBase; EndDrag(); _session?.Select(before); e.Handled = true; }
        else if (e.Key == Key.Escape && _transform is not null) { _session?.CancelBatch(); EndDrag(); e.Handled = true; }
        else if (e.Key == Key.Escape && _drag == DragMode.Corner) { _session?.CancelBatch(); EndDrag(); e.Handled = true; }
        else if (e.Key == Key.Escape && _paintMode && _drag == DragMode.None) { PaintMode = false; e.Handled = true; }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) _spaceDown = false;
    }

    /// <summary>Topmost object under a world point: sprites in reverse draw order, then sprite-less markers.</summary>
    private GameObject? HitTest(Vector2 world)
    {
        if (_session is null) return null;
        var scene = _session.Scene;
        BuildQueue(scene);
        Span<Vector2> c = stackalloc Vector2[4];
        var drawn = new HashSet<GameObject>();
        for (int i = _queue.Sprites.Count - 1; i >= 0; i--)
        {
            var d = _queue.Sprites[i];
            if (d.Owner is null || d.Batched) continue; // particles come and go; the object's dot is what you click
            // The whole area of a text can be clicked, not only its letters.
            if (drawn.Add(d.Owner) && GlyphPainter.BoundsOf(_queue, d.Owner) is { } text
                && world.X >= text.Min.X && world.X <= text.Max.X && world.Y >= text.Min.Y && world.Y <= text.Max.Y) return d.Owner;
            c[0] = d.C0; c[1] = d.C1; c[2] = d.C2; c[3] = d.C3;
            if (InQuad(world, c)) return d.Owner;
        }
        var r = 8 / _pixelsPerUnit;
        foreach (var o in scene.Objects)
        {
            if (!scene.IsActiveInHierarchy(o) || drawn.Contains(o)) continue;
            var wm = ShownMatrix(scene, o);
            if (Vector2.Distance(new Vector2(wm.M41, wm.M42), world) <= r) return o;
        }
        return null;
    }

    private static bool InQuad(Vector2 p, ReadOnlySpan<Vector2> q)
    {
        bool? sign = null;
        for (int i = 0; i < 4; i++)
        {
            var a = q[i]; var b = q[(i + 1) % 4];
            var cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (Math.Abs(cross) < 1e-9) continue;
            var s = cross > 0;
            if (sign is null) sign = s;
            else if (sign != s) return false;
        }
        return true;
    }
}
