using System.Numerics;
using Jitter2.Collision;
using Jitter2;
using Jitter2.Collision.Shapes;
using Jitter2.Dynamics;
using Jitter2.LinearMath;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics3D;

/// <summary>
/// 3D physics with turning, on top of Jitter2: boxes, balls and capsules collide the way they are turned, and dynamic bodies with
/// <see cref="Rigidbody3D.CanRotate"/> tip over and roll. The scene stays the source of truth: every step reads what changed in it
/// (places, sizes, speeds, objects that came or went), steps the bodies and writes back where they are.
/// Runs on one thread, so the same game gives the same result every time.
/// </summary>
public sealed partial class RigidWorld3D : IPhysicsWorld3D, IDisposable
{
    private const float DegToRad = MathF.PI / 180f;
    private const float SmallestSize = 1e-3f, LargestSize = 1e5f, LargestSpeed = 1e5f;

    private readonly Scene _scene;
    private readonly World _world = new();
    private readonly Dictionary<GameObject, Item> _items = new();
    private readonly List<Item> _order = new();
    private readonly List<Item?> _at = new(); // by place in the scene's list, so that most objects need no lookup
    private readonly Dictionary<ulong, Part> _partOf = new();
    private int _stamp, _nextPart;
    private Vector3 _gravity;
    private bool _disposed;

    public RigidWorld3D(Scene scene, Vector3 gravity)
    {
        _scene = scene;
        Gravity = gravity;
        // Small steps with few rounds keep towers standing better than one step with many rounds.
        _world.SolverIterations = (2, 1);
        _world.BroadPhaseFilter = new HeldThings(this);
        _world.NarrowPhaseFilter = _sides;
    }

    public Vector3 Gravity { get; set; }
    public int ContactCount => _touching.Count;
    /// <summary>How many colliders each object touches now, for the profiler.</summary>
    public IReadOnlyDictionary<GameObject, int> Touches()
    {
        var result = new Dictionary<GameObject, int>();
        foreach (var pair in _touching.Keys)
            foreach (var o in new[] { pair.A.Item.Object, pair.B.Item.Object }) result[o] = result.GetValueOrDefault(o) + 1;
        return result;
    }

    /// <summary>Colliders in the world.</summary>
    public int ShapeCount => _order.Sum(i => i.Parts.Count);
    /// <summary>Dynamic bodies that move or were moved just now. The others sleep and cost almost nothing.</summary>
    public int AwakeCount => _order.Count(i => i is { Moves: true, Body.IsActive: true });

    /// <summary>One collider of an object.</summary>
    private sealed class Part
    {
        public required Item Item;
        public required Collider3D Collider;
        /// <summary>In the world for a solid collider. A trigger's shape is only used to look what is inside; so is the box around a model's <see cref="Triangles"/>.</summary>
        public required RigidBodyShape Shape;
        /// <summary>What is in the world for a model that collides by its surface.</summary>
        public RigidBodyShape[]? Triangles;
        public required int Index;
        public required Looks Looks;
        public bool Trigger => Looks.Trigger;
        public float Friction, Bounciness;
        public Vector3 GivenCenter, GivenSize; // as they are in the component
        public JBoundingBox Bounds; // of a trigger, in this step
    }

    /// <summary>Everything about a collider that needs a new shape when it changes.</summary>
    private readonly record struct Looks(Collider3D Collider, Vector3 Center, Vector3 Size, bool Trigger)
    {
        /// <summary>For a model: its triangles, and the scale of the object, which may be below zero for a mirrored one.</summary>
        public ModelSurface? Surface { get; init; }
        public Vector3 Scale { get; init; }

        /// <summary>The same shape. For a model, the last digits don't count: they change while a parent turns, and new triangles cost a lot.</summary>
        public bool Like(Looks o)
        {
            if (Collider is not ModelCollider3D) return this == o;
            return Collider == o.Collider && Trigger == o.Trigger && Surface == o.Surface && Near(Scale, o.Scale) && Near(Center, o.Center);
            static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= 1e-4f * MathF.Max(1e-3f, MathF.Max(a.Length(), b.Length()));
        }
    }

