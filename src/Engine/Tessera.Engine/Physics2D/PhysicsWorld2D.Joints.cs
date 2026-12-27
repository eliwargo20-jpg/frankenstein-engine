using System.Numerics;
using Box2D.NET;
using Tessera.EntityComponentSystem;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2DistanceJoints;
using static Box2D.NET.B2Joints;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2PrismaticJoints;
using static Box2D.NET.B2RevoluteJoints;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2WeldJoints;
using static Box2D.NET.B2Worlds;
using Tessera.Debugging;

namespace Tessera.Physics2D;

/// <summary>
/// The joint half of <see cref="PhysicsWorld2D"/>: turns <see cref="Joint2D"/> components into Box2D joints, keeps
/// their settings current, and reads their force, angle and position back (breaking them past their break force).
/// </summary>
public sealed partial class PhysicsWorld2D
{
    private sealed class JointRec
    {
        public B2JointId Id;
        public bool Alive;
        public B2BodyId A, B;
        public GameObject? Target;
        public Vector2 Anchor, ConnectedAnchor;
        public float Axis;
        public int Revision;
        public bool Collide;
        public B2Transform FrameA, FrameB;
        public float AutoLength;
        public (bool, bool, bool, float, float, float, float, float) Settings;
        public float MotorSpeed;
        public long Seen;
    }

    private readonly Dictionary<Joint2D, JointRec> _joints = new();
    private readonly List<Joint2D> _staleJoints = new();
    private B2BodyId _jointGround;
    private bool _jointGroundCreated;

    /// <summary>Number of joints Box2D is enforcing right now.</summary>
    public int JointCount
    {
        get
        {
            int n = 0;
            foreach (var rec in _joints.Values) if (rec.Alive) n++;
            return n;
        }
    }

    /// <summary>A static body without shapes that joints pin to when they are not connected to a moving body.</summary>
    private B2BodyId JointGround()
    {
        if (!_jointGroundCreated || !b2Body_IsValid(_jointGround))
        {
            var def = b2DefaultBodyDef();
            def.type = B2BodyType.b2_staticBody;
            _jointGround = b2CreateBody(_b2, in def);
            _jointGroundCreated = true;
        }
        return _jointGround;
    }

    private void SyncJoints()
    {
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            var comps = body.Obj.Components;
            for (int c = 0; c < comps.Count; c++)
                if (comps[c] is Joint2D joint && !joint.IsBroken) SyncJoint(joint, ref body);
        }

