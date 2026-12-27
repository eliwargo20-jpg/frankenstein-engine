using Tessera.AssetManagement;

namespace Tessera.EntityComponentSystem;

/// <summary>
/// Base class of every component. Components hold data (public properties marked with <see cref="PropertyAttribute"/>)
/// and optional behaviour (the lifecycle methods). Components are attached to exactly one <see cref="GameObject"/>.
/// </summary>
/// <remarks>
/// To create a custom component: derive from <see cref="Component"/>, add <see cref="ComponentInfoAttribute"/>, mark
/// serialized properties with <see cref="PropertyAttribute"/>, and register the type with
/// <see cref="ComponentRegistry.Register{T}"/> (plugins do this from their entry point). The editor inspector,
/// serializer, validator, JSON schema and CLI all read the same metadata, so no other code is needed.
/// </remarks>
public abstract class Component
{
    /// <summary>Stable id of this component instance, unique within its scene.</summary>
    public string Id { get; set; } = Core.Ids.New();

    /// <summary>
    /// Position of this component in its object's "components" array in the scene file it was loaded from (-1 when it
    /// was created in code). Validation uses it so JSON paths point at the right entry even when the loader skipped some.
    /// </summary>
    public int SourceIndex { get; internal set; } = -1;

    /// <summary>What the scene file says about this component that could not be read. It is written back as it was.</summary>
    internal Serialization.KeptJson? Kept { get; set; }

    /// <summary>The object this component is attached to.</summary>
    public GameObject? GameObject { get; internal set; }

    /// <summary>Which 2D physics callbacks this component has (worked out by the physics world the first time it asks).</summary>
    internal byte Listens = NotAsked;
    internal const byte NotAsked = 255;

    /// <summary>Registered type name (as used in JSON "type").</summary>
    public string TypeName => this is Scripting.MissingComponent m ? m.OriginalType : ComponentRegistry.Default.GetDescriptor(GetType())?.Name ?? GetType().Name;

    /// <summary>
    /// Runtime services (input, time, physics, assets) while the game is playing; null in the editor.
    /// </summary>
    public SceneManagement.GameServices? Game => GameObject?.Scene?.Services;

    /// <summary>Called once before the first update when the scene starts running.</summary>
    public virtual void OnStart() { }

    /// <summary>Called at a fixed rate (default 60 Hz) before each physics step. Use for physics-driven movement.</summary>
    public virtual void OnFixedUpdate(float fixedDeltaTime) { }

    /// <summary>Called every frame while the game is running and not paused.</summary>
    public virtual void OnUpdate(float deltaTime) { }

    /// <summary>Called every frame after all OnUpdate calls (camera follow, parallax).</summary>
    public virtual void OnLateUpdate(float deltaTime) { }

    /// <summary>Called when the component or its object is destroyed, or the scene unloads.</summary>
    public virtual void OnDestroy() { }

    /// <summary>A non-trigger collider on this object started touching another collider.</summary>
    public virtual void OnCollisionEnter2D(Physics2D.Collision2D collision) { }
    /// <summary>Contact continues (called every physics step while touching).</summary>
    public virtual void OnCollisionStay2D(Physics2D.Collision2D collision) { }
    /// <summary>Contact ended.</summary>
    public virtual void OnCollisionExit2D(Physics2D.Collision2D collision) { }
    /// <summary>A trigger overlap started (either collider is a trigger).</summary>
    public virtual void OnTriggerEnter2D(Physics2D.Collision2D other) { }
    /// <summary>Trigger overlap continues.</summary>
    public virtual void OnTriggerStay2D(Physics2D.Collision2D other) { }
    /// <summary>Trigger overlap ended.</summary>
    public virtual void OnTriggerExit2D(Physics2D.Collision2D other) { }

    /// <summary>Called when this object's solid 3D collider starts touching another one.</summary>
    public virtual void OnCollisionEnter3D(Physics3D.Collision3D collision) { }
    /// <summary>Called when a 3D collision contact ends.</summary>
    public virtual void OnCollisionExit3D(Physics3D.Collision3D collision) { }
    /// <summary>Called when a 3D trigger overlap starts (either collider is a trigger).</summary>
    public virtual void OnTriggerEnter3D(Physics3D.Collision3D other) { }
    /// <summary>Called when a 3D trigger overlap ends.</summary>
    public virtual void OnTriggerExit3D(Physics3D.Collision3D other) { }
}

/// <summary>Declares a component type's serialized name and editor metadata.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ComponentInfoAttribute(string name) : Attribute
{
    /// <summary>Name used in JSON ("type") and shown in the editor. Must be unique.</summary>
    public string Name { get; } = name;
    /// <summary>Human readable description (shown as tooltip, exported to AI docs).</summary>
    public string Description { get; init; } = "";
    /// <summary>Editor menu category, e.g. "Rendering", "2D", "Physics".</summary>
    public string Category { get; init; } = "General";
    /// <summary>Whether an object may hold several instances.</summary>
    public bool AllowMultiple { get; init; }
    /// <summary>Whether the component cannot be removed (Transform).</summary>
    public bool Required { get; init; }
}

/// <summary>Marks a public read/write property as serialized and editable.</summary>
[AttributeUsage(AttributeTargets.Property, Inherited = true)]
public sealed class PropertyAttribute(string description = "") : Attribute
{
    public string Description { get; } = description;
    /// <summary>For <see cref="Core.AssetRef"/> properties: the asset type the reference must point to.</summary>
    public AssetType AssetType { get; init; } = AssetType.Any;
    /// <summary>Optional minimum for numeric properties (NaN = none).</summary>
    public double Min { get; init; } = double.NaN;
    /// <summary>Optional maximum for numeric properties (NaN = none).</summary>
    public double Max { get; init; } = double.NaN;
    /// <summary>For text properties: the editor offers several lines.</summary>
    public bool Multiline { get; init; }
}
