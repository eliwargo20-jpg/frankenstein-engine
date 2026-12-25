using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Rendering2D;

// Text, rounded boxes, speech bubbles, and content fixed to the screen.
public sealed partial class RenderQueue2D
{
    /// <summary>Height of the screen in screen units, whatever its size in pixels. The origin is the middle.</summary>
    public const float ScreenHeight = 10;

    private Matrix4x4 _screenToWorld = Matrix4x4.Identity;

    /// <summary>Width / height of the screen. Set before <see cref="Build"/>.</summary>
    public float Aspect { get; set; } = 16f / 9f;
    /// <summary>For the editor: places screen content inside the main camera's frame in the world, where the game will show it.</summary>
    public bool ScreenInWorld { get; set; }
    /// <summary>For 3D scenes: the camera's view-projection. World text and speech bubbles become labels on the screen.</summary>
    public Matrix4x4? Projection3D { get; set; }

    /// <summary>Projection that shows the whole screen in screen units.</summary>
    public static Matrix4x4 ScreenProjection(float aspect) =>
        Matrix4x4.CreateOrthographicOffCenter(-ScreenHeight / 2 * aspect, ScreenHeight / 2 * aspect, -ScreenHeight / 2, ScreenHeight / 2, -1000, 1000);

    private void PrepareScreen(Scene scene)
    {
        _screenToWorld = Matrix4x4.Identity;
        if (!ScreenInWorld || CameraMath.FindMainCamera(scene) is not { GameObject: { } owner } camera) return;
        if (!Matrix4x4.Invert(CameraMath.View(scene, owner), out var cameraToWorld)) return;
        float unit = camera.Projection == CameraProjection.Orthographic ? camera.OrthographicSize * 2 / ScreenHeight : 1;
        _screenToWorld = Matrix4x4.CreateScale(unit) * cameraToWorld;
    }

    /// <summary>Transform of a point of the screen: (0,0) = bottom-left … (1,1) = top-right.</summary>
    public Matrix4x4 ScreenPlacement(Vector2 at)
    {
        var m = Matrix4x4.CreateTranslation((at.X - 0.5f) * ScreenHeight * Aspect, (at.Y - 0.5f) * ScreenHeight, 0);
        return ScreenInWorld ? m * _screenToWorld : m;
    }

    /// <summary>Where world content with this matrix is drawn, or null when it is behind the 3D camera.</summary>
    internal Matrix4x4? WorldPlacement(Matrix4x4 world)
    {
        if (Projection3D is not { } projection) return world;
        var p = Vector4.Transform(new Vector4(world.Translation, 1), projection);
        if (p.W <= 1e-4f) return null;
        var scale = new Vector3(world.M11, world.M12, world.M13).Length();
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(p.X / p.W * ScreenHeight / 2 * Aspect, p.Y / p.W * ScreenHeight / 2, 0);
    }

    private void AddGlyph(Matrix4x4 m, Vector2 min, Vector2 size, PixelRect source, Color color, int layer, int order, GameObject? owner, bool screen, string texture = BuiltInFont.Texture)
    {
        Vector2 P(float x, float y) => new(x * m.M11 + y * m.M21 + m.M41, x * m.M12 + y * m.M22 + m.M42);
        var max = min + size;
        if (Projection3D is not null && !screen)
        {
            screen = true;
            layer = Math.Clamp(layer, -1000, 1000) - 1_000_000; // labels of 3D objects stay below texts fixed to the screen
        }
        Add(new SpriteDraw
        {
            TextureId = texture, Frame = -1, Source = source, Color = color, Layer = layer, Order = order, Owner = owner, Screen = screen,
            C0 = P(min.X, min.Y), C1 = P(max.X, min.Y), C2 = P(max.X, max.Y), C3 = P(min.X, max.Y),
        });
    }

    private UI.UiLayout? _ui;

    /// <summary>Where the screen elements of the scene being drawn are.</summary>
    public UI.UiLayout Ui(Scene scene) => _ui ??= UI.UiLayout.Compute(scene, Aspect);

    /// <summary>Adds laid-out text. <paramref name="pivot"/> is the point of the text block that lands on the matrix origin. Draws only the first <paramref name="count"/> letters.</summary>
    public void AddText(TextLayout layout, Matrix4x4 at, Vector2 pivot, Color color, int layer, int order, GameObject? owner, bool screen = false, int count = int.MaxValue)
    {
        if (color.A <= 0) return;
        var topLeft = new Vector2(-pivot.X * layout.Size.X, (1 - pivot.Y) * layout.Size.Y);
        for (int i = 0; i < layout.Glyphs.Count && i < count; i++)
            if (layout.Glyphs[i] is var g) AddGlyph(at, topLeft + g.Min, g.Size, g.Source, color, layer, order, owner, screen, g.Texture);
    }

