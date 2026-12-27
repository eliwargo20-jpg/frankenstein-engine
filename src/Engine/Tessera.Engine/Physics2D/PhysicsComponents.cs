using System.Numerics;
using Tessera.EntityComponentSystem;

namespace Tessera.Physics2D;

/// <summary>How a body participates in the simulation.</summary>
public enum BodyType2D
{
    /// <summary>Moved by gravity, forces and collisions.</summary>
    Dynamic,
    /// <summary>Moved only by setting velocity/position; pushes and carries dynamic bodies, ignores gravity and collisions.</summary>
    Kinematic,
    /// <summary>Never moves (walls, ground). Objects with only a collider and no Rigidbody2D are also static.</summary>
    Static,
}

/// <summary>
/// Makes an object part of the 2D physics simulation. Needs a BoxCollider2D or CircleCollider2D on the same object to
/// collide. Simulated by Box2D, which moves the object's Transform (x/y position, and its z rotation when
/// <see cref="CanRotate"/> is on or the body is Kinematic).
/// </summary>
[ComponentInfo("Rigidbody2D", Category = "Physics 2D",
    Description = "Simulates the object with 2D physics (gravity, velocity, collisions). Needs a collider on the same object. Turn on 'canRotate' to let it tip over and roll.")]
public sealed class Rigidbody2D : Component
{
    [Property("Dynamic (gravity + collisions), Kinematic (moved by velocity only) or Static.")]
    public BodyType2D BodyType { get; set; } = BodyType2D.Dynamic;

    [Property("Mass in kilograms. Affects impulses and pushing.", Min = 0.0001)]
    public float Mass { get; set; } = 1f;

    [Property("Multiplier for world gravity. 0 = no gravity (top-down games).")]
    public float GravityScale { get; set; } = 1f;

    [Property("Linear drag: fraction of velocity removed per second (0 = none).", Min = 0)]
    public float LinearDamping { get; set; }

    [Property("Initial velocity in units per second.")]
    public Vector2 Velocity { get; set; }

    [Property("Extra-careful collision checks against other moving bodies, for very fast objects such as bullets. (Walls and floors are always checked carefully.)")]
    public bool Continuous { get; set; }

    [Property("Let bumps and pushes turn this object, so it can tip over and roll (crates, balls, wheels). Off: it stays upright, like a player character.")]
    public bool CanRotate { get; set; }

    [Property("Turning speed in degrees per second (counter-clockwise). Dynamic bodies need 'canRotate' to turn; Kinematic bodies always do.")]
    public float AngularVelocity { get; set; }

    [Property("Turning drag: how quickly spinning slows down by itself (0 = never).", Min = 0)]
    public float AngularDamping { get; set; }

    [Property("Let this object rest when it has come to a stop: it costs almost nothing until something bumps, pushes or moves it. Turn off only if it must be worked out in every step.")]
    public bool CanSleep { get; set; } = true;

    // ---- runtime state (not serialized) ------------------------------------------------------------------------

    /// <summary>Force accumulated this step (cleared after each physics step).</summary>
    public Vector2 AccumulatedForce { get; internal set; }

    /// <summary>Torque (twisting force, counter-clockwise positive) accumulated this step.</summary>
    public float AccumulatedTorque { get; internal set; }

    /// <summary>True when the body touched a surface whose normal points mostly up during the last step.</summary>
    public bool IsGrounded { get; set; }

    /// <summary>True while the body rests: it lies still, and the simulation skips it until something touches or changes it.</summary>
    public bool IsAsleep { get; internal set; }

    /// <summary>Normal of the ground contact during the last step (zero if not grounded).</summary>
    public Vector2 GroundNormal { get; set; }

    /// <summary>Adds a continuous force (units·kg/s²) for the next physics step.</summary>
    public void AddForce(Vector2 force) => AccumulatedForce += force;

    /// <summary>Instantly changes velocity by impulse / mass.</summary>
    public void AddImpulse(Vector2 impulse) => Velocity += impulse / MathF.Max(Mass, 0.0001f);

