using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;

namespace Tessera.EntityComponentSystem;

/// <summary>Position, rotation and scale relative to the parent object. Every object has exactly one.</summary>
[ComponentInfo("Transform", Category = "Core", Required = true,
    Description = "Position, rotation (Euler degrees) and scale relative to the parent object. Every object has exactly one. For 2D, use x/y for position and z for rotation.")]
public sealed class Transform : Component
{
    [Property("Local position in world units. 2D uses x (right) and y (up); z is depth for 3D.")]
    public Vector3 Position { get => _position; set { _position = value; Tell(); } }

    [Property("Local rotation as Euler angles in degrees (x, y, z). 2D rotation uses z (counter-clockwise).")]
    public Vector3 Rotation { get => _rotation; set { _rotation = value; Tell(); } }

    [Property("Local scale. 1 = original size.")]
    public Vector3 Scale { get => _scale; set { _scale = value; Tell(); } }

    private Vector3 _position, _rotation, _scale = Vector3.One;

    /// <summary>Wants to know, once, when this changes (see <see cref="SceneManagement.NearbySearch"/>). Mostly nobody does.</summary>
    internal SceneManagement.NearbySearch? Watcher;

    private void Tell()
    {
        if (Watcher is not { } watcher) return;
        Watcher = null;
        if (GameObject is { } o) watcher.Moved(o);
    }

    /// <summary>Local transform matrix (scale, then rotation Z·Y·X order, then translation). Row-vector convention.</summary>
    public Matrix4x4 LocalMatrix
    {
        get
        {
            if (Rotation == Vector3.Zero) // most objects: nothing to turn
            {
                var plain = Matrix4x4.CreateScale(Scale);
                plain.Translation = Position;
                return plain;
            }
            const float d2r = MathF.PI / 180f;
            var r = Matrix4x4.CreateRotationX(Rotation.X * d2r)
                    * Matrix4x4.CreateRotationY(Rotation.Y * d2r)
                    * Matrix4x4.CreateRotationZ(Rotation.Z * d2r);
            return Matrix4x4.CreateScale(Scale) * r * Matrix4x4.CreateTranslation(Position);
        }
    }
}

/// <summary>Draws a 2D sprite (textured or solid-colored quad).</summary>
[ComponentInfo("SpriteRenderer", Category = "2D",
    Description = "Draws a 2D sprite. With no sprite asset it draws a solid rectangle in 'color'. Drawn in order of layer, then order. For sprite sheets, 'frame' selects a cell.")]
public sealed class SpriteRenderer : Component, Rendering2D.ISpriteSource2D
{
    [Property("Texture asset id. Null draws a solid rectangle.", AssetType = AssetType.Texture)]
    public AssetRef Sprite { get; set; }

    [Property("Sprite-sheet frame index (row-major from top-left; needs 'slice' in the texture's .meta). -1 = whole texture.", Min = -1)]
    public int Frame { get; set; } = -1;

    [Property("Tint color multiplied with the texture.")]
    public Color Color { get; set; } = Color.White;

    [Property("Size of the quad in world units before the transform's scale.")]
    public Vector2 Size { get; set; } = Vector2.One;

    [Property("Pivot within the quad: (0,0) bottom-left, (0.5,0.5) center, (1,1) top-right.")]
    public Vector2 Pivot { get; set; } = new(0.5f, 0.5f);

    [Property("Sorting layer. Higher layers draw on top.")]
    public int Layer { get; set; }

    [Property("Order within the layer. Higher draws on top.")]
    public int Order { get; set; }

    [Property("Mirror horizontally.")]
    public bool FlipX { get; set; }

    [Property("Mirror vertically.")]
    public bool FlipY { get; set; }

    [Property("Whether the sprite is drawn.")]
    public bool Visible { get; set; } = true;

    /// <summary>Graphic effects while the game runs (color, whirl, ghost, …). Not saved with the scene.</summary>
    public Rendering2D.SpriteEffects Effects { get; set; } = Rendering2D.SpriteEffects.None;

    /// <inheritdoc />
    public void CollectSprites(SceneManagement.Scene scene, GameObject owner, Rendering2D.RenderQueue2D queue)
    {
        if (!Visible) return;
        var color = Effects.Ghost == 0 ? Color : Color with { A = Color.A * Effects.Opacity };
        queue.AddQuad(scene.GetWorldMatrix(owner), Size, Pivot, Sprite.Id, Frame, color, Layer, Order, owner, FlipX, FlipY, effects: Effects.ChangesPicture ? Effects : null);
    }
}

/// <summary>Camera projection mode.</summary>
public enum CameraProjection { Orthographic, Perspective }

/// <summary>Defines what part of the world is rendered.</summary>
[ComponentInfo("Camera", Category = "Rendering",
    Description = "Renders the scene. The camera with primary=true is used by the game window. Orthographic for 2D, perspective for 3D (Phase 5).")]
public sealed class Camera : Component
{
    [Property("Orthographic (2D) or Perspective (3D).")]
    public CameraProjection Projection { get; set; } = CameraProjection.Orthographic;

    [Property("Half of the visible height in world units (orthographic only).", Min = 0.01)]
    public float OrthographicSize { get; set; } = 5f;

    [Property("Vertical field of view in degrees (perspective only).", Min = 1, Max = 179)]
    public float FieldOfView { get; set; } = 60f;

    [Property("Near clip plane distance.", Min = 0.0001)]
    public float NearClip { get; set; } = 0.1f;

    [Property("Far clip plane distance.", Min = 0.001)]
    public float FarClip { get; set; } = 1000f;

    [Property("Color the screen is cleared to.")]
    public Color BackgroundColor { get; set; } = Color.FromBytes(0x1E, 0x24, 0x30);

    [Property("The game window renders through the first active primary camera.")]
    public bool Primary { get; set; } = true;

    private float _shake;
    private double _shakeUntil, _shakeSeconds;

    /// <summary>Shakes the picture. It gets weaker until the time is over. A weaker shake doesn't end a stronger one.</summary>
    public void Shake(float strength, float seconds)
    {
        if (Game is not { } game || !(strength > 0) || !(seconds > 0) || !float.IsFinite(strength + seconds)) return;
        double now = game.Time.Time;
        double left = now < _shakeUntil ? _shake * (_shakeUntil - now) / _shakeSeconds : 0;
        if (left > strength) return;
        (_shake, _shakeSeconds, _shakeUntil) = (strength, seconds, now + seconds);
    }

    /// <summary>The object this camera looks out of. The game doesn't draw it for this camera, only its shadow.</summary>
    public GameObject? Inside { get; internal set; }

    /// <summary>How far the picture is moved by shaking right now, in world units.</summary>
    public Vector2 ShakeOffset
    {
        get
        {
            if (_shakeUntil <= 0 || Game is not { } game || game.Time.TimeScale == 0 || game.Time.Time >= _shakeUntil) return Vector2.Zero;
            double t = game.Time.Time, now = _shake * (_shakeUntil - t) / _shakeSeconds;
            return new Vector2((float)(now * Math.Sin(t * 91)), (float)(now * Math.Sin(t * 73 + 1.3)));
        }
    }
}
