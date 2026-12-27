using Tessera.Core;
using Tessera.SceneManagement;

namespace Tessera.EntityComponentSystem;

/// <summary>
/// An entity in a scene: a named container of components with an optional parent. Objects work in both 2D and 3D
/// scenes; which renderer draws them depends on their components.
/// </summary>
public sealed class GameObject
{
    private readonly List<Component> _components = [];

    public GameObject(string name = "GameObject", string? id = null)
    {
        Name = name;
        Id = id ?? Ids.New();
    }

    /// <summary>Stable id, unique within the scene.</summary>
    public string Id { get; set; }

    public string Name
    {
        get => _name;
        set { _name = value; Scene?.ForgetIndex(); }
    }

    private string _name = "";

    /// <summary>Inactive objects (and their children) are not updated or rendered.</summary>
    public bool Active
    {
        get => _active;
        set { if (_active == value) return; _active = value; Scene?.CountChange(); }
    }

    private bool _active = true;

    /// <summary>Free-form tag for grouping/lookup (e.g. "Player", "Enemy").</summary>
    public string Tag
    {
        get => _tag;
        set { _tag = value; Scene?.ForgetIndex(); }
    }

    private string _tag = "";

    /// <summary>Set when this object is part of a copy of a prefab: which prefab, which of its objects, and what was changed here.</summary>
    public Prefabs.PrefabLink? Prefab { get; set; }

    /// <summary>Position of this object in the scene file's "objects" array when loaded from disk (-1 when created in code).</summary>
    public int SourceIndex { get; internal set; } = -1;

    /// <summary>What the scene file says about this object that could not be read. It is written back as it was.</summary>
    internal Serialization.KeptJson? Kept { get; set; }

    /// <summary>Id of the parent object, or null for a root object. Change through <see cref="Scene.SetParent"/>.</summary>
    public string? ParentId { get; internal set; }

    /// <summary>Scene that owns this object.</summary>
    public Scene? Scene { get; internal set; }

    public IReadOnlyList<Component> Components => _components;

    /// <summary>The component that puts this object somewhere on its parent, such as in a hand. Almost always null.</summary>
    internal IParentAnchor? Anchor { get; private set; }

    /// <summary>The object's transform (null only for malformed data that validation reports).</summary>
    public Transform? Transform => _components.Count > 0 && _components[0] is Transform first ? first : GetComponent<Transform>();

    public T? GetComponent<T>() where T : Component
    {
        foreach (var c in _components) if (c is T t) return t;
        return null;
    }

    public IEnumerable<T> GetComponents<T>() where T : Component => _components.OfType<T>();

    /// <summary>Adds a component. Throws if the type does not allow multiple instances and one already exists.</summary>
    public T AddComponent<T>(T component) where T : Component
    {
        ArgumentNullException.ThrowIfNull(component);
        var desc = ComponentRegistry.Default.GetDescriptor(component.GetType());
        if (desc is { AllowMultiple: false } && _components.Any(c => c.GetType() == component.GetType()))
            throw new InvalidOperationException($"'{Name}' already has a {desc.Name}; it allows only one.");
        AddComponentUnchecked(component);
        return component;
    }

    public T AddComponent<T>() where T : Component, new() => AddComponent(new T());

    /// <summary>Adds without the uniqueness check. Used by the deserializer so it can report duplicates instead of throwing.</summary>
    internal void AddComponentUnchecked(Component component)
    {
        component.GameObject = this;
        _components.Add(component);
        if (component is IParentAnchor anchor) Anchor ??= anchor;
        if (component is IParentAnchor or EntityComponentSystem.Transform) Scene?.ForgetIndex(); // it is somewhere else now
        Scene?.CountChange();
    }

    /// <summary>Removes a component. Required components (Transform) cannot be removed.</summary>
    public bool RemoveComponent(Component component)
    {
        var desc = ComponentRegistry.Default.GetDescriptor(component.GetType());
        if (desc?.Required == true && _components.Count(c => c.GetType() == component.GetType()) <= 1)
            throw new InvalidOperationException($"{desc.Name} is required and cannot be removed.");
        if (!_components.Remove(component)) return false;
        component.GameObject = null;
        if (ReferenceEquals(Anchor, component)) Anchor = _components.OfType<IParentAnchor>().FirstOrDefault();
        if (component is IParentAnchor or EntityComponentSystem.Transform) Scene?.ForgetIndex();
        Scene?.CountRemoval();
        return true;
    }

    /// <summary>Moves a component to a new position in the component list (inspector order).</summary>
    public void MoveComponent(Component component, int newIndex)
    {
        if (!_components.Remove(component)) return;
        _components.Insert(Math.Clamp(newIndex, 0, _components.Count), component);
        Scene?.CountChange();
    }

    public override string ToString() => $"{Name} ({Id})";
}
