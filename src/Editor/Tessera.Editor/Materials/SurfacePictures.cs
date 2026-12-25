using StbImageSharp;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Rendering2D;
using Tessera.Rendering3D;

namespace Tessera.Editor.Materials;

/// <summary>Reads the pictures that 3D surfaces show, with the decoder the game uses. A picture is read again only after its file or its filter changed.</summary>
internal sealed class SurfacePictures
{
    private readonly Dictionary<string, (DateTime Stamp, string Path, TextureFilter Filter, SurfacePicture? Picture)> _read = new(StringComparer.Ordinal);

    public SurfacePicture? Get(AssetDatabase assets, string id)
    {
        if (assets.Get(id) is not { Type: AssetType.Texture } entry) return null;
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(entry.FullPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (_read.TryGetValue(id, out var r) && r.Stamp == stamp && r.Filter == entry.Meta.Filter && r.Path == entry.FullPath) return r.Picture;
        SurfacePicture? picture = null;
        try
        {
            using var stream = SafeFile.OpenShared(entry.FullPath);
            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            picture = new SurfacePicture(new ImagePixels(image.Width, image.Height, image.Data), entry.Meta.Filter);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Error("viewport", $"The picture '{entry.RelativePath}' could not be read: {ex.Message}"); }
        _read[id] = (stamp, entry.FullPath, entry.Meta.Filter, picture);
        return picture;
    }
}
