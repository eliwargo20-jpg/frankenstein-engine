using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Prefabs;

/// <summary>
/// Keeps prefab copies in a scene in step with their prefabs, and turns objects into prefabs and back.
/// <para>
/// A copy's top object owns its name, position and rotation. Everything else follows the prefab, except what is listed
/// in the copy's <see cref="PrefabLink.Overrides"/>. Objects a user adds under a copy are never touched; components
/// added to a copy are listed in <see cref="PrefabLink.Added"/> and kept.
/// </para>
/// </summary>
public static class PrefabSync
{
    /// <summary>A playing scene gets no more objects from prefabs once it has this many.</summary>
    public const int MaxObjects = 20_000;

    /// <summary>What the top object of a copy always keeps for itself.</summary>
    public static readonly IReadOnlySet<string> RootOwned = new HashSet<string>(StringComparer.Ordinal) { "name", "Transform.position", "Transform.rotation" };

    private const string RemovedObject = "-object:";

    // ------------------------------------------------------------------------------------------------ finding copies

    /// <summary>True when <paramref name="obj"/> is the top object of a prefab copy.</summary>
    public static bool IsInstanceRoot(GameObject obj, PrefabLibrary? library = null)
    {
        if (obj.Prefab is not { } link) return false;
        if (library?.Get(link.PrefabId)?.Root is { } root) return link.ObjectId == root.Id;
        // Prefab unknown: the top of a group of objects linked to the same prefab.
        return obj.Scene?.Find(obj.ParentId)?.Prefab?.PrefabId != link.PrefabId;
    }

    /// <summary>The top object of the copy that <paramref name="obj"/> belongs to, or null.</summary>
    public static GameObject? InstanceRootOf(GameObject obj, PrefabLibrary? library = null)
    {
        var scene = obj.Scene;
        for (var o = obj; o is not null; o = scene?.Find(o.ParentId))
        {
            if (o.Prefab is null) return null;
            if (IsInstanceRoot(o, library)) return o;
        }
        return null;
    }

    /// <summary>The top objects of all prefab copies in a scene (in scene order).</summary>
    public static List<GameObject> InstanceRoots(Scene scene, PrefabLibrary? library = null) =>
        scene.Objects.Where(o => o.Prefab is not null && IsInstanceRoot(o, library)).ToList();

