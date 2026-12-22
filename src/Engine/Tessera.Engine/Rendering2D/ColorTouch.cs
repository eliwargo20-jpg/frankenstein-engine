using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Tilemaps;

namespace Tessera.Rendering2D;

/// <summary>The pixels of an image, 4 bytes (red, green, blue, opacity) each, top row first.</summary>
public sealed record ImagePixels(int Width, int Height, byte[] Rgba);

/// <summary>Reads images for game logic. The runtime registers one with the game's services.</summary>
public interface IImagePixels
{
    /// <summary>The pixels of a texture asset, or null when it can't be read.</summary>
    ImagePixels? Get(string assetId);
}

/// <summary>
/// Answers "touching color?": looks at points all over a sprite, where its picture isn't see-through, and compares what
/// the other sprites, the tilemaps and the camera's background show there.
/// </summary>
public sealed class ColorTouch : SceneManagement.ISceneService
{
    /// <summary>Points looked at per side of the sprite, at most. A small picture uses one point per pixel.</summary>
    public const int MaxPoints = 48;
    private const float Tolerance = 13 / 255f;

    private readonly RenderQueue2D _mine = new(), _others = new();
    private readonly List<Quad> _quads = new();

    internal static ColorTouch For(GameServices game)
    {
        if (game.Get<ColorTouch>() is { } t) return t;
        game.Register(t = new ColorTouch());
        return t;
    }

    public bool IsTouching(GameServices game, Scene scene, GameObject self, Color color)
    {
        _mine.Clear();
        self.GetComponent<SpriteRenderer>()?.CollectSprites(scene, self, _mine);
        if (_mine.Sprites.Count == 0) return false;
        var me = new Quad(_mine.Sprites[0], game);
        if (!me.Valid) return false;

        _others.Clear();
        _others.Assets = game.Assets;
        _others.View = new Vector4(me.Min, me.Max.X, me.Max.Y);
        foreach (var o in scene.Objects)
        {
            if (o == self || !scene.IsActiveInHierarchy(o)) continue;
            foreach (var c in o.Components)
                if (c is SpriteRenderer or Tilemap) ((ISpriteSource2D)c).CollectSprites(scene, o, _others);
        }
        _others.Sort();
        _quads.Clear();
        for (int i = _others.Sprites.Count - 1; i >= 0; i--) // from the front to the back
        {
            var q = new Quad(_others.Sprites[i], game);
            if (q.Valid && q.Min.X < me.Max.X && q.Max.X > me.Min.X && q.Min.Y < me.Max.Y && q.Max.Y > me.Min.Y) _quads.Add(q);
        }
        var background = CameraMath.FindMainCamera(scene)?.BackgroundColor ?? Color.Black;

        int across = Points(me.Pixels.X), down = Points(me.Pixels.Y);
        for (int y = 0; y < down; y++)
            for (int x = 0; x < across; x++)
            {
                float u = (x + 0.5f) / across, v = (y + 0.5f) / down;
                if (me.Texel(u, v).A < 0.05f) continue;
                if (Same(Behind(me.At(u, v), background), color)) return true;
            }
        return false;

        static int Points(int pixels) => pixels <= 1 ? 24 : Math.Min(pixels, MaxPoints);
    }

    private Color Behind(Vector2 p, Color background)
    {
        float r = 0, g = 0, b = 0, left = 1;
        foreach (var q in _quads)
        {
            if (!q.Contains(p, out var u, out var v)) continue;
            var c = q.Shown(u, v);
            r += c.R * c.A * left;
            g += c.G * c.A * left;
            b += c.B * c.A * left;
            left *= 1 - c.A;
            if (left < 0.01f) return new Color(r, g, b, 1);
        }
        return new Color(r + background.R * left, g + background.G * left, b + background.B * left, 1);
    }

    private static bool Same(Color a, Color b) =>
        MathF.Abs(a.R - b.R) <= Tolerance && MathF.Abs(a.G - b.G) <= Tolerance && MathF.Abs(a.B - b.B) <= Tolerance;

    /// <summary>A sprite's rectangle with the way back from the world to its picture.</summary>
    private readonly struct Quad
    {
        private readonly SpriteDraw _draw;
        private readonly Vector2 _x, _y;
        private readonly float _det;
        private readonly ImagePixels? _image;
        private readonly PixelRect _source;

        public Quad(in SpriteDraw d, GameServices game)
        {
            _draw = d;
            (_x, _y) = (d.C1 - d.C0, d.C3 - d.C0);
            _det = _x.X * _y.Y - _x.Y * _y.X;
            Min = Vector2.Min(Vector2.Min(d.C0, d.C1), Vector2.Min(d.C2, d.C3));
            Max = Vector2.Max(Vector2.Max(d.C0, d.C1), Vector2.Max(d.C2, d.C3));
            _image = string.IsNullOrEmpty(d.TextureId) ? null : game.Get<IImagePixels>()?.Get(d.TextureId);
            _source = default;
            if (_image is not null)
            {
                var r = SpriteSheet.Resolve(d, game.Assets?.Get(d.TextureId)?.Meta, _image.Width, _image.Height);
                // Never read outside the image, whatever the sprite sheet settings say.
                int left = Math.Clamp(r.X, 0, _image.Width - 1), top = Math.Clamp(r.Y, 0, _image.Height - 1);
                _source = new PixelRect(left, top, Math.Clamp(r.Width, 1, _image.Width - left), Math.Clamp(r.Height, 1, _image.Height - top));
            }
        }

        public Vector2 Min { get; }
        public Vector2 Max { get; }
        public bool Valid => MathF.Abs(_det) > 1e-9f && float.IsFinite(_det);
        /// <summary>Size of the picture in pixels; 1 x 1 without a picture.</summary>
        public (int X, int Y) Pixels => _image is null ? (1, 1) : (_source.Width, _source.Height);

        public Vector2 At(float u, float v) => _draw.C0 + _x * u + _y * v;

        public bool Contains(Vector2 p, out float u, out float v)
        {
            var d = p - _draw.C0;
            u = (d.X * _y.Y - d.Y * _y.X) / _det;
            v = (_x.X * d.Y - _x.Y * d.X) / _det;
            return u >= 0 && u <= 1 && v >= 0 && v <= 1;
        }

        /// <summary>The picture's own color at a place of the quad: (0,0) = bottom-left, (1,1) = top-right.</summary>
        public Color Texel(float u, float v)
        {
            if (_image is null) return Color.White;
            if (_draw.FlipX) u = 1 - u;
            if (!_draw.FlipY) v = 1 - v; // the image's first row is its top
            int x = _source.X + Math.Min((int)(u * _source.Width), _source.Width - 1), y = _source.Y + Math.Min((int)(v * _source.Height), _source.Height - 1);
            int i = (y * _image.Width + x) * 4;
            var p = _image.Rgba;
            return Color.FromBytes(p[i], p[i + 1], p[i + 2], p[i + 3]);
        }

        /// <summary>The color as it is drawn: tinted and with the color effects.</summary>
        public Color Shown(float u, float v)
        {
            var t = Texel(u, v);
            var c = new Color(t.R * _draw.Color.R, t.G * _draw.Color.G, t.B * _draw.Color.B, Math.Clamp(t.A * _draw.Color.A, 0, 1));
            return _draw.Effects?.Apply(c) ?? c;
        }
    }
}
