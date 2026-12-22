using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Serialization;

/// <summary>
/// Copies objects while the game runs. Does the same as <see cref="SceneSerializer.CloneWithNewIds"/> without writing and reading
/// JSON, so a game can make many copies in one frame. The copies are not linked to a prefab.
/// </summary>
internal static class ObjectCopier
{
    /// <summary>Copies of an object and everything in it, with new ids; the first one is the object itself. They are not in the scene yet.</summary>
    public static List<GameObject> Copy(GameObject source, Scene scene)
    {
        var all = new List<GameObject> { source };
        all.AddRange(scene.GetDescendants(source.Id));
        var ids = new Dictionary<string, string>(all.Count, StringComparer.Ordinal);
        foreach (var o in all) ids[o.Id] = Ids.New();
        var copies = new List<GameObject>(all.Count);
        foreach (var o in all)
        {
            var copy = new GameObject(o.Name, ids[o.Id]) { Active = o.Active, Tag = o.Tag };
            foreach (var c in o.Components) if (Copy(c, ids) is { } made) copy.AddComponentUnchecked(made);
            copy.ParentId = o.ParentId is { } parent && ids.TryGetValue(parent, out var renamed) ? renamed : o.ParentId;
            copies.Add(copy);
        }
        return copies;
    }

    private static Component? Copy(Component source, Dictionary<string, string> ids)
    {
        if (ComponentRegistry.Default.GetDescriptor(source.GetType()) is not { } type) return null; // C# that isn't loaded does nothing anyway
        var copy = type.Create();
        foreach (var p in type.Properties)
        {
            var value = p.GetValue(source);
            p.SetValue(copy, value switch
            {
                EntityRef { Id: { } id } when ids.TryGetValue(id, out var renamed) => new EntityRef(renamed),
                Array array => array.Clone(), // every copy may change its own
                _ => value,
            });
        }
        return copy;
    }
}
