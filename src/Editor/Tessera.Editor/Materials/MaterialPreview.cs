using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.Core;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Color = Tessera.Core.Color;
using Vector = Avalonia.Vector;

namespace Tessera.Editor.Materials;

/// <summary>Shows a material on a ball or a box, lit like a new 3D scene. Dragging turns it.</summary>
internal sealed class MaterialPreview : Control
{
    // Light is calculated at the corners, so highlights need many of them.
    private static readonly Lazy<Mesh> Ball = new(() => MeshPrimitives.Sphere(128, 64));
    private static readonly Lazy<Mesh> SmallBall = new(() => MeshPrimitives.Sphere(48, 24));
    private static readonly Lazy<Mesh> Box = new(() => Finer(MeshPrimitives.Cube(), 16));

    private readonly AssetDatabase _assets;
    private readonly SurfacePictures _pictures;
    private readonly SoftwareRenderer3D _renderer = new();
    private Material _material = new();
    private WriteableBitmap? _bitmap;
    private bool _box;
    private float _yaw = 30, _pitch = -20;
    private Point? _last;

    public MaterialPreview(AssetDatabase assets, SurfacePictures pictures)
    {
        (_assets, _pictures) = (assets, pictures);
        Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, "Drag to turn it");
    }

    public bool OnBox { get => _box; set { _box = value; Redraw(); } }
    public (float Yaw, float Pitch) Turned => (_yaw, _pitch);

    public void Show(Material material)
    {
        _material = material;
        Redraw();
    }

    private void Redraw()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        int size = (int)Math.Min(Bounds.Width, Bounds.Height);
        if (size < 8) return;
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // so that dragging works everywhere
        int pixels = Math.Min(size * 2, 900); // drawn larger and scaled down, for smooth edges
        if (_bitmap is null || _bitmap.PixelSize.Width != pixels)
        {
            _bitmap?.Dispose();
            _bitmap = Draw(_renderer, _material, _box ? Box.Value : Ball.Value, pixels, _yaw, _pitch, id => _pictures.Get(_assets, id));
        }
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            ctx.DrawImage(_bitmap, new Rect(0, 0, pixels, pixels), new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size));
    }

    /// <summary>A small picture of a material on a ball, for lists. Can be made beside the interface.</summary>
    public static WriteableBitmap Thumbnail(Material material, int size, AssetDatabase assets)
    {
        var pictures = new SurfacePictures();
        return Draw(new SoftwareRenderer3D(), material, SmallBall.Value, size, 30, -20, id => pictures.Get(assets, id));
    }

    private static WriteableBitmap Draw(SoftwareRenderer3D renderer, Material material, Mesh mesh, int size, float yaw, float pitch, Func<string, SurfacePicture?> pictures)
    {
        var scene = new Scene("Preview") { Dimension = SceneDimension.ThreeD };
        var thing = scene.CreateObject("Thing");
        thing.Transform!.Rotation = new Vector3(0, yaw, 0);
        thing.AddComponent(new MeshRenderer { Material = new AssetRef(material.Id) });
        var sun = scene.CreateObject("Sun");
        sun.Transform!.Rotation = new Vector3(-50, -30, 0);
        sun.AddComponent(new Light { LightType = LightType.Directional });
        scene.CreateObject("Sky").AddComponent(new Light { LightType = LightType.Ambient, Intensity = 0.5f });
        var materials = new MaterialLibrary();
        materials.Add(material);
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), materials);
        queue.Draws[0] = queue.Draws[0] with { Mesh = mesh, Part = mesh.SubMeshes[0] };

        renderer.Resize(size, size);
        renderer.Pictures = pictures;
        float tilt = pitch * MathF.PI / 180;
        var eye = new Vector3(0, -MathF.Sin(tilt), MathF.Cos(tilt)) * (mesh == (Box.IsValueCreated ? Box.Value : null) ? 3.5f : 2.6f); // the corners of a box reach further out
        var background = Tokens.BackgroundColor; // not the brush, which belongs to the thread of the interface
        renderer.Render(queue, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 6, 1, 0.1f, 10), eye,
            Color.FromBytes(background.R, background.G, background.B));
        var bitmap = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var fb = bitmap.Lock();
        var from = (int[])(object)renderer.Pixels; // the CLR allows this cast, because uint and int have the same layout
        for (int y = 0; y < size; y++) Marshal.Copy(from, y * size, fb.Address + y * fb.RowBytes, size);
        return bitmap;
    }

    /// <summary>The same shape with every square cut into smaller ones.</summary>
    private static Mesh Finer(Mesh mesh, int by)
    {
        List<Vector3> p = [], n = [];
        List<Vector2> uv = [];
        List<int> index = [];
        for (int face = 0; face < mesh.Positions.Length; face += 4)
        {
            int start = p.Count;
            for (int y = 0; y <= by; y++)
                for (int x = 0; x <= by; x++)
                {
                    float fx = x / (float)by, fy = y / (float)by;
                    p.Add(Vector3.Lerp(Vector3.Lerp(mesh.Positions[face], mesh.Positions[face + 1], fx), Vector3.Lerp(mesh.Positions[face + 3], mesh.Positions[face + 2], fx), fy));
                    uv.Add(Vector2.Lerp(Vector2.Lerp(mesh.UVs[face], mesh.UVs[face + 1], fx), Vector2.Lerp(mesh.UVs[face + 3], mesh.UVs[face + 2], fx), fy));
                    n.Add(mesh.Normals[face]);
                }
            for (int y = 0; y < by; y++)
                for (int x = 0; x < by; x++)
                {
                    int a = start + y * (by + 1) + x, up = a + by + 1;
                    index.AddRange([a, a + 1, up + 1, a, up + 1, up]);
                }
        }
        return new Mesh(mesh.Name, [.. p], [.. n], [.. uv], [.. index]);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _last = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_last is not { } last) return;
        var at = e.GetPosition(this);
        _yaw = (_yaw + (float)(at.X - last.X) * 0.7f) % 360;
        _pitch = Math.Clamp(_pitch - (float)(at.Y - last.Y) * 0.7f, -85, 85);
        _last = at;
        Redraw();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) { base.OnPointerReleased(e); _last = null; }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _last = null; }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
