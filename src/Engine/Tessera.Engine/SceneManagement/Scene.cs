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

    /// <summary>What the scene file holds that could not be read, such as damaged objects. It is written back as it was.</summary>
    internal Serialization.KeptJson? Kept { get; set; }

    /// <summary>Runtime services while the scene is playing (set by the runtime); null in the editor. Not serialized.</summary>
    public GameServices? Services { get; set; }

    /// <summary>All objects in hierarchy-independent storage order.</summary>
    public IReadOnlyList<GameObject> Objects => _objects;

    public GameObject? Find(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    /// <summary>The first object with this name.</summary>
    public GameObject? FindByName(string name)
    {
        BuildIndex();
        return _byName.TryGetValue(name, out var found) ? found.First : null;
    }

    /// <summary>
    /// All objects with this tag (upper and lower case are the same), also switched-off ones. The list changes when objects
    /// appear or disappear: copy it before doing either while going through it.
    /// </summary>
    public IReadOnlyList<GameObject> FindByTag(string tag)
    {
        BuildIndex();
        return _byTag.TryGetValue(tag, out var found) ? found : [];
    }

    // Names and tags are looked up many times a frame by block scripts, so they are kept in an index. Adding an object and
    // removing one with a name of its own keep it up to date; everything else makes the next search build it again.
    private readonly Dictionary<string, (GameObject First, int Count)> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GameObject>> _byTag = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _copyNumbers = new(StringComparer.Ordinal);
    private bool _indexed;

    internal void ForgetIndex()
    {
        _indexed = false;
        _nearby?.Forget();
    }

    private NearbySearch? _nearby;

    /// <summary>Finds objects with a tag near a place.</summary>
    internal NearbySearch Nearby => _nearby ??= new NearbySearch(this);

    private void BuildIndex()
    {
        if (_indexed) return;
        _byName.Clear();
        foreach (var list in _byTag.Values) list.Clear();
        foreach (var o in _objects) Index(o);
        _indexed = true;
    }

    private void Index(GameObject o)
    {
        _byName[o.Name] = _byName.TryGetValue(o.Name, out var same) ? (same.First, same.Count + 1) : (o, 1);
        if (o.Tag.Length == 0) return;
        if (!_byTag.TryGetValue(o.Tag, out var list)) _byTag[o.Tag] = list = [];
        list.Add(o);
    }

    private void Unindex(GameObject o)
    {
        if (!_indexed) return;
        if (_byName.TryGetValue(o.Name, out var same) && same.Count > 1) { _indexed = false; return; }
        _byName.Remove(o.Name);
        if (o.Tag.Length > 0 && _byTag.TryGetValue(o.Tag, out var list)) list.Remove(o);
    }

    /// <summary>Goes up whenever an object or component is removed, so the runtime knows when to clean up.</summary>
    public long Removals { get; private set; }

    internal void CountRemoval() { Removals++; Changes++; }

    /// <summary>
    /// Goes up whenever objects or components appear, disappear, change places or are switched on or off, so that lists made from the scene
    /// are only made again when they have to be.
    /// </summary>
    public long Changes { get; private set; }

    internal void CountChange() => Changes++;

    /// <summary>"name (n)" that no object has, without looking at all of them. For copies made while the game runs.</summary>
    internal string CopyName(string name)
    {
        BuildIndex();
        int n = _copyNumbers.GetValueOrDefault(name);
        string made;
        do made = $"{name} ({++n})"; while (_byName.ContainsKey(made));
        _copyNumbers[name] = n;
        return made;
    }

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

    /// <summary>
    /// Several objects, each followed by its descendants like <see cref="GetDescendants"/> gives them, without repeating any.
    /// Quick for many objects: the children are looked up once.
    /// </summary>
    public List<GameObject> WithDescendants(IEnumerable<GameObject> objects)
    {
        var children = _objects.Where(o => o.ParentId is not null).ToLookup(o => o.ParentId!);
        var result = new List<GameObject>();
        var seen = new HashSet<GameObject>();
        var stack = new Stack<GameObject>();
        foreach (var top in objects)
        {
            stack.Push(top);
            while (stack.Count > 0)
            {
                var o = stack.Pop();
                if (!seen.Add(o)) continue;
                result.Add(o);
                foreach (var c in children[o.Id].Reverse()) stack.Push(c);
            }
        }
        return result;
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
        Changes++;
        if (index < 0 || index >= _objects.Count)
        {
            _objects.Add(obj);
            if (_indexed) Index(obj);
            _nearby?.Added(obj);
        }
        else
        {
            _objects.Insert(index, obj);
            ForgetIndex();
        }
    }

    /// <summary>Adds an object keeping its ParentId as-is (used by the deserializer, which validates afterwards).</summary>
    internal bool AddRaw(GameObject obj, string? parentId)
    {
        if (_byId.ContainsKey(obj.Id)) return false;
        obj.ParentId = parentId;
        obj.Scene = this;
        _byId[obj.Id] = obj;
        _objects.Add(obj);
        Changes++;
        if (_indexed) Index(obj);
        _nearby?.Added(obj);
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
            Unindex(o);
            _nearby?.Removed(o);
            o.Scene = null;
        }
        CountRemoval();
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
        _nearby?.Forget();
        Changes++;
    }

    /// <summary>Moves an object to a new position in storage order (controls sibling order).</summary>
    public void MoveInOrder(string id, int newIndex)
    {
        var obj = Find(id);
        if (obj is null) return;
        _objects.Remove(obj);
        _objects.Insert(Math.Clamp(newIndex, 0, _objects.Count), obj);
        ForgetIndex();
        Changes++;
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
        var below = obj;
        for (var p = Find(obj.ParentId); p is not null && guard-- > 0; p = Find(p.ParentId))
        {
            if (below.Anchor is { } anchor) m *= anchor.PlaceOn(p);
            m *= p.Transform?.LocalMatrix ?? Matrix4x4.Identity;
            below = p;
        }
        return m;
    }

    /// <summary>
    /// What the object's own position, rotation and scale are relative to: its parent, or the place on the parent that it is attached to.
    /// Identity for an object without a parent.
    /// </summary>
    public Matrix4x4 GetParentMatrix(GameObject obj)
    {
        if (Find(obj.ParentId) is not { } parent) return Matrix4x4.Identity;
        var m = GetWorldMatrix(parent);
        return obj.Anchor is { } anchor ? anchor.PlaceOn(parent) * m : m;
    }

    /// <summary>
    /// The object that carries this one: the parent of whatever is attached (to a hand, for example), when this object is that or is inside
    /// of it. Null for everything else.
    /// </summary>
    internal GameObject? CarrierOf(GameObject obj)
    {
        GameObject? carrier = null;
        int guard = _objects.Count;
        for (var o = obj; o.ParentId is not null && guard-- > 0;)
        {
            if (Find(o.ParentId) is not { } parent) break;
            if (o.Anchor is not null) carrier = parent;
            o = parent;
        }
        return carrier;
    }

    /// <summary>True for the object itself and for everything inside it.</summary>
    internal bool IsInside(GameObject obj, GameObject container)
    {
        int guard = _objects.Count + 1;
        for (var o = obj; o is not null && guard-- > 0; o = Find(o.ParentId)) if (o == container) return true;
        return false;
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