    /// <summary>Adds a twisting force for the next physics step (counter-clockwise positive). Needs <see cref="CanRotate"/>.</summary>
    public void AddTorque(float torque) => AccumulatedTorque += torque;

    /// <summary>
    /// Lets the body fall through the one-way platforms it is standing on right now (press down to drop off a
    /// platform). It lands on the next one below as usual.
    /// </summary>
    public void DropThroughPlatforms() => DropRequested = true;

    /// <summary>Set by <see cref="DropThroughPlatforms"/>; the physics world clears it on its next step.</summary>
    internal bool DropRequested { get; set; }

    /// <summary>Clears accumulated force and torque (called by the physics world after integrating).</summary>
    public void ClearForces()
    {
        AccumulatedForce = Vector2.Zero;
        AccumulatedTorque = 0;
    }
}

/// <summary>Common collider settings.</summary>
public abstract class Collider2D : Component
{
    [Property("Offset of the shape from the object's position, in local units.")]
    public Vector2 Offset { get; set; }

    [Property("Triggers detect overlaps (OnTrigger callbacks) but don't block movement.")]
    public bool IsTrigger { get; set; }

    [Property("Collision layer 0-31. Used with layer masks in raycasts and queries.", Min = 0, Max = 31)]
    public int Layer { get; set; }

    [Property("Surface friction 0..1 (0 = ice).", Min = 0, Max = 1)]
    public float Friction { get; set; } = 0.2f;

    [Property("Bounciness 0..1 (0 = no bounce, 1 = perfectly elastic).", Min = 0, Max = 1)]
    public float Bounciness { get; set; }

    [Property("Platform: things can jump up through it from below and land on top (its top is the object's up side).")]
    public bool OneWay { get; set; }
}

/// <summary>Box collider, scaled by the object's world scale and turned with the object.</summary>
[ComponentInfo("BoxCollider2D", Category = "Physics 2D",
    Description = "Box collision shape. Size is scaled by the object's scale and the box turns with the object.")]
public sealed class BoxCollider2D : Collider2D
{
    [Property("Box width and height in local units.")]
    public Vector2 Size { get; set; } = Vector2.One;
}

/// <summary>Circle collider (radius scaled by the larger of the object's x/y world scale).</summary>
[ComponentInfo("CircleCollider2D", Category = "Physics 2D",
    Description = "Circle collision shape. Radius is scaled by the object's largest x/y scale.")]
public sealed class CircleCollider2D : Collider2D
{
    [Property("Radius in local units.", Min = 0.0001)]
    public float Radius { get; set; } = 0.5f;
}

/// <summary>
/// A box with fully rounded ends (a pill), scaled by the object's world scale and turned with it. The longer side of
/// <see cref="Size"/> is the capsule's length; the shorter side is its thickness.
/// </summary>
[ComponentInfo("CapsuleCollider2D", Category = "Physics 2D",
    Description = "Pill-shaped collision shape with round ends. Good for characters: it slides over bumps and steps instead of catching on them.")]
public sealed class CapsuleCollider2D : Collider2D
{
    [Property("Width and height in local units. The longer side is the length, the shorter side the thickness.")]
    public Vector2 Size { get; set; } = new(1, 2);
}

/// <summary>
/// Any outline of points (in the object's own units, either winding), scaled by the object's world scale and turned
/// with it. Dents are fine: the outline is split into convex pieces for the physics. It must not cross itself.
/// </summary>
[ComponentInfo("PolygonCollider2D", Category = "Physics 2D",
    Description = "Collision shape with any outline you like (slopes, rocks, ramps). Give at least 3 points; the outline must not cross itself.")]
public sealed class PolygonCollider2D : Collider2D
{
    private Vector2[] _points = [new(-0.5f, -0.5f), new(0.5f, -0.5f), new(0, 0.5f)];

    [Property("The outline's corners, in order around the shape (in local units).")]
    public Vector2[] Points
    {
        get => _points;
        set => _points = value ?? [];
    }

    /// <summary>Convex pieces worked out for the last scale used (rebuilt when the points or the scale change).</summary>
    internal PolygonPieces2D? Pieces;
}