    /// <summary>One object with colliders.</summary>
    private sealed class Item
    {
        public required GameObject Object;
        public Rigidbody3D? Rigid;
        public RigidBody? Body;            // none for an object with triggers only that nothing moves
        public BodyType3D? Type;           // null: stays where it is
        public List<Part> Parts = new();
        public Component[] Components = [];
        public GameObject? Carrier;        // who holds it, for something attached to a 3D model
        public Vector3 Balance;            // from the object's position to the middle of its weight, turned with the object
        public Vector3 Scale = Vector3.One, Mirrored = Vector3.One, Position; // Mirrored: the scale, where it may be below zero
        public Quaternion Turn = Quaternion.Identity;
        // What the transform had when it was last read or written.
        public Vector3 SeenPosition, SeenRotation, SeenScale;
        public Matrix4x4 SeenWorld;
        public bool HasParent;
        public Vector3 GivenVelocity, GivenSpin; // what the body got or gave last
        public float Mass, GravityScale;
        public float Smallest;             // half of the smallest side
        public bool OnlyUpright;           // turning left or right makes no difference to it
        public int Stamp;
        public bool Walks;                 // has a CharacterController3D
        public bool Stands;                // walks, or finds its own way: it doesn't slide down where it can stand
        public bool Moves => Type == BodyType3D.Dynamic;
        public JVector Center => Vec(Position + Vector3.Transform(Balance, Turn));
        public JQuaternion Orientation => new(Turn.X, Turn.Y, Turn.Z, Turn.W);
    }

    private static JVector Vec(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 Vec(JVector v) => new(v.X, v.Y, v.Z);
    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static Vector3 Speed(Vector3 v) => !IsFinite(v) ? Vector3.Zero : v.Length() is var l && l > LargestSpeed ? v * (LargestSpeed / l) : v;

    /// <summary>What a character holds doesn't push the character.</summary>
    private sealed class HeldThings(RigidWorld3D world) : IBroadPhaseFilter
    {
        public bool Filter(IDynamicTreeProxy a, IDynamicTreeProxy b) => !world._anyCarried || a is not RigidBodyShape x || b is not RigidBodyShape y
            || !world._partOf.TryGetValue(x.ShapeId, out var p) || !world._partOf.TryGetValue(y.ShapeId, out var q) || !world.Together(p.Item, q.Item);
    }

    private bool _anyCarried;
    private long _changesSeen = -1;

    private bool Together(Item a, Item b) => PhysicsWorld3D.Together(_scene, a.Object, a.Carrier, b.Object, b.Carrier);

    /// <summary>Something that is held goes where the hand goes, whatever its body says.</summary>
    private static BodyType3D? TypeOf(Item item, Rigidbody3D? rigid) => rigid is null ? null : item.Carrier is not null ? BodyType3D.Kinematic : rigid.BodyType;

    // ---- reading the scene ---------------------------------------------------------------------------------------

    /// <summary>Brings the bodies in line with the scene.</summary>
    private void Sync()
    {
        _stamp++;
        bool rearranged = _changesSeen != _scene.Changes; // something may have been picked up or let go
        if (rearranged) (_changesSeen, _anyCarried) = (_scene.Changes, false);
        var objects = _scene.Objects;
        bool changed = false;
        if (_at.Count > objects.Count) _at.RemoveRange(objects.Count, _at.Count - objects.Count);
        while (_at.Count < objects.Count) _at.Add(null);
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            var item = _at[i];
            _at[i] = null;
            if (!o.Active || o.Transform is null) continue;
            var components = o.Components;
            Rigidbody3D? rigid = null;
            bool known = item?.Object == o && HasTheSame(item, components), any = known;
            if (known) rigid = item!.Rigid;
            else
                for (int c = 0; c < components.Count; c++)
                    if (components[c] is Collider3D) any = true;
                    else if (components[c] is Rigidbody3D r) rigid ??= r;
            if (!any || !_scene.IsActiveInHierarchy(o)) continue;
            if (item?.Object != o && !_items.TryGetValue(o, out item))
            {
                _items.Add(o, item = new Item { Object = o });
                _order.Add(item);
                changed = true;
            }
            _at[i] = item;
            item.Stamp = _stamp;
            if (rearranged)
            {
                item.Carrier = o.ParentId is null ? null : _scene.CarrierOf(o);
                _anyCarried |= item.Carrier is not null;
            }
            bool moved = ReadPlace(item);
            if (known && !moved && LooksTheSame(item)) { ReadSurface(item); continue; } // nearly everything, nearly always
            if (!known)
            {
                item.Components = [.. components];
                item.Walks = item.Components.Any(c => c is CharacterController3D);
                item.Stands = item.Walks || item.Components.Any(c => c is Navigation.PathWalker);
            }
            if (NeedsNewShapes(item, rigid)) Build(item, rigid);
            else if (moved) Place(item);
            ReadSurface(item);
        }
        for (int i = _order.Count - 1; i >= 0; i--)
        {
            if (_order[i].Stamp == _stamp) continue;
            Clear(_order[i]);
            _items.Remove(_order[i].Object);
            changed = true;
        }
        if (changed) _order.RemoveAll(i => i.Stamp != _stamp);
    }

