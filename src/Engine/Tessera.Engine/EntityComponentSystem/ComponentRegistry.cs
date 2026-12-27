using System.Numerics;
using System.Reflection;
using Tessera.AssetManagement;
using Tessera.Core;

namespace Tessera.EntityComponentSystem;

/// <summary>Value kinds a component property can have. Each maps to one JSON representation.</summary>
public enum PropertyKind
{
    /// <summary>JSON number.</summary>
    Float,
    /// <summary>JSON integer.</summary>
    Int,
    /// <summary>JSON true/false.</summary>
    Bool,
    /// <summary>JSON string.</summary>
    String,
    /// <summary>JSON array [x, y].</summary>
    Vector2,
    /// <summary>JSON array [x, y, z].</summary>
    Vector3,
    /// <summary>JSON string "#RRGGBB" or "#RRGGBBAA".</summary>
    Color,
    /// <summary>JSON string asset id, or null.</summary>
    Asset,
    /// <summary>JSON string object id in the same scene, or null.</summary>
    Entity,
    /// <summary>JSON string, one of the enum names.</summary>
    Enum,
    /// <summary>JSON array of whole numbers, e.g. tile indices [0, 1, -1].</summary>
    IntList,
    /// <summary>JSON array of [x, y] points, e.g. a polygon outline [[0, 0], [1, 0], [0, 1]].</summary>
    PointList,
    /// <summary>JSON object with numbers, colors and switches by name, e.g. { "size": 2, "color": "#FF0000" }.</summary>
    EffectValues,
    /// <summary>JSON object with start values of block variables by name, e.g. { "health": 30, "drops": ["coin"] }.</summary>
    ScriptValues,
}

/// <summary>Metadata for one serialized component property.</summary>
public sealed class PropertyDescriptor
{
    /// <summary>The editor offers several lines for this text.</summary>
    public bool Multiline { get; }
    internal PropertyDescriptor(PropertyInfo info, PropertyKind kind, PropertyAttribute attr)
    {
        Info = info;
        Kind = kind;
        Name = char.ToLowerInvariant(info.Name[0]) + info.Name[1..];
        DisplayName = info.Name;
        Description = attr.Description;
        AssetType = attr.AssetType;
        Min = double.IsNaN(attr.Min) ? null : attr.Min;
        Max = double.IsNaN(attr.Max) ? null : attr.Max;
        Multiline = attr.Multiline;
        EnumNames = kind == PropertyKind.Enum ? Enum.GetNames(info.PropertyType) : [];
    }

    /// <summary>JSON key (camelCase).</summary>
    public string Name { get; }
    /// <summary>Label shown in the inspector.</summary>
    public string DisplayName { get; }
    public string Description { get; }
    public PropertyKind Kind { get; }
    public AssetType AssetType { get; }
    public double? Min { get; }
    public double? Max { get; }
    /// <summary>Allowed values when <see cref="Kind"/> is <see cref="PropertyKind.Enum"/>.</summary>
    public IReadOnlyList<string> EnumNames { get; }
    public PropertyInfo Info { get; }
    public Type ClrType => Info.PropertyType;

    public object? GetValue(Component c) => Info.GetValue(c);
    public void SetValue(Component c, object? value) => Info.SetValue(c, value);
}

/// <summary>Metadata for a registered component type.</summary>
public sealed class ComponentDescriptor
{
    internal ComponentDescriptor(Type type, ComponentInfoAttribute info, IReadOnlyList<PropertyDescriptor> props)
    {
        ClrType = type;
        Name = info.Name;
        Description = info.Description;
        Category = info.Category;
        AllowMultiple = info.AllowMultiple;
        Required = info.Required;
        Properties = props;
    }

    public string Name { get; }
    public string Description { get; }
    public string Category { get; }
    public bool AllowMultiple { get; }
    public bool Required { get; }
    public Type ClrType { get; }
    public IReadOnlyList<PropertyDescriptor> Properties { get; }

