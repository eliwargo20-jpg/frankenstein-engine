using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics2D;

/// <summary>Information about a collision or trigger contact, passed to OnCollision*/OnTrigger* callbacks.</summary>
public sealed class Collision2D
{
    /// <summary>The other object involved.</summary>
    public required GameObject Other { get; init; }
    /// <summary>The other object's collider (or the component that provided a static collider, e.g. a Tilemap).</summary>
    public required Component OtherCollider { get; init; }
    /// <summary>This object's collider involved in the contact.</summary>
    public Component? ThisCollider { get; init; }
    /// <summary>Contact normal pointing from the other object towards this object.</summary>
    public Vector2 Normal { get; init; }
    /// <summary>Approximate world-space contact point.</summary>
    public Vector2 Point { get; init; }
    /// <summary>Velocity of this body relative to the other at the time of contact.</summary>
    public Vector2 RelativeVelocity { get; init; }
    /// <summary>True when either collider is a trigger (no physical response).</summary>
    public bool IsTrigger { get; init; }
}

/// <summary>Result of a raycast.</summary>
public readonly record struct RaycastHit2D(GameObject Object, Component Collider, Vector2 Point, Vector2 Normal, float Distance);

/// <summary>
/// An axis-aligned static box contributed by a non-collider component (e.g. solid tilemap cells). Coordinates are world
/// space. The physics world treats it like a static BoxCollider2D owned by <see cref="Owner"/>.
/// </summary>
public readonly record struct StaticCollider2D(Vector2 Center, Vector2 Size, Component Owner, bool IsTrigger = false, int Layer = 0);

/// <summary>Implemented by components that contribute static collision geometry (tilemaps).</summary>
public interface IStaticColliderProvider2D
{
    /// <summary>Appends this component's world-space static boxes to <paramref name="output"/>.</summary>
    void GetStaticColliders(Scene scene, List<StaticCollider2D> output);
}

/// <summary>
/// The 2D physics world for a playing scene. Implemented by <c>PhysicsWorld2D</c>. Colliders, bodies and static providers
/// are discovered from the scene, so objects can be added or removed at any time.
/// </summary>
public interface IPhysicsWorld2D
{
    /// <summary>World gravity in units/s² (default from project settings, e.g. [0, -20]).</summary>
    Vector2 Gravity { get; set; }

    /// <summary>Advances the simulation by one fixed step: integrate forces, resolve collisions, fire callbacks.</summary>
    void Step(float fixedDeltaTime);

    /// <summary>Casts a ray; returns the closest hit within <paramref name="maxDistance"/>, ignoring triggers and <paramref name="ignore"/>.</summary>
    RaycastHit2D? Raycast(Vector2 origin, Vector2 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null);

    /// <summary>Objects whose colliders overlap the given world-space box.</summary>
    IReadOnlyList<GameObject> OverlapBox(Vector2 center, Vector2 size, int layerMask = -1, bool includeTriggers = false);

    /// <summary>Objects whose colliders overlap the given world-space circle.</summary>
    IReadOnlyList<GameObject> OverlapCircle(Vector2 center, float radius, int layerMask = -1, bool includeTriggers = false);
}
