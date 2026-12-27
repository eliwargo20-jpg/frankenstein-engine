using System.Numerics;
using Box2D.NET;
using static Box2D.NET.B2Bodies;

namespace Tessera.Physics2D;

/// <summary>
/// The resting half of <see cref="PhysicsWorld2D"/>. Box2D itself lets piles of still bodies fall asleep and wakes them
/// when something bumps into them. It does not notice what a script changes (a new position, gravity, a removed wall), so
/// this decides who may rest, wakes whatever changed, and lets the rest of the step skip the others.
/// </summary>
public sealed partial class PhysicsWorld2D
{
    /// <summary>
    /// A body slower than this (units per second) for half a second may rest. Ten times stricter than Box2D's own value,
    /// so something that only moves slowly is not stopped.
    /// </summary>
    private const float RestSpeed = 0.005f;

    private Vector2 _appliedGravity;

    /// <summary>Bodies that were at rest at the end of the last step.</summary>
    public int RestingBodyCount { get; private set; }

    /// <summary>The settings of a body that Box2D has to know about.</summary>
    private readonly record struct BodySettings(float Mass, float GravityScale, float LinearDamping, float AngularDamping)
    {
        public static BodySettings Of(Rigidbody2D rb) => new(
            rb.Mass > 0 && float.IsFinite(rb.Mass) ? rb.Mass : 1f,
            float.IsFinite(rb.GravityScale) ? rb.GravityScale : 0f,
            rb.LinearDamping > 0 && float.IsFinite(rb.LinearDamping) ? rb.LinearDamping : 0f,
            rb.AngularDamping > 0 && float.IsFinite(rb.AngularDamping) ? rb.AngularDamping : 0f);
    }

    /// <summary>
    /// Tells Box2D whether the body may rest, and wakes it when anything about it changed. True when it is asleep and
    /// stays so: the caller has nothing to do for it.
    /// </summary>
    private bool SyncRest(B2BodyRec rec, Rigidbody2D rb, Vector2 velocity, float spin, bool changed)
    {
        bool dynamic = rec.Type == B2BodyType.b2_dynamicBody;
        bool still = velocity == Vector2.Zero && spin == 0;
        bool startsMoving = !still && !rec.MovingItself;
        rec.MovingItself = !dynamic && !still;

        // Only what lies on something, hangs on a joint or does not move at all may rest: a body drifting through empty
        // space, however slowly, keeps drifting. What a motor or a moving platform keeps moving never rests.
        bool may = rb.CanSleep && (dynamic
            ? (still || rec.Touching || rec.Jointed == _stamp - 1) && !rec.OnMoving && rec.Motorized != _stamp - 1
            : still);
        if (may != rec.MayRest)
        {
            b2Body_EnableSleep(rec.Id, may);
            rec.MayRest = may;
        }

        rec.Resting = may && still && !changed && !b2Body_IsAwake(rec.Id)
            && rb.AccumulatedForce == Vector2.Zero && rb.AccumulatedTorque == 0 && !rb.DropRequested
            && (!dynamic || rec.Applied == BodySettings.Of(rb));
        if (rec.Resting)
        {
            rec.OwnVelocity = rec.StepVelocity = rec.VelocityBefore = rec.Carry = Vector2.Zero;
            return true;
        }
        b2Body_SetAwake(rec.Id, true);
        if (!dynamic && startsMoving) b2Body_WakeTouching(rec.Id);
        return false;
    }

    private static void Wake(B2BodyRec rec)
    {
        rec.Resting = false;
        b2Body_SetAwake(rec.Id, true);
    }

    /// <summary>Walls, floors or gravity changed: everything has to look again.</summary>
    private void WakeAll()
    {
        foreach (var rec in _b2Bodies.Values) Wake(rec);
    }

    private void HoldByJoint(B2BodyRec rec, bool motorRunning)
    {
        rec.Jointed = _stamp;
        if (motorRunning) rec.Motorized = _stamp;
    }

    /// <summary>A resting body still touches what it touched when it fell asleep, and still stands on its ground.</summary>
    private void RepeatContacts(B2BodyRec rec, ref Body body)
    {
        body.Grounded = rec.Grounded;
        body.GroundNormal = rec.GroundNormal;
        foreach (var contact in rec.Contacts) _current.TryAdd(new PairKey(contact.ColA, contact.ColB), contact);
    }
}