    /// <summary>The objects of one copy that are linked to its prefab: the top object and linked objects below it.</summary>
    public static List<GameObject> Members(Scene scene, GameObject root)
    {
        var result = new List<GameObject> { root };
        if (root.Prefab is not { } rootLink) return result;
        var stack = new Stack<GameObject>(scene.GetChildren(root.Id).Reverse());
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            // Another copy of the same prefab inside this one starts its own group.
            if (o.Prefab is { } l && l.PrefabId == rootLink.PrefabId && l.ObjectId != rootLink.ObjectId) result.Add(o);
            if (o.Prefab is { } nested && nested.PrefabId == rootLink.PrefabId && nested.ObjectId == rootLink.ObjectId) continue;
            foreach (var c in scene.GetChildren(o.Id).Reverse()) stack.Push(c);
        }
        return result;
    }

    // ------------------------------------------------------------------------------------------------ making copies

    /// <summary>
    /// Adds a copy of <paramref name="prefab"/> to <paramref name="scene"/> under <paramref name="parentId"/>. With a
    /// position, the copy's top object is placed there (world coordinates). Returns the copy's top object.
    /// </summary>
    public static GameObject? Instantiate(Prefab prefab, Scene scene, string? parentId, Vector2? position = null, int index = -1) =>
        InstantiateAt(prefab, scene, parentId, position is { } at ? new Vector3(at, float.NaN) : null, index);

    /// <summary>Like <see cref="Instantiate"/>, at a place in 3D. A z that is not a number keeps the depth the object has in the prefab.</summary>
    public static GameObject? InstantiateAt(Prefab prefab, Scene scene, string? parentId, Vector3? position = null, int index = -1)
    {
        if (prefab.Root is not { } root) return null;
        var source = Subtree(prefab.Content, root);
        var ids = source.ToDictionary(o => o.Id, _ => Ids.New());
        var copies = Copy(source, ids);
        for (int i = 0; i < copies.Count; i++) copies[i].Prefab = new PrefabLink(prefab.Id, source[i].Id);
        var top = copies[0];
        top.Name = scene.UniqueName(prefab.Name, parentId);
        foreach (var c in copies)
        {
            scene.Add(c, c == top ? parentId : c.ParentId, index);
            if (index >= 0) index++;
        }
        if (position is { } at)
        {
            if (float.IsNaN(at.Z)) at.Z = scene.GetWorldMatrix(top).M43;
            Space3D.MoveTo(scene, top, at);
        }
        return top;
    }

    /// <summary>
    /// Makes a new prefab from <paramref name="obj"/> and its children, and turns them into a copy of it. Their links to
    /// other prefabs are replaced. The prefab's top object sits at position 0.
    /// </summary>
    public static Prefab CreateFrom(Scene scene, GameObject obj, string? name = null)
    {
        var prefab = new Prefab(name ?? obj.Name);
        var source = Subtree(scene, obj);
        var ids = source.ToDictionary(o => o.Id, _ => Ids.New());
        var copies = Copy(source, ids);
        copies[0].ParentId = null;
        copies[0].Name = prefab.Name;
        if (copies[0].Transform is { } t) t.Position = Vector3.Zero;
        foreach (var c in copies) c.Prefab = null;
        prefab.SetContent(copies);
        foreach (var o in source) o.Prefab = new PrefabLink(prefab.Id, ids[o.Id]);
        return prefab;
    }

    /// <summary>
    /// Writes a copy's changes into its prefab: the copy's objects (also ones added under it) and components become the
    /// prefab. The prefab keeps its own name, position and rotation of the top object. The copy then has no changes left.
    /// Other copies are not updated here; call <see cref="UpdateInstances"/> after saving the prefab.
    /// </summary>
    public static void ApplyToPrefab(Scene scene, GameObject instanceRoot, Prefab prefab)
    {
        var oldRoot = prefab.Root;
        var source = Subtree(scene, instanceRoot);
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var o in source)
            ids[o.Id] = o.Prefab is { } l && l.PrefabId == prefab.Id && prefab.Content.Find(l.ObjectId) is not null && !ids.ContainsValue(l.ObjectId)
                ? l.ObjectId : Ids.New();
        // Components added on the copy become part of the prefab.
        var copies = Copy(source, ids);
        var top = copies[0];
        top.ParentId = null;
        top.Name = oldRoot?.Name ?? prefab.Name;
        if (top.Transform is { } t && oldRoot?.Transform is { } old) (t.Position, t.Rotation) = (old.Position, old.Rotation);
        foreach (var c in copies) c.Prefab = null;
        prefab.SetContent(copies);
        foreach (var o in source) o.Prefab = new PrefabLink(prefab.Id, ids[o.Id]);
    }

    /// <summary>Removes every change from a copy (also components added to it). Objects added under it stay.</summary>
    public static void Revert(Scene scene, GameObject instanceRoot, Prefab prefab, IssueList? issues = null)
    {
        foreach (var o in Members(scene, instanceRoot))
        {
            if (o.Prefab is not { } link) continue;
            foreach (var c in o.Components.Where(c => link.Added.Contains(c.Id)).ToList()) o.RemoveComponent(c);
            link.Added.Clear();
            link.Overrides.Clear();
        }
        Update(scene, instanceRoot, prefab, issues ?? new IssueList());
    }

    /// <summary>Turns a copy into ordinary objects that no longer follow the prefab.</summary>
    public static void Unlink(Scene scene, GameObject instanceRoot)
    {
        foreach (var o in Members(scene, instanceRoot)) o.Prefab = null;
    }

    // ------------------------------------------------------------------------------------------------ updating copies

    /// <summary>
    /// Brings every prefab copy in the scene up to date with its prefab. Copies of prefabs that do not exist are kept
    /// as they are (with a warning). Returns how many copies changed.
    /// </summary>
    public static int UpdateInstances(Scene scene, PrefabLibrary library, IssueList issues, string? onlyPrefabId = null)
    {
        int changed = 0;
        var serializer = new SceneSerializer { LeaveOutDamage = true };
        foreach (var root in InstanceRoots(scene, library))
        {
            var link = root.Prefab!;
            if (onlyPrefabId is not null && link.PrefabId != onlyPrefabId) continue;
            if (root.Scene != scene) continue; // removed by an earlier update
            if (library.Get(link.PrefabId) is not { } prefab)
            {
                issues.Warning(PrefabIssueCodes.PrefabMissing, $"'{root.Name}' is a copy of prefab '{link.PrefabId}', which is not in Prefabs/. It is kept as it is.",
                    null, "Restore the prefab file, or right-click the object and choose Unlink from Prefab.");
                continue;
            }
            var before = Snapshot(serializer, scene, root);
            Update(scene, root, prefab, issues);
            if (Snapshot(serializer, scene, root) != before) changed++;
        }
        return changed;
    }

    private static string Snapshot(SceneSerializer s, Scene scene, GameObject root) =>
        string.Concat(Subtree(scene, root).Select(o => s.ObjectToJson(o).ToJsonString()));

    /// <summary>Updates one copy from its prefab.</summary>
    public static void Update(Scene scene, GameObject root, Prefab prefab, IssueList issues)
    {
        if (prefab.Root is not { } prefabRoot || root.Prefab is not { } rootLink) return;
        rootLink.ObjectId = prefabRoot.Id;
        var members = Members(scene, root);
        var byPrefabObject = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        foreach (var m in members)
        {
            if (byPrefabObject.TryAdd(m.Prefab!.ObjectId, m)) continue;
            m.Prefab = null; // two objects claim the same prefab object: keep the first, the other becomes a normal object
        }
        var prefabObjects = Subtree(prefab.Content, prefabRoot);

        // 1. Objects the prefab has and the copy lacks (unless removed on purpose).
        foreach (var po in prefabObjects)
        {
            if (byPrefabObject.ContainsKey(po.Id) || rootLink.Overrides.Contains(RemovedObject + po.Id)) continue;
            if (po.ParentId is null || !byPrefabObject.TryGetValue(po.ParentId, out var parent)) continue;
            var single = Copy([po], new Dictionary<string, string> { [po.Id] = Ids.New() })[0];
            single.Prefab = new PrefabLink(prefab.Id, po.Id);
            scene.Add(single, parent.Id, InsertIndex(scene, parent));
            byPrefabObject[po.Id] = single;
        }

        var idMap = byPrefabObject.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);

        // 2. Parents follow the prefab (the top object keeps its own parent).
        foreach (var po in prefabObjects)
        {
            if (po == prefabRoot || !byPrefabObject.TryGetValue(po.Id, out var o) || po.ParentId is null) continue;
            if (idMap.TryGetValue(po.ParentId, out var parentId) && o.ParentId != parentId && !scene.IsSelfOrAncestor(o.Id, parentId))
                scene.SetParent(o.Id, parentId);
        }

        // 3. Objects the prefab no longer has. Objects a user put under them move up instead of disappearing.
        var inPrefab = prefabObjects.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (prefabObjectId, o) in byPrefabObject.ToList())
        {
            if (inPrefab.Contains(prefabObjectId) || o == root || o.Scene != scene) continue;
            foreach (var child in scene.GetChildren(o.Id).Where(c => c.Prefab is null || c.Prefab.PrefabId != prefab.Id).ToList())
                scene.SetParent(child.Id, o.ParentId);
            scene.Remove(o.Id);
            byPrefabObject.Remove(prefabObjectId);
            idMap.Remove(prefabObjectId);
        }

        // 4. Names, flags, components and their values. Problems inside the prefab are reported for the prefab file
        // (by validation), not again for every scene that uses it.
        var quiet = new IssueList();
        foreach (var po in prefabObjects)
            if (byPrefabObject.TryGetValue(po.Id, out var o)) UpdateObject(o, po, o == root, idMap, quiet);
    }

    private static void UpdateObject(GameObject o, GameObject po, bool isRoot, IReadOnlyDictionary<string, string> idMap, IssueList issues)
    {
        var link = o.Prefab!;
        bool Owned(string key) => link.Overrides.Contains(key) || (isRoot && RootOwned.Contains(key));
        if (!Owned("name")) o.Name = po.Name;
        if (!Owned("active")) o.Active = po.Active;
        if (!Owned("tag")) o.Tag = po.Tag;

        var serializer = new SceneSerializer { LeaveOutDamage = true };
        var mine = Keyed(o.Components.Where(c => !link.Added.Contains(c.Id)));
        var theirs = Keyed(po.Components);
        foreach (var (key, pc) in theirs)
        {
            if (mine.TryGetValue(key, out var ic)) { UpdateComponent(ic, pc, key, Owned, idMap, serializer, issues); continue; }
            if (link.Overrides.Contains("-" + key)) continue;
            var json = Remap(serializer.ComponentToJson(pc), idMap);
            json["id"] = Ids.New();
            if (serializer.ReadComponent(json, "", issues, $"'{o.Name}'") is { } added) o.AddComponentUnchecked(added);
        }
        foreach (var (key, ic) in mine)
        {
            if (theirs.ContainsKey(key)) continue;
            var desc = ComponentRegistry.Default.GetDescriptor(ic.GetType());
            if (desc?.Required == true) continue;
            o.RemoveComponent(ic);
        }
    }

    private static void UpdateComponent(Component ic, Component pc, string key, Func<string, bool> owned, IReadOnlyDictionary<string, string> idMap,
        SceneSerializer serializer, IssueList issues)
    {
        var want = Remap(serializer.ComponentToJson(pc), idMap);
        var have = serializer.ComponentToJson(ic);
        if (ic is Scripting.MissingComponent missing)
        {
            foreach (var (k, v) in want)
                if (k is not ("type" or "id") && !owned($"{key}.{k}") && !JsonNode.DeepEquals(v, have[k])) missing.Data[k] = v?.DeepClone();
            foreach (var k in have.Select(kv => kv.Key).Where(k => k is not ("type" or "id") && !want.ContainsKey(k) && !owned($"{key}.{k}")).ToList())
                missing.Data.Remove(k);
            return;
        }
        if (ComponentRegistry.Default.GetDescriptor(ic.GetType()) is not { } desc) return;
        foreach (var p in desc.Properties)
        {
            if (owned($"{key}.{p.Name}") || !want.TryGetPropertyValue(p.Name, out var value) || JsonNode.DeepEquals(value, have[p.Name])) continue;
            if (Json.TryReadValue(p, value, $"{key}.{p.Name}", issues, out var v)) p.SetValue(ic, v);
        }
    }

    // ------------------------------------------------------------------------------------------------ recording changes

    /// <summary>
    /// Compares every copy with its prefab and records what differs as a change of that copy, so later prefab updates
    /// keep it. The editor calls this after each edit. Returns true when a link changed.
    /// </summary>
    public static bool RecordOverrides(Scene scene, PrefabLibrary library, IReadOnlyCollection<GameObject>? onlyRoots = null)
    {
        bool changed = false;
        var serializer = new SceneSerializer { LeaveOutDamage = true };
        foreach (var root in onlyRoots?.Where(r => r.Scene == scene && r.Prefab is not null && IsInstanceRoot(r, library)) ?? InstanceRoots(scene, library))
        {
            if (library.Get(root.Prefab!.PrefabId) is not { Root: { } prefabRoot } prefab) continue;
            var rootLink = root.Prefab!;
            var members = Members(scene, root);
            var byPrefabObject = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            foreach (var m in members) byPrefabObject.TryAdd(m.Prefab!.ObjectId, m);
            var idMap = byPrefabObject.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);
            foreach (var po in Subtree(prefab.Content, prefabRoot))
            {
                if (!byPrefabObject.TryGetValue(po.Id, out var o))
                {
                    if (po != prefabRoot) changed |= rootLink.Overrides.Add(RemovedObject + po.Id);
                    continue;
                }
                changed |= Record(o, po, o == root, idMap, serializer);
            }
        }
        return changed;
    }

    private static bool Record(GameObject o, GameObject po, bool isRoot, IReadOnlyDictionary<string, string> idMap, SceneSerializer serializer)
    {
        var link = o.Prefab!;
        bool changed = false;
        void Mark(string key)
        {
            if (!(isRoot && RootOwned.Contains(key))) changed |= link.Overrides.Add(key);
        }
        if (o.Name != po.Name) Mark("name");
        if (o.Active != po.Active) Mark("active");
        if (o.Tag != po.Tag) Mark("tag");

        link.Added.IntersectWith(o.Components.Select(c => c.Id)); // forget components that were removed again
        var mine = Keyed(o.Components.Where(c => !link.Added.Contains(c.Id)));
        var theirs = Keyed(po.Components);
        foreach (var (key, pc) in theirs)
        {
            if (!mine.TryGetValue(key, out var ic)) { Mark("-" + key); continue; }
            changed |= link.Overrides.Remove("-" + key);
            var want = Remap(serializer.ComponentToJson(pc), idMap);
            var have = serializer.ComponentToJson(ic);
            foreach (var (k, v) in have)
                if (k is not ("type" or "id") && !JsonNode.DeepEquals(v, want[k])) Mark($"{key}.{k}");
            foreach (var (k, _) in want)
                if (k is not ("type" or "id") && !have.ContainsKey(k)) Mark($"{key}.{k}");
        }
        foreach (var (key, ic) in mine)
            if (!theirs.ContainsKey(key)) changed |= link.Added.Add(ic.Id);
        return changed;
    }

    /// <summary>How many changes a copy has (overrides and added components of all its objects).</summary>
    public static int CountChanges(Scene scene, GameObject instanceRoot) =>
        Members(scene, instanceRoot).Sum(o => o.Prefab is { } l ? l.Overrides.Count + l.Added.Count : 0);

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>Components keyed by type, with "#n" for the second and later component of the same type.</summary>
    private static Dictionary<string, Component> Keyed(IEnumerable<Component> components)
    {
        var result = new Dictionary<string, Component>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var c in components)
        {
            var type = c.TypeName;
            var n = counts.GetValueOrDefault(type);
            counts[type] = n + 1;
            result[n == 0 ? type : $"{type}#{n}"] = c;
        }
        return result;
    }

    /// <summary>The object followed by all objects below it, parents before children.</summary>
    private static List<GameObject> Subtree(Scene scene, GameObject root)
    {
        var result = new List<GameObject> { root };
        result.AddRange(scene.GetDescendants(root.Id));
        return result;
    }

    /// <summary>
    /// Copies objects with the ids in <paramref name="ids"/> (old to new), new component ids, parents and object
    /// references moved to the new ids. Copies keep the links of the originals; callers set them.
    /// </summary>
    private static List<GameObject> Copy(IReadOnlyList<GameObject> objects, IReadOnlyDictionary<string, string> ids)
    {
        var serializer = new SceneSerializer { LeaveOutDamage = true };
        var issues = new IssueList();
        var result = new List<GameObject>();
        foreach (var src in objects)
        {
            var json = serializer.ObjectToJson(src);
            json["id"] = ids[src.Id];
            json.Remove("prefab");
            foreach (var cj in json["components"]!.AsArray().OfType<JsonObject>())
            {
                Remap(cj, ids);
                cj["id"] = Ids.New();
            }
            var copy = serializer.ReadObject(json, "", issues, [], out _)!;
            copy.ParentId = src.ParentId is not null && ids.TryGetValue(src.ParentId, out var p) ? p : src.ParentId;
            result.Add(copy);
        }
        return result;
    }

    /// <summary>Replaces object ids in a component's values (same rule as duplicating objects in the editor).</summary>
    private static JsonObject Remap(JsonObject component, IReadOnlyDictionary<string, string> ids)
    {
        foreach (var (k, v) in component.ToList())
            if (k is not ("type" or "id") && v is JsonValue sv && sv.TryGetValue<string>(out var s) && ids.TryGetValue(s, out var mapped))
                component[k] = mapped;
        return component;
    }

    /// <summary>Index right after the last object below <paramref name="parent"/>, so new children appear at the end of it.</summary>
    private static int InsertIndex(Scene scene, GameObject parent)
    {
        var last = scene.GetDescendants(parent.Id).LastOrDefault() ?? parent;
        return scene.IndexOf(last) + 1;
    }
}
