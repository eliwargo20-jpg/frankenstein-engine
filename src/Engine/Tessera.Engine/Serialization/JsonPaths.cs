using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Serialization;

/// <summary>
/// Builds validation JSON paths for scene content. Uses each object's and component's position in the file it was loaded
/// from, so paths stay correct when the loader skipped invalid entries; falls back to the in-memory index otherwise.
/// </summary>
public static class JsonPaths
{
    /// <summary>"objects[n]" for the object at <paramref name="objectIndex"/> in <paramref name="scene"/>.</summary>
    public static string Object(Scene scene, int objectIndex)
    {
        var o = scene.Objects[objectIndex];
        return $"objects[{(o.SourceIndex >= 0 ? o.SourceIndex : objectIndex)}]";
    }

    /// <summary>"objects[n].components[m]" for a component of a scene object.</summary>
    public static string Component(Scene scene, int objectIndex, int componentIndex)
    {
        var c = scene.Objects[objectIndex].Components[componentIndex];
        return $"{Object(scene, objectIndex)}.components[{(c.SourceIndex >= 0 ? c.SourceIndex : componentIndex)}]";
    }
}
