using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using Box2D.NET;
using Tessera.EntityComponentSystem;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;

namespace Tessera.Physics2D;

/// <summary>
/// The Box2D half of <see cref="PhysicsWorld2D"/>: mirrors the bodies and solid shapes gathered from the scene into a
/// Box2D world, steps it, and reads positions, velocities, ground contacts and collision contacts back.
/// </summary>
/// <remarks>
/// Box2D (Erin Catto, MIT) through the pure C# port Box2D.NET. Dynamic bodies turn only when
/// <see cref="Rigidbody2D.CanRotate"/> is on (their turning inertia comes from their shapes, scaled to their mass);
/// otherwise Box2D keeps their rotation fixed at the Transform's. Triggers are not given to Box2D: they are detected by
/// <see cref="PhysicsWorld2D"/> itself, as before.
/// </remarks>
public sealed partial class PhysicsWorld2D
{
    /// <summary>Points from a Box2D shape back to this step's <see cref="Shape"/> index.</summary>
    private sealed class ShapeLink
    {
        public int Index = -1;
    }

    private sealed class B2ShapeRec
    {
        public B2ShapeId Id;
        public B2ShapeId[]? More;    // a polygon's other convex pieces
        public readonly ShapeLink Link = new();
        public bool Circle;
        public ColliderKind2D Geo;
        public PolygonPieces2D? Poly;
        public bool OneWay;
        public Vector2 Offset, Half;
        public float Radius, Angle;
        public float Friction, Bounce, AppliedFriction;
        public int Layer;
        public long Seen;
    }

    private sealed class B2BodyRec
    {
        public B2BodyId Id;
        public B2BodyType Type;
        public readonly Dictionary<Component, B2ShapeRec> Shapes = new();
        public Vector2 LastPos;
        public float LastAngle;
        public long Seen;
        public bool Bullet;
        public bool Locked;          // Box2D keeps its rotation fixed (a dynamic body without CanRotate)
        public bool ShapesChanged;
        public float Mass = 1f;
        public float BaseMass, BaseInertia; // from the shapes at density 1, refreshed when they change
        public Vector2 BaseCenter;
        public bool WallContact, GroundContact;
        public Vector2 OwnVelocity, Carry, StepVelocity, VelocityBefore;
        public Rigidbody2D? GroundKinematic;

        // Resting (see PhysicsWorld2D.Sleep.cs)
        public bool Resting;         // asleep and unchanged: this step leaves it alone
        public bool MayRest;         // as last told to Box2D
        public bool SurfaceChanged;  // friction or bounciness of a shape changed
        public bool Touching, OnMoving, Grounded;
        public bool MovingItself;    // a kinematic body that is on its way
        public long Jointed = -1, Motorized = -1; // the last step a joint (with a running motor) held it
        public Vector2 GroundNormal;
        public BodySettings Applied;
        public float AppliedMass = float.NaN;
        public readonly List<ContactRecord> Contacts = new(4);
    }

    /// <summary>A static box, as last given to Box2D: the outline is rebuilt only when one of these changes.</summary>
    private readonly record struct StaticBoxKey(Vector2 Center, Vector2 Half, float Angle, float Friction, float Bounce, Component Comp);

    /// <summary>A contact point may be this far apart (Box2D's speculative margin) and still not count as touching.</summary>
    private const float TouchSeparation = 0.005f;

    private static readonly object s_b2Lock = new();
    private static readonly ConcurrentQueue<B2WorldId> s_orphanWorlds = new();

    private B2WorldId _b2;
    private bool _b2Created, _disposed;
    private float _b2RestitutionThreshold = float.NaN;
    private readonly Dictionary<Rigidbody2D, B2BodyRec> _b2Bodies = new();
    private readonly Dictionary<Component, B2BodyRec> _b2Statics = new();
    private readonly List<StaticBoxKey> _staticBoxes = new(), _staticBoxesBuilt = new();
    private readonly List<int> _staticBoxShapes = new();
    private readonly List<(ShapeLink Link, int Box)> _staticLinks = new();
    private B2BodyId _staticBody;
    private bool _staticBodyCreated;
    private float _stepDt = 1f / 60f;
    private readonly SpatialHash2D _staticBoxGrid = new();
    private readonly List<int> _staticQuery = new(16);
    private readonly List<Component> _b2Stale = new();
    private readonly List<Rigidbody2D> _b2StaleBodies = new();