        // Joints whose object went away, lost its body, or broke.
        _staleJoints.Clear();
        foreach (var (joint, rec) in _joints)
            if (rec.Seen != _stamp) _staleJoints.Add(joint);
        foreach (var joint in _staleJoints)
        {
            DestroyJoint(_joints[joint]);
            _joints.Remove(joint);
        }
    }

    private void DestroyJoint(JointRec rec)
    {
        if (rec.Alive && b2Joint_IsValid(rec.Id)) b2DestroyJoint(rec.Id, true);
        rec.Alive = false;
    }

    private void SyncJoint(Joint2D joint, ref Body body)
    {
        var obj = body.Obj;
        GameObject? target = null;
        if (!joint.ConnectedBody.IsEmpty)
        {
            target = Scene.Find(joint.ConnectedBody.Id);
            if (target is null || !Scene.IsActiveInHierarchy(target))
            {
                WarnOnce(joint, $"The {joint.Noun} on '{obj.Name}' is connected to an object that isn't in the scene, so it holds nothing.");
                return;
            }
            if (ReferenceEquals(target, obj))
            {
                WarnOnce(joint, $"The {joint.Noun} on '{obj.Name}' is connected to '{obj.Name}' itself, so it holds nothing.");
                return;
            }
        }

        var self = body.Rec;
        var other = target?.GetComponent<Rigidbody2D>() is { BodyType: not BodyType2D.Static } trb && _b2Bodies.TryGetValue(trb, out var orec)
            ? orec.Id
            : JointGround();

        var connectedAnchor = joint is DistanceJoint2D dj ? dj.ConnectedAnchor : Vector2.Zero;
        float axis = joint is SliderJoint2D sj ? sj.Angle : 0f;
        if (!_joints.TryGetValue(joint, out var rec))
        {
            rec = new JointRec { Revision = -1 };
            _joints[joint] = rec;
        }
        rec.Seen = _stamp;

        // Where the ends sit on their bodies: worked out again only when what the joint connects changes.
        bool frames = rec.Revision != joint.Revision || !ReferenceEquals(rec.Target, target) || rec.Anchor != joint.Anchor
            || rec.ConnectedAnchor != connectedAnchor || rec.Axis != axis;
        if (frames)
        {
            if (!MakeFrames(joint, obj, target, other, ref body, connectedAnchor, axis, rec)) { DestroyJoint(rec); return; }
            rec.Target = target;
            rec.Anchor = joint.Anchor;
            rec.ConnectedAnchor = connectedAnchor;
            rec.Axis = axis;
            rec.Revision = joint.Revision;
        }

        var settings = Settings(joint);
        bool recreate = frames || !rec.Alive || !b2Joint_IsValid(rec.Id) || !SameBody(rec.A, other) || !SameBody(rec.B, self.Id)
            || rec.Collide != joint.CollideConnected || rec.Settings != settings;
        if (recreate)
        {
            DestroyJoint(rec);
            rec.A = other;
            rec.B = self.Id;
            rec.Collide = joint.CollideConnected;
            rec.Settings = settings;
            rec.Id = CreateJoint(joint, rec);
            rec.Alive = b2Joint_IsValid(rec.Id);
            rec.MotorSpeed = float.NaN;
            if (!rec.Alive) return;
            b2Joint_WakeBodies(rec.Id);
        }

        // Motor speed changes often (blocks set it every frame): change it in place.
        switch (joint)
        {
            case HingeJoint2D h when h.MotorSpeed != rec.MotorSpeed:
                b2RevoluteJoint_SetMotorSpeed(rec.Id, Finite(h.MotorSpeed) * (MathF.PI / 180f));
                rec.MotorSpeed = h.MotorSpeed;
                b2Joint_WakeBodies(rec.Id);
                break;
            case SliderJoint2D s when s.MotorSpeed != rec.MotorSpeed:
                b2PrismaticJoint_SetMotorSpeed(rec.Id, Finite(s.MotorSpeed));
                rec.MotorSpeed = s.MotorSpeed;
                b2Joint_WakeBodies(rec.Id);
                break;
        }

        bool running = joint is HingeJoint2D { UseMotor: true, MotorSpeed: not 0 } or SliderJoint2D { UseMotor: true, MotorSpeed: not 0 };
        HoldByJoint(self, running);
        if (target?.GetComponent<Rigidbody2D>() is { } held && _b2Bodies.TryGetValue(held, out var heldRec)) HoldByJoint(heldRec, running);
    }

    private static bool SameBody(B2BodyId a, B2BodyId b) => a.index1 == b.index1 && a.generation == b.generation && a.world0 == b.world0;

    private static float Finite(float v) => float.IsFinite(v) ? v : 0f;

    private static (bool, bool, bool, float, float, float, float, float) Settings(Joint2D joint) => joint switch
    {
        HingeJoint2D h => (h.UseMotor, h.UseLimits, false, Finite(h.MaxMotorTorque), Finite(h.LowerAngle), Finite(h.UpperAngle), 0, 0),
        DistanceJoint2D d => (d.Rope, false, false, Finite(d.Length), Finite(d.Spring), Finite(d.Damping), 0, 0),
        FixedJoint2D f => (false, false, false, Finite(f.Spring), Finite(f.Damping), 0, 0, 0),
        SliderJoint2D s => (s.UseMotor, s.UseLimits, false, Finite(s.MaxMotorForce), Finite(s.LowerLimit), Finite(s.UpperLimit), 0, 0),
        _ => default,
    };

    /// <summary>Works out where both ends of the joint sit on their bodies, from where the objects are now.</summary>
    private bool MakeFrames(Joint2D joint, GameObject obj, GameObject? target, B2BodyId other, ref Body body,
        Vector2 connectedAnchor, float axisDegrees, JointRec rec)
    {
        var anchorWorld = Vector2.Transform(Finite2(joint.Anchor), Scene.GetWorldMatrix(obj));
        Vector2 otherWorld = anchorWorld;
        if (joint is DistanceJoint2D)
            otherWorld = target is not null ? Vector2.Transform(Finite2(connectedAnchor), Scene.GetWorldMatrix(target)) : Finite2(connectedAnchor);
        if (!PhysicsGeometry2D.IsFinite(anchorWorld) || !PhysicsGeometry2D.IsFinite(otherWorld))
        {
            WarnOnce(joint, $"The {joint.Noun} on '{obj.Name}' has an anchor that is not a finite number, so it holds nothing.");
            return false;
        }

        float angle = body.StartAngle + Finite(axisDegrees) * (MathF.PI / 180f);
        var q = b2MakeRot(angle);
        var xfA = b2Body_GetTransform(other);
        var xfB = b2Body_GetTransform(body.Rec.Id);
        var worldA = new B2Transform(ToB2(otherWorld), q);
        var worldB = new B2Transform(ToB2(anchorWorld), q);
        rec.FrameA = b2InvMulTransforms(xfA, worldA);
        rec.FrameB = b2InvMulTransforms(xfB, worldB);
        rec.AutoLength = Vector2.Distance(anchorWorld, otherWorld);
        return true;
    }

    private static Vector2 Finite2(Vector2 v) => PhysicsGeometry2D.IsFinite(v) ? v : Vector2.Zero;

    private B2JointId CreateJoint(Joint2D joint, JointRec rec)
    {
        var baseDef = new B2JointDef
        {
            bodyIdA = rec.A,
            bodyIdB = rec.B,
            localFrameA = rec.FrameA,
            localFrameB = rec.FrameB,
            collideConnected = joint.CollideConnected,
            forceThreshold = float.MaxValue,
            torqueThreshold = float.MaxValue,
            constraintHertz = 60f,
            constraintDampingRatio = 2f,
            drawScale = 1f,
        };
        const float Deg = MathF.PI / 180f;
        switch (joint)
        {
            case HingeJoint2D h:
            {
                var def = b2DefaultRevoluteJointDef();
                def.@base = baseDef;
                def.enableMotor = h.UseMotor;
                def.motorSpeed = Finite(h.MotorSpeed) * Deg;
                def.maxMotorTorque = MathF.Max(0, Finite(h.MaxMotorTorque));
                def.enableLimit = h.UseLimits;
                float lo = Finite(h.LowerAngle) * Deg, hi = Finite(h.UpperAngle) * Deg;
                def.lowerAngle = MathF.Min(lo, hi);
                def.upperAngle = MathF.Max(lo, hi);
                return b2CreateRevoluteJoint(_b2, in def);
            }
            case DistanceJoint2D d:
            {
                var def = b2DefaultDistanceJointDef();
                def.@base = baseDef;
                float length = d.Length > 0 && float.IsFinite(d.Length) ? d.Length : rec.AutoLength;
                def.length = MathF.Max(0.01f, length);
                float spring = MathF.Max(0, Finite(d.Spring));
                def.enableSpring = d.Rope || spring > 0;
                def.hertz = spring;
                def.dampingRatio = MathF.Max(0, Finite(d.Damping));
                if (d.Rope)
                {
                    // A rope only stops it getting longer.
                    def.enableLimit = true;
                    def.minLength = 0.01f;
                    def.maxLength = def.length;
                }
                return b2CreateDistanceJoint(_b2, in def);
            }
            case FixedJoint2D f:
            {
                var def = b2DefaultWeldJointDef();
                def.@base = baseDef;
                float spring = MathF.Max(0, Finite(f.Spring));
                def.linearHertz = spring;
                def.angularHertz = spring;
                def.linearDampingRatio = MathF.Max(0, Finite(f.Damping));
                def.angularDampingRatio = def.linearDampingRatio;
                return b2CreateWeldJoint(_b2, in def);
            }
            case SliderJoint2D s:
            {
                var def = b2DefaultPrismaticJointDef();
                def.@base = baseDef;
                def.enableLimit = s.UseLimits;
                float lo = Finite(s.LowerLimit), hi = Finite(s.UpperLimit);
                def.lowerTranslation = MathF.Min(lo, hi);
                def.upperTranslation = MathF.Max(lo, hi);
                def.enableMotor = s.UseMotor;
                def.motorSpeed = Finite(s.MotorSpeed);
                def.maxMotorForce = MathF.Max(0, Finite(s.MaxMotorForce));
                return b2CreatePrismaticJoint(_b2, in def);
            }
        }
        return default;
    }

    /// <summary>After the step: how hard each joint pulled, its angle or slide, and whether it broke.</summary>
    private void ReadJoints()
    {
        foreach (var (joint, rec) in _joints)
        {
            if (!rec.Alive || !b2Joint_IsValid(rec.Id))
            {
                rec.Alive = false;
                continue;
            }
            if (b2Body_IsAwake(rec.B)) // at rest it keeps pulling as it did
            {
                float force = FromB2(b2Joint_GetConstraintForce(rec.Id)).Length();
                joint.CurrentForce = float.IsFinite(force) ? force : 0f;
            }
            switch (joint)
            {
                case HingeJoint2D h:
                    h.CurrentAngle = Finite(b2RevoluteJoint_GetAngle(rec.Id) * (180f / MathF.PI));
                    break;
                case SliderJoint2D s:
                    s.CurrentPosition = Finite(b2PrismaticJoint_GetTranslation(rec.Id));
                    break;
            }
            if (joint.BreakForce > 0 && joint.CurrentForce > joint.BreakForce)
            {
                DestroyJoint(rec);
                joint.IsBroken = true;
                Log.Info("physics", $"The {joint.Noun} on '{joint.GameObject?.Name}' broke (it was pulled with {joint.CurrentForce:0.#}, more than its break force {joint.BreakForce:0.#}).");
            }
        }
    }
}
