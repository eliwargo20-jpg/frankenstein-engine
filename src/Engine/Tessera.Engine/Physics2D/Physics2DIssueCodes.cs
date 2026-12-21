namespace Tessera.Physics2D;

/// <summary>
/// Stable validation codes of the 2D physics system (range TS1551-TS1599), reported by
/// <see cref="Physics2DValidation.Validate"/>. Codes never change meaning; new checks get new codes. Range checks that
/// the component metadata already enforces while loading (mass, radius, friction, bounciness, layer, damping) use the
/// shared code TS1210 and are not repeated here.
/// </summary>
public static class Physics2DIssueCodes
{
    /// <summary>warning: a Rigidbody2D has no collider (box, circle, capsule or polygon) on the same object, so it never collides.</summary>
    public const string RigidbodyWithoutCollider = "TS1551";
    /// <summary>error: a BoxCollider2D "size" has a zero, negative or non-finite component.</summary>
    public const string InvalidBoxSize = "TS1552";
    /// <summary>warning: an object with a collider has a zero x or y world scale, so its collider is ignored.</summary>
    public const string ZeroScaleCollider = "TS1553";
    /// <summary>warning: a Dynamic/Kinematic Rigidbody2D is a descendant of another Dynamic/Kinematic Rigidbody2D.</summary>
    public const string NestedRigidbody = "TS1554";
    /// <summary>info: a collider without its own Rigidbody2D sits under a moving body; it becomes part of that body (a compound shape).</summary>
    public const string ColliderUnderMovingBody = "TS1555";
    /// <summary>No longer reported (since 2026-12-20 colliders turn with their objects). Was: a collider's object is rotated.</summary>
    public const string RotationIgnored = "TS1556";
    /// <summary>warning: a collider is extremely large (over 100000 units) or far from the origin, which hurts precision.</summary>
    public const string HugeCollider = "TS1557";
    /// <summary>error: a physics property (velocity, offset, gravityScale, …) is not a finite number.</summary>
    public const string NonFiniteValue = "TS1558";
    /// <summary>info: "continuous" is set on a body that is not Dynamic, where it has no effect.</summary>
    public const string ContinuousHasNoEffect = "TS1559";
    /// <summary>warning: a non-trigger collider on a dynamic body overlaps static geometry at the start of the scene.</summary>
    public const string StartsOverlapping = "TS1560";
    /// <summary>warning: a joint is on an object without a Dynamic or Kinematic Rigidbody2D, so it holds nothing.</summary>
    public const string JointWithoutBody = "TS1561";
    /// <summary>warning: a joint's "connectedBody" names an object that is not in the scene.</summary>
    public const string JointTargetMissing = "TS1562";
    /// <summary>error: a joint is connected to its own object.</summary>
    public const string JointToItself = "TS1563";
    /// <summary>info: a hinge or slider holds a Dynamic body with "canRotate" off, so it can't swing.</summary>
    public const string JointBodyCannotTurn = "TS1564";
    /// <summary>error: a CapsuleCollider2D "size" has a zero, negative or non-finite component.</summary>
    public const string InvalidCapsuleSize = "TS1565";
    /// <summary>error: a PolygonCollider2D outline can't be used (fewer than 3 corners, no area, crosses itself, too many points or not finite).</summary>
    public const string InvalidPolygon = "TS1566";
    /// <summary>info: "oneWay" is set on a trigger, where it has no effect (triggers never block anything).</summary>
    public const string OneWayOnTrigger = "TS1567";
}