    /// <summary>Releases the Box2D world. The physics world does nothing after this.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
        if (_b2Created)
        {
            lock (s_b2Lock) b2DestroyWorld(_b2);
            _b2Created = false;
        }
        _b2Bodies.Clear();
        _b2Statics.Clear();
        _staticBoxesBuilt.Clear();
        _staticLinks.Clear();
        _staticBodyCreated = false;
        _joints.Clear();
        _jointGroundCreated = false;
    }

    /// <summary>A world that was never disposed is destroyed later, on the thread that creates the next one.</summary>
    ~PhysicsWorld2D()
    {
        if (_b2Created) s_orphanWorlds.Enqueue(_b2);
    }

    /// <summary>True once <see cref="Dispose"/> was called.</summary>
    public bool IsDisposed => _disposed;

    private static void DestroyOrphanWorlds()
    {
        while (s_orphanWorlds.TryDequeue(out var id))
            if (b2World_IsValid(id)) b2DestroyWorld(id);
    }

    private bool EnsureBox2DWorld()
    {
        if (_disposed) return false;
        if (_b2Created) return true;
        lock (s_b2Lock)
        {
            DestroyOrphanWorlds();
            var def = b2DefaultWorldDef();
            def.gravity = ToB2(Gravity);
            def.enableSleep = true; // PhysicsWorld2D.Sleep.cs decides who may rest and wakes whatever a script changes
            def.restitutionThreshold = MathF.Max(0, BounceThreshold);
            var id = b2CreateWorld(in def);
            if (!b2World_IsValid(id))
            {
                // Every Box2D world slot is taken: reclaim worlds nobody references any more, then try once more.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                DestroyOrphanWorlds();
                id = b2CreateWorld(in def);
            }
            if (!b2World_IsValid(id))
                throw new InvalidOperationException("Too many 2D physics worlds are open at once (Box2D allows 128). Dispose PhysicsWorld2D objects that are no longer used.");
            _b2 = id;
            _b2Created = true;
            SetUpPreSolve();
            _b2RestitutionThreshold = def.restitutionThreshold;
            _appliedGravity = Gravity;
        }
        return true;
    }

    private static B2Vec2 ToB2(Vector2 v) => new(v.X, v.Y);
    private static Vector2 FromB2(B2Vec2 v) => new(v.X, v.Y);

    private static bool Moved(Vector2 a, Vector2 b)
    {
        float tol = 1e-4f * (1f + MathF.Max(MathF.Abs(a.X), MathF.Abs(a.Y)));
        return Vector2.DistanceSquared(a, b) > tol * tol;
    }

    private static bool Near(Vector2 a, Vector2 b) => !Moved(a, b);

    // =====================================================================================================================
    // Scene -> Box2D
    // =====================================================================================================================

    private void SyncToBox2D(float dt)
    {
        if (_appliedGravity != Gravity)
        {
            b2World_SetGravity(_b2, ToB2(Gravity));
            _appliedGravity = Gravity;
            WakeAll();
        }
        float threshold = MathF.Max(0, float.IsFinite(BounceThreshold) ? BounceThreshold : 1f);
        if (threshold != _b2RestitutionThreshold)
        {
            b2World_SetRestitutionThreshold(_b2, threshold);
            _b2RestitutionThreshold = threshold;
        }

        _stepDt = dt;
        for (int b = 0; b < _bodyCount; b++) SyncBody(b, dt);
        CarryRiders();

        _staticBoxes.Clear();
        _staticBoxShapes.Clear();

        // Solid shapes: on their own body, on the moving body they hang under, or on a static body of their own.
        for (int s = 0; s < _shapeCount; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Trigger) continue;
            if (sh.Body >= 0)
            {
                SyncShape(_bodies[sh.Body].Rec, s, sh.Offset, sh.LocalAngle);
            }
            else if (sh.IgnoreBody >= 0)
            {
                // A collider on a child of a moving body is part of that body, placed in the body's own frame.
                ref var parent = ref _bodies[sh.IgnoreBody];
                SyncShape(parent.Rec, s, PhysicsGeometry2D.Rotate(sh.Offset - parent.Start, -parent.StartAngle),
                    sh.LocalAngle - parent.StartAngle);
            }
            else if (sh.Geo == ColliderKind2D.Box && !sh.OneWay)
            {
                // Static boxes (walls, floors, tiles) are merged into smooth outlines below; turned ones stay single boxes.
                float angle = sh.Rotated ? PhysicsGeometry2D.WrapAngle(sh.LocalAngle) : 0f;
                _staticBoxes.Add(new StaticBoxKey(sh.Offset, sh.Half, angle, sh.Friction, sh.Bounce, sh.Comp));
                _staticBoxShapes.Add(s);
            }
            else
            {
                if (!_b2Statics.TryGetValue(sh.Comp, out var rec))
                {
                    var def = b2DefaultBodyDef();
                    def.type = B2BodyType.b2_staticBody;
                    def.position = ToB2(sh.Offset);
                    rec = new B2BodyRec { Id = b2CreateBody(_b2, in def), Type = B2BodyType.b2_staticBody, LastPos = sh.Offset };
                    _b2Statics[sh.Comp] = rec;
                    WakeAll();
                }
                if (Moved(sh.Offset, rec.LastPos))
                {
                    b2Body_SetTransform(rec.Id, ToB2(sh.Offset), b2Rot_identity);
                    rec.LastPos = sh.Offset;
                    WakeAll();
                }
                rec.Seen = _stamp;
                // Circles, capsules, polygons and one-way boxes get a static body of their own, at the shape's centre.
                SyncShape(rec, s, Vector2.Zero, sh.Circle ? 0 : sh.LocalAngle);
                if (rec.ShapesChanged || rec.SurfaceChanged) WakeAll();
                rec.ShapesChanged = rec.SurfaceChanged = false;
            }
        }

        if (!_staticBodyCreated || !SameStaticBoxes())
        {
            RebuildStaticGeometry();
            WakeAll();
        }
        foreach (var (link, box) in _staticLinks) link.Index = _staticBoxShapes[box];
        for (int b = 0; b < _bodyCount; b++)
            if (_bodies[b].Dynamic && !_bodies[b].Rec.Resting) PushOutOfStaticBoxes(b);

        RemoveStale();
        foreach (var rec in _b2Bodies.Values)
        {
            if (rec.Resting)
            {
                if (!rec.ShapesChanged && !rec.SurfaceChanged) continue;
                Wake(rec);
            }
            rec.SurfaceChanged = false;
            if (rec.Type != B2BodyType.b2_dynamicBody)
            {
                rec.ShapesChanged = false; // no mass to work out; becoming dynamic sets it again
                continue;
            }
            // Box2D works out each body's size from its shapes (it needs it to stop fast bodies tunnelling); the mass
            // itself always comes from the Rigidbody2D. A body that turns gets the turning inertia of its shapes, scaled
            // to that mass, and turns about the middle of its shapes.
            bool newMass = rec.ShapesChanged || rec.Mass != rec.AppliedMass;
            if (rec.ShapesChanged)
            {
                b2Body_ApplyMassFromShapes(rec.Id);
                var md = b2Body_GetMassData(rec.Id);
                rec.BaseMass = md.mass;
                rec.BaseCenter = FromB2(md.center);
                rec.BaseInertia = md.rotationalInertia;
            }
            rec.ShapesChanged = false;
            rec.AppliedMass = rec.Mass;
            if (!newMass) { }
            else if (!rec.Locked && rec.BaseMass > 0 && float.IsFinite(rec.BaseInertia))
                b2Body_SetMassData(rec.Id, new B2MassData
                {
                    mass = rec.Mass, center = ToB2(rec.BaseCenter), rotationalInertia = rec.BaseInertia * (rec.Mass / rec.BaseMass),
                });
            else
                b2Body_SetMassData(rec.Id, new B2MassData { mass = rec.Mass, center = new B2Vec2(0, 0), rotationalInertia = 0 });
            ApplyWallFriction(rec);
        }
        SyncJoints();
    }

    private void SyncBody(int b, float dt)
    {
        ref var body = ref _bodies[b];
        var rb = body.Rb;
        var type = body.Dynamic ? B2BodyType.b2_dynamicBody : B2BodyType.b2_kinematicBody;
        bool locked = body.Dynamic && !rb.CanRotate;
        bool seenLastStep;
        if (!_b2Bodies.TryGetValue(rb, out var rec))
        {
            var def = b2DefaultBodyDef();
            def.type = type;
            def.position = ToB2(body.Start);
            def.rotation = b2MakeRot(body.StartAngle);
            def.motionLocks = new B2MotionLocks { angularZ = locked };
            def.isBullet = body.Continuous;
            def.sleepThreshold = RestSpeed;
            def.enableSleep = false; // until SyncRest says otherwise
            rec = new B2BodyRec
            {
                Id = b2CreateBody(_b2, in def), Type = type, LastPos = body.Start, LastAngle = body.StartAngle,
                Bullet = body.Continuous, Locked = locked,
            };
            _b2Bodies[rb] = rec;
            seenLastStep = false;
        }
        else
        {
            seenLastStep = rec.Seen == _stamp - 1;
        }
        rec.Seen = _stamp;
        body.Rec = rec;

        bool changed = rec.Type != type || rec.Bullet != body.Continuous || rec.Locked != locked;
        if (rec.Type != type)
        {
            b2Body_SetType(rec.Id, type);
            rec.Type = type;
            rec.ShapesChanged = true;
        }
        if (rec.Bullet != body.Continuous)
        {
            b2Body_SetBullet(rec.Id, body.Continuous);
            rec.Bullet = body.Continuous;
        }
        if (rec.Locked != locked)
        {
            b2Body_SetMotionLocks(rec.Id, new B2MotionLocks { angularZ = locked });
            rec.Locked = locked;
            rec.ShapesChanged = true; // work the mass data out again (turning inertia on or off)
        }

        var vel = body.Vel;
        float spin = body.Dynamic && locked ? 0f : rb.AngularVelocity * (MathF.PI / 180f);
        if (!float.IsFinite(spin))
        {
            WarnOnce(rb, $"Rigidbody2D on '{body.Obj.Name}' has a non-finite angular velocity; it was reset to zero.");
            spin = 0;
            rb.AngularVelocity = 0;
        }
        bool teleportPosition = false, teleportAngle = false;
        if (Moved(body.Start, rec.LastPos))
        {
            var external = body.Start - rec.LastPos;
            if (!body.Dynamic && seenLastStep && external.LengthSquared() <= MaxCarryDistance * MaxCarryDistance)
            {
                // A script moved a kinematic body (a moving platform): move it there this step with a velocity, so the
                // bodies standing on it are carried along instead of being left behind.
                vel += external / dt;
            }
            else teleportPosition = true;
        }
        float turned = PhysicsGeometry2D.WrapAngle(body.StartAngle - rec.LastAngle);
        if (MathF.Abs(turned) > 1e-5f)
        {
            // A script turned a kinematic body: turn it there this step, so what it touches is pushed along.
            if (!body.Dynamic && seenLastStep) spin += turned / dt;
            else teleportAngle = true;
        }
        if (SyncRest(rec, rb, vel, spin, changed || teleportPosition || teleportAngle)) return;
        if (teleportPosition || teleportAngle)
        {
            b2Body_WakeTouching(rec.Id); // what lay on it or against it has to notice
            var position = teleportPosition ? ToB2(body.Start) : b2Body_GetPosition(rec.Id);
            var rotation = teleportAngle ? b2MakeRot(body.StartAngle) : b2Body_GetRotation(rec.Id);
            b2Body_SetTransform(rec.Id, position, rotation);
        }
        b2Body_SetLinearVelocity(rec.Id, ToB2(vel));
        b2Body_SetAngularVelocity(rec.Id, spin);
        rec.OwnVelocity = body.Vel;
        rec.StepVelocity = vel;
        rec.VelocityBefore = vel;
        rec.Carry = Vector2.Zero;

        if (body.Dynamic)
        {
            var settings = BodySettings.Of(rb);
            rec.Applied = settings;
            rec.Mass = settings.Mass;
            b2Body_SetGravityScale(rec.Id, settings.GravityScale);
            b2Body_SetLinearDamping(rec.Id, settings.LinearDamping);
            b2Body_SetAngularDamping(rec.Id, settings.AngularDamping);
            var force = rb.AccumulatedForce;
            if (!PhysicsGeometry2D.IsFinite(force))
                WarnOnce(rb, $"Rigidbody2D on '{body.Obj.Name}' was given a non-finite force; the force was ignored.");
            else if (force != Vector2.Zero)
                b2Body_ApplyForceToCenter(rec.Id, ToB2(force), true);
            float torque = rb.AccumulatedTorque;
            if (!float.IsFinite(torque))
                WarnOnce(rb, $"Rigidbody2D on '{body.Obj.Name}' was given a non-finite torque; it was ignored.");
            else if (torque != 0 && !locked)
                b2Body_ApplyTorque(rec.Id, torque, true);
        }
        rb.ClearForces();
    }

    private void SyncShape(B2BodyRec owner, int index, Vector2 offset, float angle)
    {
        ref var sh = ref _shapes[index];
        angle = sh.Circle ? 0f : PhysicsGeometry2D.WrapAngle(angle);
        if (!owner.Shapes.TryGetValue(sh.Comp, out var sr) || sr.Seen == _stamp
            || sr.Geo != sh.Geo || !ReferenceEquals(sr.Poly, sh.Poly) || sr.OneWay != sh.OneWay || !Near(sr.Offset, offset) || !Near(sr.Half, sh.LocalHalf) || MathF.Abs(sr.Radius - sh.Radius) > 1e-5f
            || MathF.Abs(PhysicsGeometry2D.WrapAngle(sr.Angle - angle)) > 1e-5f || sr.Layer != sh.Layer)
        {
            if (sr is not null && sr.Seen == _stamp)
            {
                // Two solid shapes from one component (cannot happen today); keep the first.
                return;
            }
            if (sr is not null) DestroyShapes(sr);
            sr = CreateShape(owner.Id, ref sh, offset, angle);
            owner.Shapes[sh.Comp] = sr;
            owner.ShapesChanged = true;
        }
        sr.Seen = _stamp;
        sr.Link.Index = index;
        if (sr.Bounce != sh.Bounce)
        {
            b2Shape_SetRestitution(sr.Id, sh.Bounce);
            if (sr.More is { } more) foreach (var id in more) b2Shape_SetRestitution(id, sh.Bounce);
            sr.Bounce = sh.Bounce;
            owner.SurfaceChanged = true;
        }
        if (sr.Friction != sh.Friction) owner.SurfaceChanged = true;
        sr.Friction = sh.Friction;
    }

    private B2ShapeRec CreateShape(B2BodyId bodyId, ref Shape sh, Vector2 offset, float angle)
    {
        var sr = new B2ShapeRec
        {
            Circle = sh.Circle, Geo = sh.Geo, Poly = sh.Poly, OneWay = sh.OneWay, Offset = offset, Half = sh.LocalHalf,
            Radius = sh.Radius, Angle = angle, Friction = sh.Friction, AppliedFriction = sh.Friction, Bounce = sh.Bounce, Layer = sh.Layer,
        };
        var def = ShapeDef(sr.Link, sh.Friction, sh.Bounce, sh.OneWay);
        var rot = angle == 0 ? b2Rot_identity : b2MakeRot(angle);
        switch (sh.Geo)
        {
            case ColliderKind2D.Capsule:
            {
                PhysicsGeometry2D.CapsuleEnds(sh.LocalHalf, out var e1, out var e2, out var r);
                var capsule = new B2Capsule(ToB2(offset + PhysicsGeometry2D.Rotate(e1, angle)), ToB2(offset + PhysicsGeometry2D.Rotate(e2, angle)), r);
                sr.Id = b2CreateCapsuleShape(bodyId, in def, in capsule);
                break;
            }
            case ColliderKind2D.Polygon when sh.Poly is { Hulls.Length: > 0 } poly:
            {
                for (int i = 0; i < poly.Hulls.Length; i++)
                {
                    var piece = b2MakeOffsetPolygon(in poly.Hulls[i], ToB2(offset), rot);
                    var id = b2CreatePolygonShape(bodyId, in def, in piece);
                    if (i == 0) sr.Id = id;
                    else (sr.More ??= new B2ShapeId[poly.Hulls.Length - 1])[i - 1] = id;
                }
                break;
            }
            default:
                sr.Id = CreateB2Shape(bodyId, sr.Link, sh.Circle, offset, sh.LocalHalf, sh.Radius, angle, sh.Friction, sh.Bounce, sh.Layer, sh.OneWay);
                break;
        }
        return sr;
    }

    private static void DestroyShapes(B2ShapeRec sr)
    {
        b2DestroyShape(sr.Id, false);
        if (sr.More is { } more) foreach (var id in more) b2DestroyShape(id, false);
    }

    private static B2ShapeDef ShapeDef(ShapeLink link, float friction, float bounce, bool oneWay)
    {
        var def = b2DefaultShapeDef();
        def.userData = B2UserData.Ref(link);
        def.material.friction = friction;
        def.material.restitution = bounce;
        def.density = 1f;
        def.updateBodyMass = false;
        def.enablePreSolveEvents = oneWay;
        return def;
    }

    private static B2ShapeId CreateB2Shape(B2BodyId bodyId, ShapeLink link, bool circle, Vector2 offset, Vector2 half, float radius,
        float angle, float friction, float bounce, int layer, bool oneWay = false)
    {
        var def = ShapeDef(link, friction, bounce, oneWay);
        if (circle)
        {
            var c = new B2Circle { center = ToB2(offset), radius = radius };
            return b2CreateCircleShape(bodyId, in def, in c);
        }
        var box = b2MakeOffsetBox(half.X, half.Y, ToB2(offset), angle == 0 ? b2Rot_identity : b2MakeRot(angle));
        return b2CreatePolygonShape(bodyId, in def, in box);
    }

    /// <summary>
    /// A body standing on a kinematic body (a moving platform) moves with it, whatever its friction: the platform's
    /// velocity is added for the step and taken off again afterwards, so Rigidbody2D.Velocity stays the rider's own.
    /// </summary>
    private void CarryRiders()
    {
        foreach (var rec in _b2Bodies.Values)
        {
            if (rec.Seen != _stamp || rec.Type != B2BodyType.b2_dynamicBody || rec.GroundKinematic is not { } ground) continue;
            if (!_b2Bodies.TryGetValue(ground, out var platform) || platform.Seen != _stamp || platform.Type != B2BodyType.b2_kinematicBody) continue;
            if (rec.Resting)
            {
                if (platform.StepVelocity == Vector2.Zero) continue;
                Wake(rec);
            }
            rec.Carry = platform.StepVelocity;
            rec.VelocityBefore = rec.OwnVelocity + rec.Carry;
            b2Body_SetLinearVelocity(rec.Id, ToB2(rec.OwnVelocity + rec.Carry));
        }
    }

    /// <summary>
    /// Merged outlines only push from the outside, so a body whose centre starts inside a wall or floor (spawned or
    /// moved into it) would fall through. Such a body is first moved out of the static boxes the shortest way.
    /// </summary>
    private void PushOutOfStaticBoxes(int b)
    {
        ref var body = ref _bodies[b];
        if (_staticBoxes.Count == 0) return;
        var push = Vector2.Zero;
        int end = body.FirstShape + body.ShapeCount;
        for (int s = body.FirstShape; s < end; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Trigger) continue;
            var center = sh.Center + push; // placed at the body's start
            var half = (sh.Max - sh.Min) * 0.5f;
            for (int guard = 0; guard < 8; guard++)
            {
                _staticBoxGrid.Query(center, center, _staticQuery);
                int inside = -1;
                foreach (var i in _staticQuery)
                {
                    var box = _staticBoxes[i];
                    var d = Vector2.Abs(center - box.Center);
                    if (d.X < box.Half.X - 1e-4f && d.Y < box.Half.Y - 1e-4f) { inside = i; break; }
                }
                if (inside < 0) break;
                var bx = _staticBoxes[inside];
                float left = center.X + half.X - (bx.Center.X - bx.Half.X), right = bx.Center.X + bx.Half.X - (center.X - half.X);
                float down = center.Y + half.Y - (bx.Center.Y - bx.Half.Y), up = bx.Center.Y + bx.Half.Y - (center.Y - half.Y);
                float best = MathF.Min(MathF.Min(left, right), MathF.Min(up, down));
                var step = best == up ? new Vector2(0, up) : best == down ? new Vector2(0, -down) : best == left ? new Vector2(-left, 0) : new Vector2(right, 0);
                step += Vector2.Normalize(step) * 1e-3f;
                push += step;
                center += step;
            }
        }
        if (push == Vector2.Zero) return;
        var rec = body.Rec;
        var target = FromB2(b2Body_GetPosition(rec.Id)) + push;
        b2Body_SetTransform(rec.Id, ToB2(target), b2Body_GetRotation(rec.Id));
    }

    private bool SameStaticBoxes()
    {
        if (_staticBoxes.Count != _staticBoxesBuilt.Count) return false;
        for (int i = 0; i < _staticBoxes.Count; i++)
        {
            var a = _staticBoxes[i];
            var b = _staticBoxesBuilt[i];
            if (!ReferenceEquals(a.Comp, b.Comp) || a.Friction != b.Friction || a.Bounce != b.Bounce || !Near(a.Center, b.Center) || !Near(a.Half, b.Half)
                || MathF.Abs(a.Angle - b.Angle) > 1e-5f)
                return false;
        }
        return true;
    }

    /// <summary>Shortest segment Box2D can take in a chain (a bit over its linear slop).</summary>
    private const float MinChainSegment = 0.01f;

    /// <summary>
    /// Gives Box2D all static boxes again: touching boxes become one smooth outline (a Box2D chain), so bodies sliding
    /// over tile seams never catch on them. Boxes that cannot be merged stay plain boxes.
    /// </summary>
    private void RebuildStaticGeometry()
    {
        if (_staticBodyCreated) b2DestroyBody(_staticBody);
        var def = b2DefaultBodyDef();
        def.type = B2BodyType.b2_staticBody;
        _staticBody = b2CreateBody(_b2, in def);
        _staticBodyCreated = true;
        _staticLinks.Clear();
        _staticBoxesBuilt.Clear();
        _staticBoxesBuilt.AddRange(_staticBoxes);
        _staticBoxGrid.Clear(CellSize, _staticBoxes.Count);
        for (int i = 0; i < _staticBoxes.Count; i++)
            if (_staticBoxes[i].Angle == 0)
                _staticBoxGrid.Insert(i, _staticBoxes[i].Center - _staticBoxes[i].Half, _staticBoxes[i].Center + _staticBoxes[i].Half);

        // Axis-aligned boxes are merged into outlines; turned boxes stay boxes of their own.
        var groups = new Dictionary<(Component, float, float), int>();
        var outline = new List<OutlineBox>(_staticBoxes.Count);
        var outlineBox = new List<int>(_staticBoxes.Count);
        var unmerged = new List<int>();
        for (int i = 0; i < _staticBoxes.Count; i++)
        {
            var box = _staticBoxes[i];
            if (box.Angle != 0) { unmerged.Add(i); continue; }
            var key = (box.Comp, box.Friction, box.Bounce);
            if (!groups.TryGetValue(key, out int group)) groups[key] = group = groups.Count;
            outline.Add(new OutlineBox(box.Center - box.Half, box.Center + box.Half, group));
            outlineBox.Add(i);
        }
        var unmergedOutline = new List<int>();
        var loops = StaticOutline2D.Build(outline, unmergedOutline);
        foreach (var i in unmergedOutline) unmerged.Add(outlineBox[i]);
        foreach (var loop in loops)
        {
            int n = loop.Points.Count;
            bool ok = n >= 4;
            for (int i = 0; ok && i < n; i++)
                ok = Vector2.Distance(loop.Points[i], loop.Points[(i + 1) % n]) >= MinChainSegment;
            if (!ok)
            {
                foreach (var box in loop.SegmentBoxes.Distinct()) unmerged.Add(outlineBox[box]);
                continue;
            }
            var chain = b2DefaultChainDef();
            chain.points = new B2Vec2[n];
            chain.materials = new B2SurfaceMaterial[n];
            for (int i = 0; i < n; i++)
            {
                chain.points[i] = ToB2(loop.Points[i]);
                var box = _staticBoxes[outlineBox[loop.SegmentBoxes[i]]];
                chain.materials[i] = new B2SurfaceMaterial { friction = box.Friction, restitution = box.Bounce };
            }
            chain.count = n;
            chain.materialCount = n;
            chain.isLoop = true;
            var chainId = b2CreateChain(_staticBody, in chain);
            var segments = new B2ShapeId[b2Chain_GetSegmentCount(chainId)];
            int count = b2Chain_GetSegments(chainId, segments, segments.Length);
            for (int i = 0; i < count && i < n; i++)
            {
                var link = new ShapeLink();
                b2Shape_SetUserData(segments[i], B2UserData.Ref(link));
                _staticLinks.Add((link, outlineBox[loop.SegmentBoxes[i]]));
            }
        }
        foreach (var index in unmerged.Distinct())
        {
            var box = _staticBoxes[index];
            var link = new ShapeLink();
            CreateB2Shape(_staticBody, link, false, box.Center, box.Half, 0, box.Angle, box.Friction, box.Bounce, 0);
            _staticLinks.Add((link, index));
        }
    }

    private void RemoveStale()
    {
        _b2StaleBodies.Clear();
        foreach (var kv in _b2Bodies)
        {
            if (kv.Value.Seen != _stamp) _b2StaleBodies.Add(kv.Key);
            else RemoveStaleShapes(kv.Value);
        }
        foreach (var rb in _b2StaleBodies)
        {
            b2DestroyBody(_b2Bodies[rb].Id);
            _b2Bodies.Remove(rb);
        }

        _b2Stale.Clear();
        foreach (var kv in _b2Statics)
        {
            if (kv.Value.Seen != _stamp) _b2Stale.Add(kv.Key);
            else RemoveStaleShapes(kv.Value);
        }
        foreach (var c in _b2Stale)
        {
            b2DestroyBody(_b2Statics[c].Id);
            _b2Statics.Remove(c);
        }
    }

    private void RemoveStaleShapes(B2BodyRec rec)
    {
        _b2Stale.Clear();
        foreach (var kv in rec.Shapes) if (kv.Value.Seen != _stamp) _b2Stale.Add(kv.Key);
        foreach (var c in _b2Stale)
        {
            DestroyShapes(rec.Shapes[c]);
            rec.Shapes.Remove(c);
            rec.ShapesChanged = true;
        }
        _b2Stale.Clear();
    }

    /// <summary>
    /// Without <see cref="WallFriction"/>, a body that touched a wall (and no floor) in the last step slides along it
    /// with no friction, so a character pressing into a wall in mid-air falls instead of sticking to it.
    /// </summary>
    private static void ApplyWallFriction(B2BodyRec rec, bool wallFriction)
    {
        bool slip = !wallFriction && rec.WallContact && !rec.GroundContact;
        foreach (var sr in rec.Shapes.Values)
        {
            float target = slip ? 0f : sr.Friction;
            if (sr.AppliedFriction == target) continue;
            b2Shape_SetFriction(sr.Id, target);
            if (sr.More is { } more) foreach (var id in more) b2Shape_SetFriction(id, target);
            sr.AppliedFriction = target;
        }
    }

    private void ApplyWallFriction(B2BodyRec rec) => ApplyWallFriction(rec, WallFriction);

    // =====================================================================================================================
    // Box2D -> scene
    // =====================================================================================================================

    private void ReadFromBox2D()
    {
        RestingBodyCount = 0;
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            var rec = body.Rec;
            bool asleep = !b2Body_IsAwake(rec.Id);
            body.Rb.IsAsleep = asleep;
            if (asleep) RestingBodyCount++;
            if (rec.Resting && asleep) continue; // nothing about it changed
            rec.Resting = false;
            body.Pos = FromB2(b2Body_GetPosition(rec.Id));
            if (body.Turns)
            {
                var q = b2Body_GetRotation(rec.Id);
                float angle = b2Rot_GetAngle(q);
                if (float.IsFinite(angle)) body.Angle = angle;
                if (body.Dynamic)
                {
                    float spin = b2Body_GetAngularVelocity(rec.Id) * (180f / MathF.PI);
                    body.Rb.AngularVelocity = float.IsFinite(spin) ? spin : 0f;
                }
            }
            if (body.Dynamic)
            {
                var actual = FromB2(b2Body_GetLinearVelocity(rec.Id));
                rec.StepVelocity = actual;
                var v = actual - rec.Carry;
                if (!PhysicsGeometry2D.IsFinite(v))
                {
                    WarnOnce(body.Rb, $"Rigidbody2D on '{body.Obj.Name}' got a non-finite velocity; it was reset to zero.");
                    v = Vector2.Zero;
                }
                body.Vel = v;
            }
            UpdateBodyShapes(b);
        }
    }

    /// <summary>After <see cref="WriteBack"/>: remembers where each body ended so the next step can tell when a script moved it.</summary>
    private void RememberPositions()
    {
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            var rec = body.Rec;
            if (rec.Resting) continue;
            rec.LastPos = body.Pos;
            rec.LastAngle = body.Angle;
        }
    }

    /// <summary>Grounding, wall contacts and collision contact records from Box2D's touching contacts.</summary>
    private void ReadContacts()
    {
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            if (!body.Dynamic) continue;
            var rec = body.Rec;
            if (rec.Resting)
            {
                RepeatContacts(rec, ref body);
                continue;
            }
            rec.Contacts.Clear();
            rec.Touching = rec.OnMoving = false;
            rec.WallContact = false;
            rec.GroundContact = false;
            rec.GroundKinematic = null;
            float bestGround = float.MinValue;
            int capacity = b2Body_GetContactCapacity(rec.Id);
            if (capacity > 0)
            {
                var buffer = ArrayPool<B2ContactData>.Shared.Rent(capacity);
                try
                {
                    int n = b2Body_GetContactData(rec.Id, buffer.AsSpan(0, capacity), capacity);
                    for (int i = 0; i < n; i++) ReadContact(b, rec, ref buffer[i], ref bestGround);
                }
                finally { ArrayPool<B2ContactData>.Shared.Return(buffer); }
            }

            // Rigidbody2D.Velocity is the body's own velocity: without the platform carry it was given, and standing on
            // a platform it moves up and down with, without the platform's vertical speed (else it would hop off when
            // the platform starts carrying it).
            if (PhysicsGeometry2D.IsFinite(rec.StepVelocity))
            {
                var own = rec.StepVelocity - rec.Carry;
                if (rec.GroundKinematic is { } ground && _b2Bodies.TryGetValue(ground, out var platform))
                    own.Y = rec.StepVelocity.Y - platform.StepVelocity.Y;
                body.Vel = own;
                body.Rb.Velocity = own;
            }
            rec.Grounded = body.Grounded;
            rec.GroundNormal = body.GroundNormal;
        }
    }

    private void ReadContact(int b, B2BodyRec rec, ref B2ContactData data, ref float bestGround)
    {
        ref var m = ref data.manifold;
        if (m.pointCount <= 0) return;
        float minSeparation = float.MaxValue;
        var point = Vector2.Zero;
        for (int p = 0; p < m.pointCount; p++)
        {
            var mp = m.points[p];
            minSeparation = MathF.Min(minSeparation, mp.separation);
            point += FromB2(mp.point);
        }
        point /= m.pointCount;

        bool selfIsA = b2Shape_GetBody(data.shapeIdA) == rec.Id;
        var selfShape = selfIsA ? data.shapeIdA : data.shapeIdB;
        var otherShape = selfIsA ? data.shapeIdB : data.shapeIdA;
        if (b2Shape_GetUserData(selfShape).oValue is not ShapeLink self || b2Shape_GetUserData(otherShape).oValue is not ShapeLink other) return;
        if (self.Index < 0 || other.Index < 0 || self.Index >= _shapeCount || other.Index >= _shapeCount) return;

        // Box2D's normal points from shape A to shape B; ours points from the other shape towards this body.
        var normal = FromB2(m.normal);
        if (selfIsA) normal = -normal;

        ref var body = ref _bodies[b];
        ref var os = ref _shapes[other.Index];
        int otherBody = MovingBody(ref os);
        bool otherDynamic = otherBody >= 0 && _bodies[otherBody].Dynamic;

        // Box2D's manifold was computed before this step's solve. Where are the two now? Moving apart (a jump) means
        // no longer touching; a point that was only speculative but was closed by the solve means touching.
        var otherActual = otherBody >= 0 ? _bodies[otherBody].Rec.StepVelocity : Vector2.Zero;
        float separationNow = minSeparation + Vector2.Dot(rec.StepVelocity - otherActual, normal) * _stepDt;
        if (separationNow > TouchSeparation) return;
        rec.Touching = true;
        if (otherBody >= 0 && !otherDynamic && _bodies[otherBody].Rec.MovingItself) rec.OnMoving = true;

        if (normal.Y > 0.7f)
        {
            rec.GroundContact = true;
            if (otherBody >= 0 && !otherDynamic && normal.Y > bestGround)
            {
                bestGround = normal.Y;
                rec.GroundKinematic = _bodies[otherBody].Rb;
            }
            if (!body.Grounded || normal.Y > body.GroundNormal.Y)
            {
                body.Grounded = true;
                body.GroundNormal = normal;
            }
        }
        else if (normal.Y >= -0.7f && !otherDynamic)
        {
            rec.WallContact = true;
        }
        // Relative velocity at the moment of contact (before Box2D stopped them), e.g. for impact sounds or damage.
        var otherBefore = otherBody >= 0 ? _bodies[otherBody].Rec.VelocityBefore : Vector2.Zero;
        rec.Contacts.Add(RecordContact(self.Index, other.Index, normal, point, rec.VelocityBefore - otherBefore, trigger: false));
    }
}