    /// <summary>True when the object is somewhere else, or turned otherwise, than the physics left it.</summary>
    private bool ReadPlace(Item item)
    {
        var t = item.Object.Transform!;
        bool parent = item.Object.ParentId is not null;
        if (!parent)
        {
            if (!item.HasParent && item.Body is not null && t.Position == item.SeenPosition && t.Rotation == item.SeenRotation && t.Scale == item.SeenScale) return false;
            (item.SeenPosition, item.SeenRotation, item.SeenScale) = (t.Position, t.Rotation, t.Scale);
            item.HasParent = false;
            item.Scale = Vector3.Abs(item.Mirrored = t.Scale);
            item.Turn = t.Rotation == Vector3.Zero || !IsFinite(t.Rotation) ? Quaternion.Identity : Space3D.ToQuaternion(t.Rotation);
            if (IsFinite(t.Position)) item.Position = t.Position;
            return true;
        }
        var world = _scene.GetWorldMatrix(item.Object);
        if (item.HasParent && item.Body is not null && world == item.SeenWorld) return false;
        item.SeenWorld = world;
        item.HasParent = true;
        Matrix4x4.Decompose(world, out var scale, out var turn, out var position);
        item.Scale = Vector3.Abs(item.Mirrored = scale);
        item.Turn = float.IsFinite(turn.LengthSquared()) && turn.LengthSquared() > 0.5f ? Quaternion.Normalize(turn) : Quaternion.Identity;
        if (IsFinite(position)) item.Position = position;
        return true;
    }

    private static bool HasTheSame(Item item, IReadOnlyList<Component> components)
    {
        var known = item.Components;
        if (known.Length != components.Count) return false;
        for (int i = 0; i < known.Length; i++) if (!ReferenceEquals(known[i], components[i])) return false;
        return true;
    }

    /// <summary>A quick look at the numbers as they are in the components, for an object of the same scale as before.</summary>
    private static bool LooksTheSame(Item item)
    {
        if (item.Type != TypeOf(item, item.Rigid)) return false;
        foreach (var p in item.Parts)
            if (p.Collider.Center != p.GivenCenter || p.Collider.IsTrigger != p.Looks.Trigger || SizeOf(p.Collider) != p.GivenSize
                || p.Collider is ModelCollider3D && ModelSurface.Of(item.Object) != p.Looks.Surface) return false;
        return true;
    }

    private static Vector3 SizeOf(Collider3D c) => c switch
    {
        BoxCollider3D b => b.Size,
        SphereCollider3D s => new Vector3(s.Radius),
        CapsuleCollider3D p => new Vector3(p.Radius, p.Height, 0),
        _ => Vector3.One,
    };

