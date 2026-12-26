using Silk.NET.OpenGL;
using StbImageSharp;
using Tessera.AssetManagement;
using Tessera.Debugging;

namespace Tessera.Rendering.Rendering2D;

/// <summary>A GPU texture.</summary>
public sealed unsafe class Texture2D : IDisposable
{
    private readonly GL _gl;
    private uint _handle;

    private Texture2D(GL gl, int width, int height, byte* rgba, TextureFilter filter)
    {
        _gl = gl;
        Width = width;
        Height = height;
        _handle = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _handle);
        gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, rgba);
        var f = filter == TextureFilter.Point ? (int)GLEnum.Nearest : (int)GLEnum.Linear;
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, f);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, f);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToEdge);
    }

    public int Width { get; }
    public int Height { get; }
    /// <summary>The red channel is a distance to a shape's edge (the built-in font), drawn sharp at any size.</summary>
    public bool IsDistanceField { get; private init; }

    public static Texture2D CreateSolid(GL gl, byte r, byte g, byte b, byte a)
    {
        var px = stackalloc byte[] { r, g, b, a };
        return new Texture2D(gl, 1, 1, px, TextureFilter.Point);
    }

    /// <summary>Decodes an image file (PNG, JPG, BMP, TGA) and uploads it.</summary>
    public static Texture2D FromFile(GL gl, string path, TextureFilter filter)
    {
        using var stream = File.OpenRead(path);
        var img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        fixed (byte* p = img.Data) return new Texture2D(gl, img.Width, img.Height, p, filter);
    }

    /// <summary>Uploads a picture that came with a 3D model.</summary>
    public static Texture2D FromModel(GL gl, Tessera.Rendering3D.ModelPicture picture)
    {
        var img = ImageResult.FromMemory(picture.File, ColorComponents.RedGreenBlueAlpha);
        fixed (byte* p = img.Data) return new Texture2D(gl, img.Width, img.Height, p, TextureFilter.Linear);
    }

    /// <summary>Uploads the engine's built-in font atlas.</summary>
    public static Texture2D BuiltInFont(GL gl)
    {
        using var stream = Tessera.Rendering2D.BuiltInFont.OpenAtlas();
        var img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        fixed (byte* p = img.Data) return new Texture2D(gl, img.Width, img.Height, p, TextureFilter.Linear) { IsDistanceField = true };
    }

    /// <summary>Uploads the letters that a font of the project has so far.</summary>
    public static Texture2D FromFont(GL gl, Tessera.Rendering2D.FileFont font)
    {
        var (rgba, height, version) = font.CopyRgba();
        fixed (byte* p = rgba) return new Texture2D(gl, Tessera.Rendering2D.FileFont.AtlasWidth, height, p, TextureFilter.Linear) { IsDistanceField = true, Version = version };
    }

    /// <summary>For the atlas of a font: which letters it has.</summary>
    public int Version { get; private init; }

    /// <summary>Uploads the engine's built-in particle pictures.</summary>
    public static Texture2D BuiltInParticles(GL gl)
    {
        fixed (byte* p = Tessera.Particles.ParticleShapes.Pixels)
            return new Texture2D(gl, Tessera.Particles.ParticleShapes.Width, Tessera.Particles.ParticleShapes.Height, p, TextureFilter.Linear);
    }

    public void Bind(int unit = 0)
    {
        _gl.ActiveTexture(TextureUnit.Texture0 + unit);
        _gl.BindTexture(TextureTarget.Texture2D, _handle);
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        _gl.DeleteTexture(_handle);
        _handle = 0;
    }
}

/// <summary>Decodes texture assets for game logic ("touching color?"), without the graphics card. Each image is read once.</summary>
public sealed class ImagePixelCache(AssetDatabase assets) : Tessera.Rendering2D.IImagePixels
{
    private readonly Dictionary<string, Tessera.Rendering2D.ImagePixels?> _cache = new(StringComparer.Ordinal);

    public Tessera.Rendering2D.ImagePixels? Get(string assetId)
    {
        if (_cache.TryGetValue(assetId, out var pixels)) return pixels;
        if (assets.Get(assetId) is { } entry)
            try
            {
                using var stream = File.OpenRead(entry.FullPath);
                var img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                pixels = new Tessera.Rendering2D.ImagePixels(img.Width, img.Height, img.Data);
            }
            catch (Exception ex) { Log.Error("render", $"Failed to read the pixels of '{entry.RelativePath}': {ex.Message}"); }
        return _cache[assetId] = pixels;
    }
}

/// <summary>
/// Loads textures on first use and keeps them for the lifetime of the cache (asset caching). Failed loads are logged
/// once and remembered so a broken asset does not stall every frame.
/// </summary>
public sealed class TextureCache(GL gl, AssetDatabase assets) : IDisposable
{
    private readonly Dictionary<string, Texture2D?> _cache = new(StringComparer.Ordinal);

    public int LoadedCount => _cache.Count(kv => kv.Value is not null);

    public Texture2D? Get(string? assetId)
    {
        if (string.IsNullOrEmpty(assetId)) return null;
        bool known = _cache.TryGetValue(assetId, out var t);
        if (Tessera.Rendering2D.ProjectFonts.ByTexture(assets, assetId) is { } font)
        {
            // Letters are added when they are first shown. That happens before anything is drawn, so at most once in a frame.
            if (t?.Version == font.Version) return t;
            t?.Dispose();
            return _cache[assetId] = Texture2D.FromFont(gl, font);
        }
        if (known) return t;
        if (assetId == Tessera.Rendering2D.BuiltInFont.Texture) return _cache[assetId] = Texture2D.BuiltInFont(gl);
        if (assetId == Tessera.Particles.ParticleShapes.TextureId) return _cache[assetId] = Texture2D.BuiltInParticles(gl);
        var entry = assets.Get(assetId);
        Texture2D? tex = null;
        if (entry is null) Log.Warn("render", $"Texture asset '{assetId}' not found; drawing a solid quad instead.");
        else
        {
            try { tex = Texture2D.FromFile(gl, entry.FullPath, entry.Meta.Filter); }
            catch (Exception ex) { Log.Error("render", $"Failed to load texture '{entry.RelativePath}': {ex.Message}"); }
        }
        _cache[assetId] = tex;
        return tex;
    }

    /// <summary>The picture of a 3D model, or null when it can't be read.</summary>
    public Texture2D? Get(Tessera.Rendering3D.ModelPicture picture)
    {
        if (_cache.TryGetValue(picture.Id, out var t)) return t;
        try { t = Texture2D.FromModel(gl, picture); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("render", $"A picture in a 3D model could not be read: {ex.Message}"); }
        return _cache[picture.Id] = t;
    }

    public void Dispose()
    {
        foreach (var t in _cache.Values) t?.Dispose();
        _cache.Clear();
    }
}
