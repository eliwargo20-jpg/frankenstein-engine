using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;

namespace Tessera.Physics2D;

/// <summary>
/// Base of the 2D joints. A joint sits on an object with a Dynamic or Kinematic <see cref="Rigidbody2D"/> and ties it to
/// <see cref="ConnectedBody"/>, or to a fixed point in the world when that is empty (or names an object without a moving
/// body). Box2D enforces it during the physics step. Anchors are in the object's own units (scaled and turned with it).
/// </summary>
/// <remarks>
/// The joint is made the first time physics sees it and remembers where both ends sit on their bodies. Changing a
/// setting (motor, limits, length, stiffness) applies it to the existing joint; changing which object it connects to or
/// moving an anchor makes it again from where the objects are at that moment.
/// </remarks>
public abstract class Joint2D : Component
{
    [Property("The object this one is joined to. Empty: it is pinned to the world instead.")]
    public EntityRef ConnectedBody { get; set; }

    [Property("Where the joint holds this object, in its own units (0, 0 = its middle).")]
    public Vector2 Anchor { get; set; }

    [Property("Let the two joined objects still bump into each other.")]
    public bool CollideConnected { get; set; }

    [Property("Pulling force that breaks the joint (0 = it never breaks).", Min = 0)]
    public float BreakForce { get; set; }

    /// <summary>True once the joint broke (<see cref="BreakForce"/> was exceeded). It stays broken until <see cref="Repair"/>.</summary>
    public bool IsBroken { get; internal set; }

    /// <summary>Force the joint applied in the last physics step (0 before it exists).</summary>
    public float CurrentForce { get; internal set; }

    /// <summary>Makes a broken joint hold again, from where the objects are now.</summary>
    public void Repair()
    {
        IsBroken = false;
        Revision++;
    }

    /// <summary>Bumped when the joint must be made again from where the objects are now.</summary>
    internal int Revision { get; private set; }

    /// <summary>Asks physics to make the joint again from where the objects are now (after a script moved them).</summary>
    public void Reattach() => Revision++;

    /// <summary>A beginner-friendly name for messages ("hinge").</summary>
    internal abstract string Noun { get; }
}

/// <summary>A pin the object swings around, like a door hinge, a pendulum or a wheel on an axle.</summary>
[ComponentInfo("HingeJoint2D", Category = "Physics 2D", AllowMultiple = true,
    Description = "Pins this object at a point so it can only swing around it (doors, pendulums, wheels). Needs a Rigidbody2D with 'canRotate' on.")]
public sealed class HingeJoint2D : Joint2D
{
    [Property("Turn the hinge by itself, like an engine (wheels, fans, windmills).")]
    public bool UseMotor { get; set; }

    [Property("Motor speed in degrees per second (counter-clockwise).")]
    public float MotorSpeed { get; set; } = 90f;

    [Property("How strongly the motor can turn (twisting force).", Min = 0)]
    public float MaxMotorTorque { get; set; } = 100f;

    [Property("Only let it swing between 'lowerAngle' and 'upperAngle'.")]
    public bool UseLimits { get; set; }

    [Property("Smallest angle in degrees, measured from where it started (negative = clockwise).")]
    public float LowerAngle { get; set; } = -45f;

    [Property("Largest angle in degrees, measured from where it started.")]
    public float UpperAngle { get; set; } = 45f;

    /// <summary>The hinge's angle in degrees from where it started (counter-clockwise), as of the last physics step.</summary>
    public float CurrentAngle { get; internal set; }

    internal override string Noun => "hinge";
}

/// <summary>Keeps two points a set distance apart: a stick, a rope or a spring.</summary>
[ComponentInfo("DistanceJoint2D", Category = "Physics 2D", AllowMultiple = true,
    Description = "Keeps two points a set distance apart, like a stick, a rope or a spring.")]
public sealed class DistanceJoint2D : Joint2D
{
    [Property("The point it is tied to: on the connected object (in its units), or in the world when there is none.")]
    public Vector2 ConnectedAnchor { get; set; }

    [Property("Distance to keep (0 = the distance when the game starts).", Min = 0)]
    public float Length { get; set; }

    [Property("Rope: it can go slack and get shorter, but never longer than 'length'.")]
    public bool Rope { get; set; }

    [Property("Springiness in bounces per second (0 = stiff like a stick).", Min = 0)]
    public float Spring { get; set; }

    [Property("How quickly the spring stops bouncing (0 = never, 1 = right away).", Min = 0)]
    public float Damping { get; set; } = 0.5f;

    internal override string Noun => "distance joint";
}

/// <summary>Glues two objects together so they move and turn as one.</summary>
[ComponentInfo("FixedJoint2D", Category = "Physics 2D", AllowMultiple = true,
    Description = "Glues this object to another (or to the world) so they move and turn as one. Set 'breakForce' to let it snap off.")]
public sealed class FixedJoint2D : Joint2D
{
    [Property("Give in a little, like a spring, in bounces per second (0 = completely stiff).", Min = 0)]
    public float Spring { get; set; }

    [Property("How quickly the springy glue stops wobbling (0 = never, 1 = right away).", Min = 0)]
    public float Damping { get; set; } = 0.5f;

    internal override string Noun => "fixed joint";
}

/// <summary>Lets the object slide along one line only, like a lift, a piston or a drawer.</summary>
[ComponentInfo("SliderJoint2D", Category = "Physics 2D", AllowMultiple = true,
    Description = "Lets this object slide along one line only (lifts, pistons, drawers). It doesn't turn.")]
public sealed class SliderJoint2D : Joint2D
{
    [Property("Direction of the line in degrees, turned with the object (0 = right, 90 = up).")]
    public float Angle { get; set; }

    [Property("Only let it slide between 'lowerLimit' and 'upperLimit'.")]
    public bool UseLimits { get; set; }

    [Property("How far it may slide backwards from where it started (negative number).")]
    public float LowerLimit { get; set; } = -2f;

    [Property("How far it may slide forwards from where it started.")]
    public float UpperLimit { get; set; } = 2f;

    [Property("Push it along the line by itself, like an engine.")]
    public bool UseMotor { get; set; }

    [Property("Motor speed in units per second along the line.")]
    public float MotorSpeed { get; set; } = 1f;

    [Property("How strongly the motor can push.", Min = 0)]
    public float MaxMotorForce { get; set; } = 100f;

    /// <summary>How far it has slid from where it started, as of the last physics step.</summary>
    public float CurrentPosition { get; internal set; }

    internal override string Noun => "slider";
}