    /// <summary>Adds a filled box with rounded corners, made of nine pieces of the atlas' circle.</summary>
    public void AddPanel(Matrix4x4 at, Vector2 min, Vector2 size, float radius, Color color, int layer, int order, GameObject? owner, bool screen = false)
    {
        if (color.A <= 0 || !(size.X > 0) || !(size.Y > 0)) return;
        var font = BuiltInFont.Default;
        var disc = font.DiscGlyph.Source;
        int half = disc.Width / 2;
        radius = Math.Clamp(radius, 0, Math.Min(size.X, size.Y) / 2);
        float soft = radius * (half / font.DiscRadius - 1); // the soft edge reaches a little past the box
        Span<float> xs = [min.X - soft, min.X + radius, min.X + size.X - radius, min.X + size.X + soft];
        Span<float> ys = [min.Y + size.Y + soft, min.Y + size.Y - radius, min.Y + radius, min.Y - soft];
        Span<(int Start, int Length)> cut = [(0, half), (half, 1), (half, half)];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
            {
                var piece = new Vector2(xs[c + 1] - xs[c], ys[r] - ys[r + 1]);
                if (piece.X <= 0 || piece.Y <= 0) continue;
                var source = new PixelRect(disc.X + cut[c].Start, disc.Y + cut[r].Start, cut[c].Length, cut[r].Length);
                AddGlyph(at, new Vector2(xs[c], ys[r + 1]), piece, source, color, layer, order, owner, screen);
            }
    }

    private static readonly Color BubbleFill = Color.FromBytes(0xF4, 0xF7, 0xFA), BubbleText = Color.FromBytes(0x10, 0x17, 0x22);

    /// <summary>Adds a speech bubble whose tail points at a world position. It has the same size on screen at any zoom and stays inside the view.</summary>
    internal void AddBubble(string text, Vector3 above, Scene scene, bool thinking = false)
    {
        if (WorldPlacement(Matrix4x4.CreateTranslation(above)) is not { } placed) return;
        bool flat = Projection3D is null;
        var camera = flat ? CameraMath.FindMainCamera(scene) : null;
        float unit = camera is { Projection: CameraProjection.Orthographic } ? camera.OrthographicSize * 2 / ScreenHeight : 1;
        var view = camera?.GameObject is { } o ? scene.GetWorldMatrix(o).Translation : Vector3.Zero;

        var layout = TextLayout.Create(text, 0.38f * unit, 5.5f * unit, 0.5f);
        var box = layout.Size + new Vector2(0.6f, 0.4f) * unit;
        var tip = new Vector2(placed.M41, placed.M42);
        var center = tip + new Vector2(0, 0.22f * unit + box.Y / 2);
        var room = new Vector2(Aspect, 1) * (ScreenHeight / 2 * unit) - box / 2 - new Vector2(0.1f * unit);
        if (room.X > 0) center.X = Math.Clamp(center.X, view.X - room.X, view.X + room.X);
        if (room.Y > 0) center.Y = Math.Clamp(center.Y, view.Y - room.Y, view.Y + room.Y);

        const int layer = int.MaxValue;
        var at = Matrix4x4.CreateTranslation(center.X, center.Y, 0);
        var middle = new Vector2(0.5f, 0.5f);
        AddPanel(at, -box / 2, box, 0.25f * unit, BubbleFill, layer, 0, null);
        if (thinking)
        {
            // Two small dots towards the object instead of a tail.
            float bottom = center.Y - box.Y / 2, from = Math.Clamp(tip.X, center.X - box.X / 2 + 0.3f * unit, center.X + box.X / 2 - 0.3f * unit);
            foreach (var (down, radius) in new[] { (0.03f, 0.11f), (0.2f, 0.06f) })
                AddPanel(Matrix4x4.CreateTranslation(from, bottom - down * unit, 0), new Vector2(-radius * unit), new Vector2(2 * radius * unit), radius * unit, BubbleFill, layer, 0, null);
        }
        else if (Math.Abs(tip.X - center.X) < box.X / 2 - 0.3f * unit && center.Y - box.Y / 2 > tip.Y)
            AddText(TextLayout.Create("▼", 0.42f * unit), Matrix4x4.CreateTranslation(tip.X, center.Y - box.Y / 2 - 0.02f * unit, 0), middle, BubbleFill, layer, 0, null);
        AddText(layout, at, middle, BubbleText, layer, 1, null);
    }
}
