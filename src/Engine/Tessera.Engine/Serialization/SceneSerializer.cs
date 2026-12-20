using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>
/// Reads and writes scene files (*.scene.json). Loading never throws on bad data: every problem is reported to an
/// <see cref="IssueList"/> with a JSON path, and as much of the scene as possible is still returned so the editor can
/// show and repair it.
/// </summary>
public sealed class SceneSerializer
{
    private static readonly string[] SceneKeys = ["formatVersion", "id", "name", "dimension", "objects"];
    private static readonly string[] ObjectKeys = ["id", "name", "active", "tag", "parent", "prefab", "components"];

    private readonly ComponentRegistry _registry;
    private readonly IReadOnlySet<string>? _scriptComponents;

    /// <param name="registry">Component types (default: <see cref="ComponentRegistry.Default"/>).</param>
    /// <param name="scriptComponents">Component names declared by the project's C# scripts. Unknown components with these names
    /// are kept as <see cref="Scripting.MissingComponent"/> with a warning instead of an error.</param>
    public SceneSerializer(ComponentRegistry? registry = null, IReadOnlySet<string>? scriptComponents = null)
    {
        _registry = registry ?? ComponentRegistry.Default;
        _scriptComponents = scriptComponents;
    }

    // ---------------------------------------------------------------------------------------------------- writing

    /// <summary>Serializes a scene to JSON text.</summary>
    public string Serialize(Scene scene) => Json.Format(ToJson(scene));

