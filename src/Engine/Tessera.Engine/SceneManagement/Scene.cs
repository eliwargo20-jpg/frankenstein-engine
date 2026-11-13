using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;

namespace Tessera.SceneManagement;

/// <summary>Whether a scene is edited/viewed as 2D or 3D. Both kinds may contain any components.</summary>
public enum SceneDimension { TwoD, ThreeD }

/// <summary>
/// A scene: an ordered collection of game objects forming a hierarchy through parent ids. The object list order is
/// the sibling order. Scenes are stored as one JSON file under Scenes/.
/// </summary>
public sealed class Scene
{
    private readonly List<GameObject> _objects = [];
    private readonly Dictionary<string, GameObject> _byId = new(StringComparer.Ordinal);

    public Scene(string name = "Scene", string? id = null)
    {
        Name = name;
        Id = id ?? Ids.New();
    }

    /// <summary>Stable scene id (referenced by the project's startupScene).</summary>
    public string Id { get; set; }
    public string Name { get; set; }
    public SceneDimension Dimension { get; set; } = SceneDimension.TwoD;

    /// <summary>Runtime services while the scene is playing (set by the runtime); null in the editor. Not serialized.</summary>
    public GameServices? Services { get; set; }

    /// <summary>All objects in hierarchy-independent storage order.</summary>
    public IReadOnlyList<GameObject> Objects => _objects;

    public GameObject? Find(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    public GameObject? FindByName(string name) => _objects.FirstOrDefault(o => o.Name == name);

    /// <summary>Root objects in sibling order.</summary>
    public IEnumerable<GameObject> Roots => _objects.Where(o => o.ParentId is null || !_byId.ContainsKey(o.ParentId));

    /// <summary>Direct children of <paramref name="parentId"/> (null = roots) in sibling order.</summary>
    public IEnumerable<GameObject> GetChildren(string? parentId) =>
        parentId is null ? Roots : _objects.Where(o => o.ParentId == parentId);

    /// <summary>All descendants of an object, depth-first.</summary>
    public IEnumerable<GameObject> GetDescendants(string id)
    {
        var visited = new HashSet<string>();
        var stack = new Stack<GameObject>(GetChildren(id).Reverse());
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (!visited.Add(o.Id)) continue; // cycle guard for malformed data
            yield return o;
            foreach (var c in GetChildren(o.Id).Reverse()) stack.Push(c);
        }
    }

    /// <summary>Creates a new object with a Transform and adds it to the scene.</summary>
    public GameObject CreateObject(string name, string? parentId = null)
    {
        var o = new GameObject(UniqueName(name, parentId));
        o.AddComponent(new Transform());
        Add(o, parentId);
        return o;
    }

    /// <summary>Adds an object. Its id must be unique in the scene.</summary>
    public void Add(GameObject obj, string? parentId = null, int index = -1)
    {
        if (_byId.ContainsKey(obj.Id)) throw new InvalidOperationException($"An object with id '{obj.Id}' already exists in scene '{Name}'.");
        if (parentId is not null && !_byId.ContainsKey(parentId)) throw new InvalidOperationException($"Parent '{parentId}' does not exist.");
        obj.ParentId = parentId;
        obj.Scene = this;
        _byId[obj.Id] = obj;
        if (index < 0 || index > _objects.Count) _objects.Add(obj); else _objects.Insert(index, obj);
    }

    /// <summary>Adds an object keeping its ParentId as-is (used by the deserializer, which validates afterwards).</summary>
    internal bool AddRaw(GameObject obj, string? parentId)
    {
        if (_byId.ContainsKey(obj.Id)) return false;
        obj.ParentId = parentId;
        obj.Scene = this;
        _byId[obj.Id] = obj;
        _objects.Add(obj);
        return true;
    }

    /// <summary>Removes an object and all its descendants. Returns the removed objects.</summary>
    public IReadOnlyList<GameObject> Remove(string id)
    {
        var obj = Find(id);
        if (obj is null) return [];
        var removed = new List<GameObject> { obj };
        removed.AddRange(GetDescendants(id));
        foreach (var o in removed)
        {
            _objects.Remove(o);
            _byId.Remove(o.Id);
            o.Scene = null;
        }
        return removed;
    }

    /// <summary>True if <paramref name="candidateAncestorId"/> is <paramref name="id"/> or one of its ancestors.</summary>
    public bool IsSelfOrAncestor(string candidateAncestorId, string id)
    {
        var seen = new HashSet<string>();
        for (var cur = Find(id); cur is not null && seen.Add(cur.Id); cur = Find(cur.ParentId))
            if (cur.Id == candidateAncestorId) return true;
        return false;
    }

    /// <summary>Re-parents an object. Throws if it would create a cycle.</summary>
    public void SetParent(string id, string? newParentId)
    {
        var obj = Find(id) ?? throw new InvalidOperationException($"Object '{id}' not found.");
        if (newParentId is not null)
        {
            if (Find(newParentId) is null) throw new InvalidOperationException($"Parent '{newParentId}' not found.");
            if (IsSelfOrAncestor(id, newParentId)) throw new InvalidOperationException($"Cannot parent '{obj.Name}' to itself or one of its descendants.");
        }
        obj.ParentId = newParentId;
    }

    /// <summary>Moves an object to a new position in storage order (controls sibling order).</summary>
    public void MoveInOrder(string id, int newIndex)
    {
        var obj = Find(id);
        if (obj is null) return;
        _objects.Remove(obj);
        _objects.Insert(Math.Clamp(newIndex, 0, _objects.Count), obj);
    }

    public int IndexOf(GameObject obj) => _objects.IndexOf(obj);

    /// <summary>True when the object and all its ancestors are active.</summary>
    public bool IsActiveInHierarchy(GameObject obj)
    {
        // Bounded walk (no allocation per frame); the bound also guards against cycles in malformed data.
        int guard = _objects.Count + 1;
        for (var cur = obj; cur is not null && guard-- > 0; cur = Find(cur.ParentId))
            if (!cur.Active) return false;
        return true;
    }

    /// <summary>World matrix of an object (local transforms multiplied up the parent chain).</summary>
    public Matrix4x4 GetWorldMatrix(GameObject obj)
    {
        var m = obj.Transform?.LocalMatrix ?? Matrix4x4.Identity;
        int guard = _objects.Count;
        for (var p = Find(obj.ParentId); p is not null && guard-- > 0; p = Find(p.ParentId))
            m *= p.Transform?.LocalMatrix ?? Matrix4x4.Identity;
        return m;
    }

    /// <summary>Returns <paramref name="baseName"/> or "baseName (n)" so siblings have distinct names.</summary>
    public string UniqueName(string baseName, string? parentId)
    {
        var names = GetChildren(parentId).Select(o => o.Name).ToHashSet();
        if (!names.Contains(baseName)) return baseName;
        for (int i = 1; ; i++)
        {
            var n = $"{baseName} ({i})";
            if (!names.Contains(n)) return n;
        }
    }
}