    public PropertyDescriptor? FindProperty(string jsonName) =>
        Properties.FirstOrDefault(p => p.Name == jsonName);

    /// <summary>Creates a new instance with default property values.</summary>
    public Component Create() => (Component)Activator.CreateInstance(ClrType)!;
}

/// <summary>
/// Registry of all component types known to the engine. Built-in components are registered automatically; plugins and
/// user code register their own types. Serialization, validation, the inspector and documentation are all driven
/// from this registry.
/// </summary>
public sealed class ComponentRegistry
{
    private readonly Dictionary<string, ComponentDescriptor> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, ComponentDescriptor> _byType = new();
    private readonly object _lock = new();

    /// <summary>The process-wide registry, pre-populated with built-in components.</summary>
    public static ComponentRegistry Default { get; } = CreateWithBuiltIns();

    /// <summary>
    /// Creates a registry containing only the built-in components. This is also the single engine start-up hook: it
    /// registers process-wide extensions of the built-in modules (currently the animation clip indexer of the asset
    /// database). The CLI, runtime, editor and tests all reach it through <see cref="Default"/> or by calling it
    /// directly, so no host needs its own initialization call. Everything registered here is idempotent.
    /// </summary>
    public static ComponentRegistry CreateWithBuiltIns()
    {
        var r = new ComponentRegistry();
        r.Register<Transform>();
        r.Register<SpriteRenderer>();
        r.Register<Rendering2D.TextRenderer>();
        r.Register<Camera>();
        r.Register<Physics2D.Rigidbody2D>();
        r.Register<Physics2D.BoxCollider2D>();
        r.Register<Physics2D.CircleCollider2D>();
        r.Register<Physics2D.CapsuleCollider2D>();
        r.Register<Physics2D.PolygonCollider2D>();
        r.Register<Physics2D.HingeJoint2D>();
        r.Register<Physics2D.DistanceJoint2D>();
        r.Register<Physics2D.FixedJoint2D>();
        r.Register<Physics2D.SliderJoint2D>();
        r.Register<Tilemaps.Tilemap>();
        r.Register<Particles.ParticleEmitter2D>();
        r.Register<Particles.ParticleSystem2D>();
        Animation.AnimationModule.Initialize(r); // SpriteAnimator + AssetDatabase document indexer for Animations/*.anim.json
        Gameplay.GameplayComponents.RegisterAll(r);
        UI.UiModule.Initialize(r); // buttons, labels, bars … on the screen
        VisualScripting.VisualScriptingModule.Initialize(r); // VisualScript + document indexer for VisualScripts/*.blocks.json
        r.Register<Audio.AudioSource>();
        r.Register<Audio.AudioListener>();
        r.Register<Rendering3D.MeshRenderer>();
        r.Register<Rendering3D.AttachToModel>();
        r.Register<Rendering3D.Light>();
        r.Register<Physics3D.Rigidbody3D>();
        r.Register<Physics3D.BoxCollider3D>();
        r.Register<Physics3D.SphereCollider3D>();
        r.Register<Physics3D.CapsuleCollider3D>();
        r.Register<Physics3D.ModelCollider3D>();
        r.Register<Physics3D.CharacterController3D>();
        r.Register<Physics3D.CameraFollow3D>();
        r.Register<Physics3D.FirstPersonCamera>();
        r.Register<Navigation.PathWalker>();
        return r;
    }

    /// <summary>All registered component descriptors, ordered by category then name.</summary>
    public IReadOnlyList<ComponentDescriptor> All
    {
        get { lock (_lock) return _byName.Values.OrderBy(d => d.Category).ThenBy(d => d.Name).ToList(); }
    }

    /// <summary>Registers a component type. Throws if the type is malformed or the name is taken by another type.</summary>
    public ComponentDescriptor Register<T>() where T : Component, new() => Register(typeof(T));

