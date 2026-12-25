using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>Copied objects, with everything in them, as they travel over the clipboard to the same or another scene or project.</summary>
public sealed class ObjectClip
{
    /// <param name="Id">Id of the copied object.</param>
    /// <param name="Parent">Id of what it was in, or null.</param>
    /// <param name="Place">Where it was in the world.</param>
    private sealed record Root(string Id, string? Parent, Vector3 Place);

    private readonly Scene _content;
    private readonly List<Root> _roots;

    private ObjectClip(Scene content, List<Root> roots, IReadOnlyList<string> unreadable) => (_content, _roots, Unreadable) = (content, roots, unreadable);

    /// <summary>The scene the objects were copied from.</summary>
    public string SceneId => _content.Id;
    /// <summary>How many objects there are, with those inside others.</summary>
    public int Count => _content.Objects.Count;
    /// <summary>What can't be used here, in words, such as a component of a script that this project doesn't have.</summary>
    public IReadOnlyList<string> Unreadable { get; }

    /// <summary>Writes objects with their children. Parts of them that could not be read from the file are left out.</summary>
    /// <param name="roots">Objects of the scene, none of them inside another one of the list.</param>
    public static string Write(Scene scene, IReadOnlyList<GameObject> roots, SceneSerializer serializer)
    {
        var clean = serializer.WithoutDamage();
        var content = clean.ToJson(new Scene(scene.Name, scene.Id) { Dimension = scene.Dimension });
        var objects = new JsonArray();
        var top = roots.ToHashSet();
        foreach (var o in scene.WithDescendants(roots))
        {
            var json = clean.ObjectToJson(o);
            if (top.Contains(o)) json.Remove("parent"); // it is not in the clip
            objects.Add((JsonNode)json);
        }
        content["objects"] = objects;
        return ClipText.Write(ClipKind.Objects, new JsonObject
        {
            ["roots"] = new JsonArray(roots.Select(r =>
            {
                var place = scene.GetWorldMatrix(r).Translation;
                return (JsonNode)new JsonObject { ["id"] = r.Id, ["parent"] = r.ParentId, ["x"] = place.X, ["y"] = place.Y, ["z"] = place.Z };
            }).ToArray()),
            ["content"] = content,
        });
    }

    /// <summary>Reads a clipboard text, or returns null when it holds no objects (or objects of a newer version of the program).</summary>
    public static ObjectClip? Read(string? text, SceneSerializer serializer)
    {
        if (ClipText.Read(text, ClipKind.Objects) is not { } root || root["content"] is not JsonObject content) return null;
        var issues = new IssueList();
        if (serializer.FromJson(content, issues) is not { } scene || scene.Objects.Count == 0) return null;
        var said = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        if (root["roots"] is JsonArray list)
            foreach (var o in list.OfType<JsonObject>())
                if (Text(o["id"]) is { } id) said[id] = o;
        // The objects themselves say what is at the top. The list only adds where that was.
        var roots = scene.Roots.Select(r => said.TryGetValue(r.Id, out var o)
            ? new Root(r.Id, Text(o["parent"]), new(Number(o["x"]), Number(o["y"]), Number(o["z"])))
            : new Root(r.Id, null, r.Transform?.Position ?? Vector3.Zero)).ToList();
        var unreadable = issues.Items.Where(i => i.Severity == IssueSeverity.Error && i.Code != IssueCodes.EntityRefNotFound).Select(i => i.Message).ToList();
        SceneSerializer.RemoveDamage(scene);
        return new(scene, roots, unreadable);
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static float Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && float.IsFinite((float)d) ? (float)d : 0;

    /// <summary>
    /// Adds the objects to a scene and returns those at the top. Each goes next to where it was copied from; when what it was in
    /// is not in this scene, it goes to the top level at the same place in the world (without the turn and size of what it was in).
    /// <para>
    /// They get new ids and keep their links to each other. Only objects that were cut from this same scene, and are not back yet,
    /// get their own ids again, so that a camera that follows one of them still does.
    /// </para>
    /// </summary>
    /// <param name="inside">Put them in this object instead.</param>
    /// <param name="lostLinks">How many links to objects were emptied, because the objects are not in this scene.</param>
    public List<GameObject> AddTo(Scene scene, SceneSerializer serializer, GameObject? inside, out int lostLinks)
    {
        bool back = SceneId == scene.Id && _content.Objects.All(o => scene.Find(o.Id) is null) && ComponentsAreNew(_content, scene);
        // Each object, followed by its children; only the ones at the top have no parent.
        var all = serializer.Clone(_roots.Select(r => _content.Find(r.Id)!), _content, newIds: !back);
        var next = new Queue<GameObject>(all);
        var added = new List<GameObject>();
        foreach (var root in _roots)
        {
            var parent = inside?.Id ?? (scene.Find(root.Parent) is { } p ? p.Id : null);
            var original = scene.Find(root.Id);
            int at = original is not null && original.ParentId == parent ? scene.IndexOf(original) + 1 + scene.GetDescendants(original.Id).Count() : scene.Objects.Count;
            var top = next.Dequeue();
            top.Name = scene.UniqueName(top.Name, parent);
            scene.Add(top, parent, at++);
            while (next.TryPeek(out var child) && child.ParentId is not null)
            {
                next.Dequeue();
                scene.Add(child, child.ParentId, at++);
            }
            if (inside is null && parent is null && root.Parent is not null && top.GetComponent<UI.UiElement>() is null) Space3D.MoveTo(scene, top, root.Place);
            added.Add(top);
        }
        lostLinks = 0;
        foreach (var c in all.SelectMany(o => o.Components))
            foreach (var p in serializer.PropertiesOf(c).Where(p => p.Kind == PropertyKind.Entity))
                if (p.GetValue(c) is EntityRef { IsEmpty: false } link && scene.Find(link.Id) is null)
                {
                    p.SetValue(c, EntityRef.None);
                    lostLinks++;
                }
        return added;
    }

    private static bool ComponentsAreNew(Scene source, Scene scene)
    {
        var there = scene.Objects.SelectMany(o => o.Components).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        return !source.Objects.SelectMany(o => o.Components).Any(c => there.Contains(c.Id));
    }

    /// <summary>The ids of pictures, sounds, scripts and other files that the objects use.</summary>
    public static HashSet<string> FilesOf(IEnumerable<GameObject> objects, SceneSerializer serializer)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in objects.SelectMany(o => o.Components))
            foreach (var p in serializer.PropertiesOf(c).Where(p => p.Kind == PropertyKind.Asset))
                if (p.GetValue(c) is AssetRef { IsEmpty: false } file) ids.Add(file.Id);
        return ids;
    }
}
