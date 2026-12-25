using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>
/// One object as it was at some moment, as the text a scene file would hold for it. Snapshots of a scene share these for every
/// object that did not change between them.
/// </summary>
public sealed class ObjectSnapshot
{
    internal ObjectSnapshot(string id, string json) => (Id, Json) = (id, json);

    public string Id { get; }
    internal string Json { get; }

    // The values the text was written from. While an object still has them, its text doesn't have to be written again.
    internal byte[] Numbers = [];
    internal object?[] Things = [];

    /// <summary>True when a scene file would say the same about both.</summary>
    public bool SameAs(ObjectSnapshot? other) => ReferenceEquals(this, other) || (other is not null && Json == other.Json);
}

/// <summary>A whole scene as it was at some moment. Never changes.</summary>
public sealed class SceneSnapshot
{
    internal SceneSnapshot(string id, string name, SceneDimension dimension, ObjectSnapshot[] objects, KeptJson? kept, string? text) =>
        (Id, Name, Dimension, Items, Kept, Text) = (id, name, dimension, objects, kept, text);

    internal string Id { get; }
    internal string Name { get; }
    internal SceneDimension Dimension { get; }
    internal ObjectSnapshot[] Items { get; }
    internal KeptJson? Kept { get; }

    /// <summary>
    /// The text of the whole scene. Only for scenes with parts that could not be read: where those belong depends on what is around them,
    /// so such a scene is written and read as a whole.
    /// </summary>
    internal string? Text { get; }

    /// <summary>The objects, in the order of the scene.</summary>
    public IReadOnlyList<ObjectSnapshot> Objects => Items;

    /// <summary>True when both would be the same scene file.</summary>
    public bool SameAs(SceneSnapshot other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Text is not null || other.Text is not null) return Text == other.Text;
        if (Id != other.Id || Name != other.Name || Dimension != other.Dimension || Items.Length != other.Items.Length) return false;
        for (int i = 0; i < Items.Length; i++) if (!Items[i].SameAs(other.Items[i])) return false;
        return true;
    }
}

/// <summary>
/// Takes snapshots of a scene that is being edited, and puts them back. It remembers the last one: only objects with other values
/// than they had there are written again, and only objects that differ are read again. The result is always the same as writing and
/// reading the whole scene with <see cref="SceneSerializer"/>, but a small change to a scene of thousands of objects costs little time
/// and memory.
/// </summary>
public sealed class SceneRecorder
{
    private static readonly JsonSerializerOptions Compact = new(Json.WriteOptions) { WriteIndented = false };

    private readonly SceneSerializer _serializer;
    private SceneSnapshot? _last;
    private readonly ArrayBufferWriter<byte> _numbers = new();
    private readonly List<object?> _things = [];

    public SceneRecorder(SceneSerializer serializer) => _serializer = serializer;

    /// <summary>The scene as it is now. When nothing changed since the last time, it is the same snapshot again.</summary>
    public SceneSnapshot Take(Scene scene)
    {
        var last = _last;
        var objects = scene.Objects;
        var items = new ObjectSnapshot[objects.Count];
        bool same = last is not null && last.Items.Length == items.Length;
        Dictionary<string, ObjectSnapshot>? byId = null;
        for (int i = 0; i < items.Length; i++)
        {
            var o = objects[i];
            ObjectSnapshot? before = null;
            if (last is not null)
            {
                if (i < last.Items.Length && last.Items[i].Id == o.Id) before = last.Items[i];
                else (byId ??= ById(last)).TryGetValue(o.Id, out before);
            }
            items[i] = Take(o, before);
            same = same && ReferenceEquals(items[i], last!.Items[i]);
        }
        if (same && last!.Id == scene.Id && last.Name == scene.Name && last.Dimension == scene.Dimension && ReferenceEquals(last.Kept, scene.Kept)) return last;
        // Once a scene had damage it stays with whole texts, so that snapshots from before and after it was taken away can be compared.
        bool whole = last?.Text is not null || scene.Kept is not null || SceneSerializer.HasDamage(scene);
        return _last = new SceneSnapshot(scene.Id, scene.Name, scene.Dimension, items, scene.Kept, whole ? _serializer.Serialize(scene) : null);
    }

    private static Dictionary<string, ObjectSnapshot> ById(SceneSnapshot snapshot)
    {
        var result = new Dictionary<string, ObjectSnapshot>(snapshot.Items.Length, StringComparer.Ordinal);
        foreach (var o in snapshot.Items) result[o.Id] = o;
        return result;
    }

    private ObjectSnapshot Take(GameObject o, ObjectSnapshot? before)
    {
        ReadValues(o);
        if (before is not null && _numbers.WrittenSpan.SequenceEqual(before.Numbers) && SameThings(before.Things)) return before;
        var json = _serializer.ObjectToJson(o).ToJsonString(Compact);
        var result = before is not null && before.Json == json ? before : new ObjectSnapshot(o.Id, json);
        result.Numbers = _numbers.WrittenSpan.ToArray();
        result.Things = _things.ToArray();
        return result;
    }

    // ------------------------------------------------------------------------------------------- what an object holds

    private bool SameThings(object?[] before)
    {
        if (before.Length != _things.Count) return false;
        for (int i = 0; i < before.Length; i++)
        {
            var (a, b) = (before[i], _things[i]);
            if (ReferenceEquals(a, b)) continue;
            if (a is not (string or Enum) || !a.Equals(b)) return false;
        }
        return true;
    }