    /// <summary>Registers a component type (non-generic form, used by plugin loaders).</summary>
    public ComponentDescriptor Register(Type type)
    {
        if (!typeof(Component).IsAssignableFrom(type) || type.IsAbstract)
            throw new ArgumentException($"{type.FullName} must be a non-abstract subclass of Component.");
        if (type.GetConstructor(Type.EmptyTypes) is null)
            throw new ArgumentException($"{type.FullName} needs a public parameterless constructor.");
        var info = type.GetCustomAttribute<ComponentInfoAttribute>()
                   ?? throw new ArgumentException($"{type.FullName} is missing [ComponentInfo(\"Name\")].");
        if (!Ids.IsValid(info.Name))
            throw new ArgumentException($"Component name '{info.Name}' must match {Ids.Pattern}.");

        var props = new List<PropertyDescriptor>();
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attr = p.GetCustomAttribute<PropertyAttribute>();
            if (attr is null) continue;
            if (!p.CanRead || !p.CanWrite || p.SetMethod?.IsPublic != true)
                throw new ArgumentException($"{type.Name}.{p.Name} is marked [Property] but is not publicly readable and writable.");
            if (p.Name is "Type" or "Id")
                throw new ArgumentException($"{type.Name}.{p.Name}: a [Property] cannot be named '{p.Name}' because \"{char.ToLowerInvariant(p.Name[0]) + p.Name[1..]}\" is reserved in scene files. Rename it (e.g. '{type.Name}{p.Name}').");
            var kind = KindOf(p.PropertyType)
                       ?? throw new ArgumentException($"{type.Name}.{p.Name} has unsupported type {p.PropertyType.Name}. Supported: float, int, bool, string, Vector2, Vector3, Color, AssetRef, EntityRef, enums, int[].");
            props.Add(new PropertyDescriptor(p, kind, attr));
        }

        var desc = new ComponentDescriptor(type, info, props);
        lock (_lock)
        {
            if (_byName.TryGetValue(info.Name, out var existing))
            {
                if (existing.ClrType == type) return existing;
                throw new InvalidOperationException($"Component name '{info.Name}' is already registered by {existing.ClrType.FullName}.");
            }
            _byName[info.Name] = desc;
            _byType[type] = desc;
        }
        return desc;
    }

    /// <summary>Removes the types matching <paramref name="predicate"/> (used when C# scripts are recompiled). Returns the count.</summary>
    public int Unregister(Func<Type, bool> predicate)
    {
        lock (_lock)
        {
            var remove = _byType.Keys.Where(predicate).ToList();
            foreach (var t in remove)
            {
                _byName.Remove(_byType[t].Name);
                _byType.Remove(t);
            }
            return remove.Count;
        }
    }

    public ComponentDescriptor? Get(string name)
    {
        lock (_lock) return _byName.GetValueOrDefault(name);
    }

    public ComponentDescriptor? GetDescriptor(Type type)
    {
        lock (_lock) return _byType.GetValueOrDefault(type);
    }

    public ComponentDescriptor? GetDescriptor<T>() where T : Component => GetDescriptor(typeof(T));

    private static PropertyKind? KindOf(Type t)
    {
        if (t == typeof(float) || t == typeof(double)) return PropertyKind.Float;
        if (t == typeof(int)) return PropertyKind.Int;
        if (t == typeof(bool)) return PropertyKind.Bool;
        if (t == typeof(string)) return PropertyKind.String;
        if (t == typeof(Vector2)) return PropertyKind.Vector2;
        if (t == typeof(Vector3)) return PropertyKind.Vector3;
        if (t == typeof(Color)) return PropertyKind.Color;
        if (t == typeof(AssetRef)) return PropertyKind.Asset;
        if (t == typeof(EntityRef)) return PropertyKind.Entity;
        if (t.IsEnum) return PropertyKind.Enum;
        if (t == typeof(int[])) return PropertyKind.IntList;
        if (t == typeof(Vector2[])) return PropertyKind.PointList;
        if (t == typeof(Particles.EffectValues)) return PropertyKind.EffectValues;
        if (t == typeof(VisualScripting.ScriptValues)) return PropertyKind.ScriptValues;
        return null;
    }
}