    public JsonObject ToJson(Scene scene)
    {
        var objects = new JsonArray();
        foreach (var o in scene.Objects) objects.Add(ObjectToJson(o));
        return new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["id"] = scene.Id,
            ["name"] = scene.Name,
            ["dimension"] = scene.Dimension == SceneDimension.TwoD ? "2D" : "3D",
            ["objects"] = objects,
        };
    }

    /// <summary>Serializes one object (without children). Used for scenes, clipboard and duplication.</summary>
    public JsonObject ObjectToJson(GameObject o)
    {
        var comps = new JsonArray();
        foreach (var c in o.Components) comps.Add(ComponentToJson(c));
        var json = new JsonObject
        {
            ["id"] = o.Id,
            ["name"] = o.Name,
            ["active"] = o.Active,
        };
        if (!string.IsNullOrEmpty(o.Tag)) json["tag"] = o.Tag;
        json["parent"] = o.ParentId;
        if (o.Prefab is { } link) json["prefab"] = link.ToJson();
        json["components"] = comps;
        return json;
    }

    public JsonObject ComponentToJson(Component c)
    {
        if (c is Scripting.MissingComponent missing)
        {
            var raw = (JsonObject)missing.Data.DeepClone();
            raw["type"] = missing.OriginalType;
            raw["id"] = c.Id;
            return raw;
        }
        var desc = _registry.GetDescriptor(c.GetType())
                   ?? throw new InvalidOperationException($"Component type {c.GetType().FullName} is not registered.");
        var json = new JsonObject { ["type"] = desc.Name, ["id"] = c.Id };
        foreach (var p in desc.Properties) json[p.Name] = Json.WriteValue(p, p.GetValue(c));
        return json;
    }

    // ---------------------------------------------------------------------------------------------------- reading

    /// <summary>Parses scene JSON text. Returns null only if the file is unusable (bad JSON / newer format).</summary>
    public Scene? Deserialize(string text, IssueList issues)
    {
        var root = Json.ParseObject(text, issues);
        return root is null ? null : FromJson(root, issues);
    }

    public Scene? FromJson(JsonObject root, IssueList issues)
    {
        if (!FormatMigrations.Migrate(DocumentKind.Scene, root, issues, out _)) return null;
        Json.CheckUnknownKeys(root, SceneKeys, "", issues, "scene");

        var id = Json.ReadId(root, "id", "", issues, required: true) ?? Ids.New();
        var name = Json.ReadString(root, "name", "", issues, required: true) ?? "Scene";
        var scene = new Scene(name, id);

        var dim = Json.ReadString(root, "dimension", "", issues, required: false, fallback: "2D");
        scene.Dimension = dim?.ToUpperInvariant() switch
        {
            "2D" => SceneDimension.TwoD,
            "3D" => SceneDimension.ThreeD,
            _ => Invalid(),
        };
        SceneDimension Invalid()
        {
            issues.Error(IssueCodes.InvalidValue, $"\"dimension\" must be \"2D\" or \"3D\", got \"{dim}\".", "dimension");
            return SceneDimension.TwoD;
        }

        if (!root.TryGetPropertyValue("objects", out var objsNode) || objsNode is null)
        {
            issues.Error(IssueCodes.MissingField, "Missing required field \"objects\".", "", "Add \"objects\": [] (an array of game objects).");
            return scene;
        }
        if (objsNode is not JsonArray objs)
        {
            issues.Error(IssueCodes.WrongType, $"\"objects\" must be an array, but got {Json.Describe(objsNode)}.", "objects");
            return scene;
        }

        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < objs.Count; i++)
        {
            var path = $"objects[{i}]";
            if (objs[i] is not JsonObject oj)
            {
                issues.Error(IssueCodes.WrongType, $"Each object must be a JSON object, but got {Json.Describe(objs[i])}.", path);
                continue;
            }
            var obj = ReadObject(oj, path, issues, componentIds, out var parent);
            if (obj is null) continue;
            obj.SourceIndex = i;
            if (!scene.AddRaw(obj, parent))
                issues.Error(IssueCodes.DuplicateObjectId, $"Object id '{obj.Id}' ('{obj.Name}') is used more than once in this scene.",
                    $"{path}.id", "Give every object a unique id.");
        }

        CheckHierarchy(scene, objs, issues);
        CheckEntityRefs(scene, issues);
        return scene;
    }

    /// <summary>Reads a single object JSON (e.g. from the clipboard). Parent is returned separately.</summary>
    public GameObject? ReadObject(JsonObject oj, string path, IssueList issues, HashSet<string> componentIds, out string? parentId)
    {
        parentId = null;
        Json.CheckUnknownKeys(oj, ObjectKeys, path, issues, "game object");
        var id = Json.ReadId(oj, "id", path, issues, required: true);
        var name = Json.ReadString(oj, "name", path, issues, required: false, fallback: "GameObject") ?? "GameObject";
        if (id is null) return null;

        var obj = new GameObject(name, id)
        {
            Active = Json.ReadBool(oj, "active", path, issues, true),
            Tag = Json.ReadString(oj, "tag", path, issues, required: false, fallback: "") ?? "",
        };
        if (oj.TryGetPropertyValue("parent", out var pNode) && pNode is not null)
            parentId = Json.ReadId(oj, "parent", path, issues, required: false);
        if (oj.TryGetPropertyValue("prefab", out var linkNode) && linkNode is not null)
            obj.Prefab = Prefabs.PrefabLink.FromJson(linkNode, $"{path}.prefab", issues);

        var label = $"'{name}'";
        if (!oj.TryGetPropertyValue("components", out var cNode) || cNode is null)
        {
            issues.Error(IssueCodes.MissingTransform, $"Object {label} has no \"components\"; every object needs a Transform.", path,
                "Add \"components\": [{ \"type\": \"Transform\", \"id\": \"...\" }].");
            return obj;
        }
        if (cNode is not JsonArray comps)
        {
            issues.Error(IssueCodes.WrongType, $"\"components\" must be an array, but got {Json.Describe(cNode)}.", $"{path}.components");
            return obj;
        }

        var seenTypes = new HashSet<Type>();
        for (int j = 0; j < comps.Count; j++)
        {
            var cpath = $"{path}.components[{j}]";
            if (comps[j] is not JsonObject cj)
            {
                issues.Error(IssueCodes.WrongType, $"Each component must be a JSON object, but got {Json.Describe(comps[j])}.", cpath);
                continue;
            }
            var comp = ReadComponent(cj, cpath, issues, label);
            if (comp is null) continue;
            var desc = _registry.GetDescriptor(comp.GetType());
            if (desc is not null && !desc.AllowMultiple && !seenTypes.Add(comp.GetType()))
            {
                issues.Error(IssueCodes.DuplicateComponent, $"Object {label} has more than one {desc.Name}; only one is allowed.", cpath,
                    "Remove the extra component.");
                continue;
            }
            if (!componentIds.Add(comp.Id))
            {
                issues.Error(IssueCodes.DuplicateComponentId, $"Component id '{comp.Id}' is used more than once in this scene.", $"{cpath}.id",
                    "Give every component a unique id (or omit \"id\" to have one generated).");
                comp.Id = Ids.New();
            }
            comp.SourceIndex = j;
            obj.AddComponentUnchecked(comp);
        }

        if (obj.Transform is null)
            issues.Error(IssueCodes.MissingTransform, $"Object {label} has no Transform component.", $"{path}.components",
                "Add { \"type\": \"Transform\", \"id\": \"<unique id>\", \"position\": [0, 0, 0] } to its components.");
        return obj;
    }

    /// <summary>Reads one component from its JSON (unknown types become <see cref="Scripting.MissingComponent"/>).</summary>
    public Component? ReadComponent(JsonObject cj, string path, IssueList issues, string objLabel)
    {
        var typeName = Json.ReadString(cj, "type", path, issues, required: true);
        if (typeName is null) return null;
        var desc = _registry.Get(typeName);
        if (desc is null)
        {
            var known = _registry.All.Select(d => d.Name).ToList();
            var guess = known.MinBy(k => Json.Distance(k, typeName));
            var hint = guess is not null && Json.Distance(guess, typeName) <= 3 ? $"Did you mean \"{guess}\"? " : "";
            if (_scriptComponents?.Contains(typeName) == true)
                issues.Warning(Scripting.ScriptIssueCodes.ComponentNotLoaded,
                    $"Component \"{typeName}\" on object {objLabel} comes from the project's C# scripts, which are not loaded. It is kept unchanged but does nothing.",
                    $"{path}.type", "Compile the scripts (fix TS1901 errors) and trust the project to run them.");
            else
                issues.Error(IssueCodes.UnknownComponent, $"Unknown component type \"{typeName}\" on object {objLabel}.", $"{path}.type",
                    $"{hint}Available components: {string.Join(", ", known)}. Components from C# scripts need [ComponentInfo(\"{typeName}\")] on a class in Scripts/.");
            // Keep the data so saving the scene never loses it.
            var missing = new Scripting.MissingComponent(typeName, (JsonObject)cj.DeepClone());
            if (cj.ContainsKey("id")) missing.Id = Json.ReadId(cj, "id", path, issues, required: false) ?? missing.Id;
            return missing;
        }

        var comp = desc.Create();
        // id is optional for hand-written files: a stable one is generated and written on next save.
        if (cj.ContainsKey("id")) comp.Id = Json.ReadId(cj, "id", path, issues, required: false) ?? comp.Id;

        var known2 = desc.Properties.Select(p => p.Name).Append("type").Append("id").ToList();
        Json.CheckUnknownKeys(cj, known2, path, issues, $"{desc.Name} component");
        foreach (var p in desc.Properties)
        {
            if (!cj.TryGetPropertyValue(p.Name, out var node)) continue; // missing = default value
            if (node is null && p.Kind is not (PropertyKind.Asset or PropertyKind.Entity or PropertyKind.String))
            {
                issues.Error(IssueCodes.WrongType, $"Property '{p.Name}' of {desc.Name} cannot be null.", $"{path}.{p.Name}", "Remove it to use the default value.");
                continue;
            }
            if (Json.TryReadValue(p, node, $"{path}.{p.Name}", issues, out var value))
                p.SetValue(comp, value);
        }
        return comp;
    }

    private static void CheckHierarchy(Scene scene, JsonArray objs, IssueList issues)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            var path = $"objects[{IndexOf(objs, o.Id, i)}].parent";
            if (o.ParentId is null) continue;
            if (scene.Find(o.ParentId) is null)
            {
                issues.Error(IssueCodes.ParentNotFound, $"Object '{o.Name}' has parent '{o.ParentId}', which does not exist in this scene.", path,
                    "Set \"parent\" to the id of an object in this scene, or null for a root object.");
                o.ParentId = null;
            }
            else if (o.ParentId == o.Id || scene.IsSelfOrAncestor(o.Id, o.ParentId))
            {
                issues.Error(IssueCodes.ParentCycle, $"Object '{o.Name}' is its own ancestor (parent cycle).", path,
                    "Break the cycle by setting one object's \"parent\" to null.");
                o.ParentId = null;
            }
        }
    }

    private void CheckEntityRefs(Scene scene, IssueList issues)
    {
        foreach (var o in scene.Objects)
        foreach (var c in o.Components)
        {
            if (_registry.GetDescriptor(c.GetType()) is not { } desc) continue;
            foreach (var p in desc.Properties.Where(p => p.Kind == PropertyKind.Entity))
            {
                var r = (EntityRef)p.GetValue(c)!;
                if (!r.IsEmpty && scene.Find(r.Id) is null)
                    issues.Error(IssueCodes.EntityRefNotFound, $"{desc.Name}.{p.Name} on '{o.Name}' points to object '{r.Id}', which is not in this scene.",
                        null, "Use the id of an object in the same scene, or null.");
            }
        }
    }

    private static int IndexOf(JsonArray objs, string id, int fallback)
    {
        for (int i = 0; i < objs.Count; i++)
            if (objs[i] is JsonObject o && o["id"] is JsonValue v && v.TryGetValue<string>(out var s) && s == id) return i;
        return fallback;
    }

    // ---------------------------------------------------------------------------------------------------- utilities

    /// <summary>
    /// Deep-copies objects (with their descendants) giving every object and component a new id and remapping internal
    /// parent and entity references. Used for duplicate and paste.
    /// </summary>
    public List<GameObject> CloneWithNewIds(IEnumerable<GameObject> sources, Scene sourceScene)
    {
        var all = new List<GameObject>();
        foreach (var s in sources)
        {
            if (all.Contains(s)) continue;
            all.Add(s);
            all.AddRange(sourceScene.GetDescendants(s.Id).Where(d => !all.Contains(d)));
        }
        var map = all.ToDictionary(o => o.Id, _ => Ids.New());
        var result = new List<GameObject>();
        var issues = new IssueList();
        foreach (var src in all)
        {
            var json = ObjectToJson(src);
            json["id"] = map[src.Id];
            var newComponentIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var cj in json["components"]!.AsArray().OfType<JsonObject>())
            {
                var newId = Ids.New();
                if (cj["id"] is JsonValue oldId && oldId.TryGetValue<string>(out var old)) newComponentIds[old] = newId;
                cj["id"] = newId;
                foreach (var (k, v) in cj.ToList())
                    if (v is JsonValue sv && sv.TryGetValue<string>(out var s) && map.TryGetValue(s, out var remapped) && k is not "type")
                        cj[k] = remapped;
            }
            var clone = ReadObject(json, "", issues, [], out _)!;
            // A copy of a prefab copy is a prefab copy too; components added to it keep counting as added.
            if (clone.Prefab is { } link)
                foreach (var added in link.Added.ToList())
                {
                    link.Added.Remove(added);
                    if (newComponentIds.TryGetValue(added, out var renamed)) link.Added.Add(renamed);
                }
            foreach (var cc in clone.Components) cc.SourceIndex = -1; // clones are not in any file yet
            clone.ParentId = src.ParentId is not null && map.TryGetValue(src.ParentId, out var np) ? np : src.ParentId;
            result.Add(clone);
        }
        return result;
    }
}