    private static Looks LooksOf(Collider3D c, Item item)
    {
        var scale = item.Scale;
        static float Side(float v) => float.IsFinite(v) ? Math.Clamp(MathF.Abs(v), SmallestSize, LargestSize) : 1;
        if (c is ModelCollider3D)
        {
            var surface = ModelSurface.Of(item.Object);
            var box = surface is { Bounds.IsEmpty: false } ? surface.Bounds : new Rendering3D.BoundingBox(new Vector3(-0.5f), new Vector3(0.5f));
            var wide = box.Size * scale;
            Vector3 middle = c.Center * scale + box.Center * item.Mirrored, signed = item.Mirrored;
            return new Looks(c, IsFinite(middle) ? middle : Vector3.Zero, new Vector3(Side(wide.X), Side(wide.Y), Side(wide.Z)), c.IsTrigger) { Surface = surface, Scale = IsFinite(signed) ? signed : Vector3.One };
        }
        var size = c switch
        {
            BoxCollider3D b => new Vector3(Side(b.Size.X * scale.X), Side(b.Size.Y * scale.Y), Side(b.Size.Z * scale.Z)),
            SphereCollider3D s => new Vector3(Side(s.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)))),
            CapsuleCollider3D p => new Vector3(Side(p.Radius * MathF.Max(scale.X, scale.Z)), Side(p.Height * scale.Y), 0),
            _ => Vector3.One,
        };
        var center = c.Center * scale;
        return new Looks(c, IsFinite(center) ? center : Vector3.Zero, size, c.IsTrigger);
    }

    private static bool NeedsNewShapes(Item item, Rigidbody3D? rigid)
    {
        if (item.Rigid != rigid || item.Type != TypeOf(item, rigid)) return true;
        int n = 0;
        var components = item.Object.Components;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i] is not Collider3D c) continue;
            if (n >= item.Parts.Count || !item.Parts[n].Looks.Like(LooksOf(c, item))) return true;
            n++;
        }
        return n != item.Parts.Count;
    }

    private void Build(Item item, Rigidbody3D? rigid)
    {
        var spin = item.Body is { } old && item.Type is not null && item.Rigid == rigid ? old.AngularVelocity : (JVector?)null;
        Clear(item);
        item.Rigid = rigid;
        item.Type = TypeOf(item, rigid);
        item.Smallest = float.MaxValue;
        item.OnlyUpright = true;
        var looks = item.Object.Components.OfType<Collider3D>().Select(c => LooksOf(c, item)).ToList();

        // Jitter turns a body around its position, which has to be the middle of its weight.
        var solids = looks.Where(l => !l.Trigger).ToList();
        float whole = solids.Sum(Volume);
        item.Balance = item.Moves && solids.Count > 0 ? solids.Aggregate(Vector3.Zero, (sum, l) => sum + l.Center * (Volume(l) / whole)) : Vector3.Zero;

        if (solids.Count > 0 || rigid is not null)
        {
            var body = item.Body = _world.CreateRigidBody();
            body.Friction = 0;    // set for each pair of colliders in SetSurface
            body.Restitution = 0;
            body.Damping = (0, 0);
            body.AffectedByGravity = false; // see GiveForces
            body.BeginCollide += SetSurface;
            // Where it is and how it moves comes first: with many triangles it would cost a lot to move them again.
            if (!item.Moves)
            {
                body.Position = item.Center;
                body.Orientation = item.Orientation;
                body.MotionType = item.Type is BodyType3D.Kinematic ? MotionType.Kinematic : MotionType.Static;
            }
        }
        foreach (var l in looks)
        {
            RigidBodyShape shape = l.Collider switch
            {
                SphereCollider3D => new SphereShape(l.Size.X),
                CapsuleCollider3D => new CapsuleShape(l.Size.X, MathF.Max(SmallestSize, l.Size.Y - 2 * l.Size.X)),
                _ => new BoxShape(l.Size.X, l.Size.Y, l.Size.Z),
            };
            var offset = l.Center - item.Balance;
            if (offset.LengthSquared() > 1e-12f) shape = new TransformedShape(shape, Vec(offset));
            var part = new Part { Item = item, Collider = l.Collider, Shape = shape, Index = _nextPart++, Looks = l, Friction = -1, GivenCenter = l.Collider.Center, GivenSize = SizeOf(l.Collider) };
            item.Parts.Add(part);
            if (l.Trigger) continue;
            if (!item.Moves && l.Surface is { TriangleCount: > 0 } && TrianglesOf(l) is { Length: > 0 } triangles)
            {
                part.Triangles = triangles;
                foreach (var t in triangles) _partOf.Add(t.ShapeId, part);
                item.Body!.AddShapes(triangles, MassInertiaUpdateMode.Preserve);
                item.OnlyUpright = false;
                continue;
            }
            _partOf.Add(shape.ShapeId, part);
            item.Body!.AddShape(shape, MassInertiaUpdateMode.Preserve);
            item.Smallest = MathF.Min(item.Smallest, l.Collider is BoxCollider3D or ModelCollider3D ? MathF.Min(l.Size.X, MathF.Min(l.Size.Y, l.Size.Z)) / 2 : l.Size.X);
            if (l.Collider is BoxCollider3D or ModelCollider3D || offset.X * offset.X + offset.Z * offset.Z > 1e-10f) item.OnlyUpright = false;
        }
        if (item.Body is { } made)
        {
            if (item.Moves)
            {
                made.Position = item.Center;
                made.Orientation = item.Orientation;
                made.MotionType = MotionType.Dynamic;
            }
            item.Mass = item.GravityScale = float.NaN; // given to the new body in the next step
            item.GivenVelocity = item.GivenSpin = Vector3.Zero;
            if (spin is { } s && item.Type is not null) { made.AngularVelocity = s; item.GivenSpin = Vec(s) / DegToRad; }
        }
    }

    private static float Volume(Looks l) => l.Collider switch
    {
        SphereCollider3D => 4f / 3 * MathF.PI * l.Size.X * l.Size.X * l.Size.X,
        CapsuleCollider3D => MathF.PI * l.Size.X * l.Size.X * (4f / 3 * l.Size.X + MathF.Max(0, l.Size.Y - 2 * l.Size.X)),
        _ => l.Size.X * l.Size.Y * l.Size.Z,
    };

    /// <summary>Something else than physics moved or turned the object: a block, a component or its parent.</summary>
    private static void Place(Item item)
    {
        if (item.Body is not { } body) return;
        var center = item.Center;
        if (body.Position != center) body.Position = center;
        // Setting it makes the body forget what it touches, so not for a character that only looks another way.
        if (item.OnlyUpright && Vector3.Transform(Vector3.UnitY, item.Turn).Y > 0.999999f && item.Rigid is { CanRotate: false }) return;
        if (body.Orientation != item.Orientation) body.Orientation = item.Orientation;
    }

    private void Clear(Item item)
    {
        if (item.Body is { } body)
        {
            // Whatever rested on it has to notice that it is gone.
            foreach (var a in body.Contacts) (a.Body1 == body ? a.Body2 : a.Body1).SetActivationState(true);
            foreach (var p in item.Parts)
            {
                _partOf.Remove(p.Shape.ShapeId);
                if (p.Triangles is { } all) foreach (var t in all) _partOf.Remove(t.ShapeId);
            }
            body.BeginCollide -= SetSurface;
            _world.Remove(body);
            item.Body = null;
        }
        item.Parts.Clear();
    }

    // ---- stepping ------------------------------------------------------------------------------------------------

    public void Step(float dt)
    {
        if (_disposed || dt <= 0 || !float.IsFinite(dt)) return;
        Sync();
        var gravity = Speed(Gravity);
        if (_gravity != gravity)
        {
            _gravity = gravity;
            foreach (var i in _order) if (i.Moves) i.Body!.SetActivationState(true);
        }
        _world.SubstepCount = Math.Clamp((int)MathF.Ceiling(dt * 240 - 0.01f), 1, 24);
        foreach (var item in _order)
        {
            if (item.Rigid is not { } rigid || item.Body is not { } body) continue;
            if (item.Carrier is not null) rigid.Velocity = rigid.AngularVelocity = Vector3.Zero;
            GiveSpeeds(item, rigid, body, dt);
            if (item.Moves) GiveForces(item, rigid, body, gravity, dt);
            else rigid.VelocityBeforeHits = rigid.Velocity;
            rigid.ClearForces();
        }
        _world.Step(dt, multiThread: false);
        foreach (var item in _order)
            if (item.Rigid is { } rigid && item.Body is { } body) WriteBack(item, rigid, body);
        FindTouching();
    }

    private static void GiveSpeeds(Item item, Rigidbody3D rigid, RigidBody body, float dt)
    {
        bool turns = !item.Moves || rigid.CanRotate;
        if (item.Moves && body.AllowedMotion != (turns ? MotionAxes.All : MotionAxes.Linear))
        {
            body.AllowedMotion = turns ? MotionAxes.All : MotionAxes.Linear;
            body.SetActivationState(true);
        }
        var velocity = Speed(rigid.Velocity);
        var spin = turns ? Speed(rigid.AngularVelocity) : Vector3.Zero;
        bool given = velocity != item.GivenVelocity || spin != item.GivenSpin, changed = given; // by blocks or components, not by physics
        if (item.Moves)
        {
            // Drag. Something that sleeps has no speed to lose.
            if (rigid.LinearDamping > 0 && velocity != Vector3.Zero) { velocity *= MathF.Max(0, 1 - rigid.LinearDamping * dt); changed = true; }
            if (rigid.AngularDamping > 0 && spin != Vector3.Zero) { spin *= MathF.Max(0, 1 - rigid.AngularDamping * dt); changed = true; }
        }
        if (!changed) return;
        rigid.Velocity = velocity;
        if (turns) rigid.AngularVelocity = spin;
        bool wake = given && (velocity != Vector3.Zero || spin != Vector3.Zero || !item.Moves);
        body.Velocity = Vec(velocity);
        body.AngularVelocity = Vec(spin * DegToRad);
        (item.GivenVelocity, item.GivenSpin) = (velocity, spin);
        if (!wake) return;
        body.SetActivationState(true);
        if (!item.Moves) // a lift that starts or stops takes along what sleeps on it
            foreach (var a in body.Contacts) (a.Body1 == body ? a.Body2 : a.Body1).SetActivationState(true);
    }

    private void GiveForces(Item item, Rigidbody3D rigid, RigidBody body, Vector3 gravity, float dt)
    {
        float mass = float.IsFinite(rigid.Mass) ? Math.Clamp(rigid.Mass, 1e-4f, 1e9f) : 1;
        if (mass != item.Mass)
        {
            if (body.Shapes.Count > 0) body.SetMassInertia(mass);
            else body.SetMassInertia(JSymmetricMatrix.Identity, mass);
            item.Mass = mass;
        }
        float pull = float.IsFinite(rigid.GravityScale) ? rigid.GravityScale : 1;
        if (pull != item.GravityScale)
        {
            item.GravityScale = pull;
            body.SetActivationState(true);
        }
        var force = rigid.AccumulatedForce;
        if (!IsFinite(force)) force = Vector3.Zero;
        if (force != Vector3.Zero) body.SetActivationState(true);
        // The library works out the effect of gravity and forces at the end of a step, for the next one. Then a new body would hang in the air
        // for a step and a push would come late, so they are given here. Something asleep gets it too, in case it is woken during the step.
        var weight = gravity * pull;
        // Who stands on a slope is held by its feet: only the part of the weight that presses on the ground is left.
        bool stands = item.Stands || rigid.WalkingSteps > 0;
        if (rigid.WalkingSteps > 0) rigid.WalkingSteps--;
        if (stands && rigid is { IsGrounded: true, GroundNormal.Y: < 0.999f } && weight.Y < 0) weight = rigid.GroundNormal * Vector3.Dot(weight, rigid.GroundNormal);
        var gained = Speed((weight + force / mass) * dt);
        body.Data.DeltaVelocity = Vec(gained / _world.SubstepCount);
        rigid.VelocityBeforeHits = Vec(body.Velocity) + (body.IsActive ? gained : Vector3.Zero);
        // Something quick is followed along its way, so that it can't jump over a thin wall between two steps.
        bool quick = rigid.VelocityBeforeHits.Length() * dt > item.Smallest * 0.5f;
        if (body.EnableCcd != quick) body.EnableCcd = quick;
    }

    private void WriteBack(Item item, Rigidbody3D rigid, RigidBody body)
    {
        (rigid.GroundNormal, rigid.GroundVelocity) = (Vector3.UnitY, Vector3.Zero);
        rigid.IsGrounded = item.Moves && StandsOnSomething(body, rigid);
        var velocity = Vec(body.Velocity);
        var center = Vec(body.Position);
        var q = body.Orientation;
        if (!IsFinite(velocity) || !IsFinite(center) || !float.IsFinite(q.X + q.Y + q.Z + q.W))
        {
            // Never let one broken number spread: it stays where it was.
            body.Velocity = body.AngularVelocity = JVector.Zero;
            body.Position = item.Center;
            body.Orientation = item.Orientation;
            rigid.Velocity = rigid.AngularVelocity = item.GivenVelocity = item.GivenSpin = Vector3.Zero;
            return;
        }
        if (item.Moves)
        {
            if (velocity != item.GivenVelocity) rigid.Velocity = item.GivenVelocity = velocity;
            var spin = Vec(body.AngularVelocity) / DegToRad;
            if (rigid.CanRotate && spin != item.GivenSpin) rigid.AngularVelocity = item.GivenSpin = spin;
        }
        bool turned = item.Moves ? rigid.CanRotate : item.GivenSpin != Vector3.Zero;
        if (center == Vec(item.Center) && (!turned || q == item.Orientation)) return;

        if (turned && q != item.Orientation) item.Turn = Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W));
        else turned = false;
        item.Position = center - Vector3.Transform(item.Balance, item.Turn);
        var t = item.Object.Transform!;
        if (item.HasParent && _scene.GetParentMatrix(item.Object) is var above && Matrix4x4.Invert(above, out var inverse))
        {
            t.Position = Vector3.Transform(item.Position, inverse);
            if (turned && Matrix4x4.Decompose(above, out _, out var outer, out _)) t.Rotation = Space3D.ToDegrees(Quaternion.Inverse(outer) * item.Turn);
            item.SeenWorld = _scene.GetWorldMatrix(item.Object);
            return;
        }
        t.Position = item.SeenPosition = item.Position;
        if (turned) t.Rotation = item.SeenRotation = Space3D.ToDegrees(item.Turn);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _touching.Clear();
        _items.Clear();
        _order.Clear();
        _at.Clear();
        _partOf.Clear();
        _world.Dispose();
    }
}