    /// <summary>
    /// Collects everything <see cref="SceneSerializer.ObjectToJson"/> would write: numbers bit by bit, texts, and things that never
    /// change themselves (values of effects and scripts, what was kept from the file), of which only another one is a change.
    /// </summary>
    private void ReadValues(GameObject o)
    {
        _numbers.ResetWrittenCount();
        _things.Clear();
        _things.Add(o.Id);
        _things.Add(o.Name);
        _things.Add(o.Tag);
        _things.Add(o.ParentId);
        _things.Add(o.Kept);
        Number(o.Active);
        Number(o.Components.Count);
        if (o.Prefab is { } link)
        {
            _things.Add(link.PrefabId);
            _things.Add(link.ObjectId);
            Number(link.Overrides.Count);
            foreach (var s in link.Overrides) _things.Add(s);
            Number(link.Added.Count);
            foreach (var s in link.Added) _things.Add(s);
        }
        for (int i = 0; i < o.Components.Count; i++)
        {
            var c = o.Components[i];
            _things.Add(c.Id);
            _things.Add(c.Kept);
            if (c is Scripting.MissingComponent missing)
            {
                _things.Add(missing.OriginalType);
                _things.Add(missing.Data.ToJsonString(Compact));
                continue;
            }
            var type = _serializer.DescriptorOf(c);
            _things.Add(type); // C# scripts that were compiled again are other types
            foreach (var p in type.Properties) Value(p.Kind, p.GetValue(c));
        }
    }

    private void Number<T>(T value) where T : unmanaged => _numbers.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

    private void Numbers<T>(T[]? values) where T : unmanaged
    {
        Number(values?.Length ?? -1);
        _numbers.Write(MemoryMarshal.AsBytes<T>(values));
    }

    private void Value(PropertyKind kind, object? value)
    {
        switch (kind)
        {
            case PropertyKind.Float: if (value is double d) Number(d); else Number((float)value!); break;
            case PropertyKind.Int: Number((int)value!); break;
            case PropertyKind.Bool: Number((bool)value!); break;
            case PropertyKind.Vector2: Number((Vector2)value!); break;
            case PropertyKind.Vector3: Number((Vector3)value!); break;
            case PropertyKind.Color: Number((Color)value!); break;
            case PropertyKind.IntList: Numbers((int[]?)value); break; // may be changed in place, so not by reference
            case PropertyKind.PointList: Numbers((Vector2[]?)value); break;
            case PropertyKind.Asset: _things.Add(((AssetRef)value!).Id); break;
            case PropertyKind.Entity: _things.Add(((EntityRef)value!).Id); break;
            default: _things.Add(value); break; // text, enum, and the values of effects and scripts
        }
    }

    // ---------------------------------------------------------------------------------------------------- putting back

    /// <summary>
    /// A new scene as it was in <paramref name="snapshot"/>. Objects of <paramref name="now"/> that are the same there move into it as they
    /// are; only the others are read again. <paramref name="now"/> must not be used after that. Null when the snapshot can't be read;
    /// then nothing changed.
    /// </summary>
    public Scene? Restore(SceneSnapshot snapshot, Scene now, IssueList issues)
    {
        var scene = snapshot.Text is not null ? _serializer.Deserialize(snapshot.Text, issues) : RestoreParts(snapshot, now, issues);
        if (scene is not null) _last = snapshot;
        return scene;
    }

    private Scene? RestoreParts(SceneSnapshot snapshot, Scene now, IssueList issues)
    {
        var current = ById(Take(now));
        var objects = new (GameObject Object, string? Parent)[snapshot.Items.Length];
        var componentIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < objects.Length; i++)
        {
            var item = snapshot.Items[i];
            if (current.TryGetValue(item.Id, out var live) && live.SameAs(item))
            {
                var o = now.Find(item.Id)!;
                if (o.Components.All(c => componentIds.Add(c.Id))) { objects[i] = (o, o.ParentId); continue; }
                return ReadWhole(snapshot, issues); // two components with one id: the reader gives one of them a new id
            }
            if (Json.ParseObject(item.Json, issues) is not { } json || _serializer.ReadObject(json, $"objects[{i}]", issues, componentIds, out var parent) is not { } read)
                return ReadWhole(snapshot, issues);
            objects[i] = (read, parent);
        }

        var scene = new Scene(snapshot.Name, snapshot.Id) { Dimension = snapshot.Dimension };
        for (int i = 0; i < objects.Length; i++)
        {
            var (o, parent) = objects[i];
            scene.AddRaw(o, parent);
            o.SourceIndex = i; // as if the scene was read from a file with these objects
            for (int j = 0; j < o.Components.Count; j++) o.Components[j].SourceIndex = j;
        }
        SceneSerializer.CheckHierarchy(scene, issues);
        return scene;
    }

    private Scene? ReadWhole(SceneSnapshot snapshot, IssueList issues) => _serializer.FromJson(new JsonObject
    {
        ["formatVersion"] = EngineInfo.FormatVersion,
        ["id"] = snapshot.Id,
        ["name"] = snapshot.Name,
        ["dimension"] = snapshot.Dimension == SceneDimension.TwoD ? "2D" : "3D",
        ["objects"] = new JsonArray(snapshot.Items.Select(o => JsonNode.Parse(o.Json, documentOptions: Json.ReadOptions)).ToArray()),
    }, issues);
}
