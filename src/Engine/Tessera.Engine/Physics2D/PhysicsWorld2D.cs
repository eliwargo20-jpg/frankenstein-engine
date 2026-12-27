using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Box2D.NET;
using Tessera.SceneManagement;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Worlds;

namespace Tessera.Physics2D;

/// <summary>
/// The 2D physics world of a playing scene, simulated by Box2D (v3.1, through Box2D.NET). Bodies and colliders are
/// discovered from the scene on every <see cref="Step"/>, so objects may be added, removed, activated or deactivated at
/// any time.
/// </summary>
/// <remarks>
/// <para><b>Model.</b> An active object with a <see cref="Rigidbody2D"/> (Dynamic or Kinematic) is a body; its
/// <see cref="BoxCollider2D"/>/<see cref="CircleCollider2D"/> components are its shapes, and so are solid colliders on its
/// child objects that have no Rigidbody2D of their own. Colliders on objects without a Rigidbody2D (or with BodyType
/// Static) are static, and so are the boxes returned by <see cref="IStaticColliderProvider2D"/> components (tilemaps).
/// Boxes turn with their objects. A dynamic body turns only when <see cref="Rigidbody2D.CanRotate"/> is on (otherwise it
/// keeps the rotation its Transform gives it); a kinematic body turns by its angular velocity or by scripts.</para>
/// <para><b>Step order.</b> 1) gather bodies/shapes from the scene; 2) give them to Box2D: new or changed bodies and shapes,
/// teleports made by scripts, velocities, forces, mass; touching static boxes are merged into smooth outlines so nothing
/// catches on tile seams; 3) Box2D steps (<see cref="SolverIterations"/> sub-steps, continuous collision against static
/// geometry, and against other bodies for <see cref="Rigidbody2D.Continuous"/> bodies); 4) write positions and velocities
/// back; 5) read grounding and collision contacts; 6) detect trigger overlaps (triggers are not given to Box2D);
/// 7) fire Enter/Stay/Exit callbacks.</para>
/// <para>Queries (<see cref="Raycast"/>, <see cref="OverlapBox(Vector2, Vector2, int, bool)"/>,
/// <see cref="OverlapCircle(Vector2, float, int, bool)"/>) use the positions at the end of the last step. Call
/// <see cref="SyncTransforms"/> (or set <see cref="AutoSyncTransforms"/>) to see objects moved by scripts since then.</para>
/// <para>Dispose the world when the scene stops, to free its Box2D world (a forgotten one is freed later).</para>
/// </remarks>
public sealed partial class PhysicsWorld2D : IPhysicsWorld2D, IDisposable
{

    private enum ShapeKind : byte { Static, Kinematic, Dynamic }
    private enum EventKind : byte { Enter, Stay, Exit }

    private struct Body
    {
        public GameObject Obj;
        public Transform Tr;
        public Rigidbody2D Rb;
        public bool Dynamic;
        public bool Continuous;
        public Vector2 Start, Pos, Vel, Disp;
        public float StartAngle, Angle, Cos, Sin;   // radians; Cos/Sin of Angle
        public bool Turns;                          // kinematic, or dynamic with CanRotate: Box2D may change its angle
        public float InvMass;
        public float MinHalf;
        public int FirstShape, ShapeCount;
        public bool HasSolid;
        public bool Grounded;
        public Vector2 GroundNormal;
        public BodyState State;
        public B2BodyRec Rec;                       // set while the step gives the bodies to Box2D
    }

    private struct Shape
    {
        public Component Comp;
        public GameObject Obj;
        public int Body;          // -1 = static
        public int IgnoreBody;    // body this static shape is attached to (collider under a moving body), -1 = none
        public bool NeedsAncestorCheck;
        public ShapeKind Kind;
        public bool Circle, Trigger;
        public ColliderKind2D Geo;       // Circle is Geo == Circle
        public PolygonPieces2D? Poly;    // polygon pieces (relative to the shape's centre, before turning)
        public bool OneWay;              // a one-way platform (solid shapes only)
        public Vector2 Up;               // the shape's up direction in the world (a one-way platform's open side is below)
        public Vector2 Offset;    // body shapes: in the body's frame (before its rotation); static shapes: world center
        public float LocalAngle;  // body shapes: turn relative to the body; static shapes: world angle (radians)
        public Vector2 LocalHalf; // box or capsule half size in its own frame
        public Vector2 Half;      // world-aligned half size when !Rotated (sides swapped for quarter turns); LocalHalf otherwise
        public bool Rotated;      // a box turned by something other than a whole quarter turn; always set for capsules and polygons
        public float Cos, Sin;    // of the shape's world angle when Rotated
        public float Radius;
        public int Layer;
        public float Friction, Bounce;
        public Vector2 Center, Min, Max;
    }

    private sealed class BodyState
    {
        public long Seen;
        public Vector2 LastEnd;
    }

    private readonly struct PairKey : IEquatable<PairKey>
    {
        public readonly Component A, B;
        public PairKey(Component a, Component b) { A = a; B = b; }
        public bool Equals(PairKey o) => ReferenceEquals(A, o.A) && ReferenceEquals(B, o.B);
        public override bool Equals(object? obj) => obj is PairKey k && Equals(k);
        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(A), RuntimeHelpers.GetHashCode(B));
    }

    private struct ContactRecord
    {
        public GameObject ObjA, ObjB;
        public Component ColA, ColB;
        public Vector2 Normal;   // from B towards A
        public Vector2 Point;
        public Vector2 RelVel;   // velocity of A relative to B
        public bool Trigger;
    }

    private readonly struct PendingEvent(ContactRecord contact, EventKind kind)
    {
        public readonly ContactRecord Contact = contact;
        public readonly EventKind Kind = kind;
    }

    private Body[] _bodies = new Body[64];
    private int _bodyCount;
    private Shape[] _shapes = new Shape[128];
    private int _shapeCount;
    private readonly Dictionary<GameObject, int> _bodyIndex = new(64);
    private readonly Dictionary<Rigidbody2D, BodyState> _states = new(64);
    private readonly List<Rigidbody2D> _staleStates = new();
    private readonly List<IStaticColliderProvider2D> _providers = new();
    private readonly List<StaticCollider2D> _providerBuffer = new(256);
    private readonly List<Collider2D> _colliderBuffer = new(4);

    private readonly SpatialHash2D _allGrid = new();
    private readonly List<int> _query = new(64);
    private readonly HashSet<GameObject> _resultSet = new();

    private Dictionary<PairKey, ContactRecord> _current = new(64);
    private Dictionary<PairKey, ContactRecord> _previous = new(64);
    private readonly List<PendingEvent> _events = new(64);
    private readonly List<Component> _targets = new(8);
    private readonly HashSet<object> _warned = new(ReferenceEqualityComparer.Instance);

    private long _stamp;
    private bool _snapshotValid;
    private bool _stepping;

    private static readonly ConcurrentDictionary<Type, byte> s_listenerFlags = new();
    private const byte ListensCollision = 1, ListensTrigger = 2;

    /// <summary>Creates a physics world for <paramref name="scene"/>.</summary>
    /// <param name="scene">The scene whose objects are simulated.</param>
    /// <param name="gravity">World gravity in units/s² (typically ProjectSettings.Physics.Gravity, e.g. [0, -20]).</param>
    public PhysicsWorld2D(Scene scene, Vector2 gravity)
    {
        Scene = scene ?? throw new ArgumentNullException(nameof(scene));
        Gravity = gravity;
    }

    /// <summary>The simulated scene.</summary>
    public Scene Scene { get; }

    /// <inheritdoc />
    public Vector2 Gravity { get; set; }

    /// <summary>Cell size in world units (default 2) of the grid used by triggers and queries. Roughly 1–4× the size of a typical body works best.</summary>
    public float CellSize { get; set; } = 2f;

    /// <summary>Box2D sub-steps per step (default 4, clamped to 1..16). More is stiffer and slower.</summary>
    public int SolverIterations { get; set; } = 4;

    /// <summary>Impact speed (units/s) below which contacts don't bounce, so resting bodies settle (default 1).</summary>
    public float BounceThreshold { get; set; } = 1f;

    /// <summary>Friction used for static boxes from <see cref="IStaticColliderProvider2D"/> (tilemaps), default 0.2.</summary>
    public float ProviderFriction { get; set; } = 0.2f;

    /// <summary>A kinematic body moved by more than this (units) outside the physics step is treated as teleported, not carrying riders.</summary>
    public float MaxCarryDistance { get; set; } = 4f;

    /// <summary>
    /// Apply friction against static/kinematic walls (contacts whose normal is mostly horizontal). Default false, so a
    /// platformer character pressing into a wall doesn't stick to it and top-down characters slide along walls.
    /// Floors and ceilings always use friction; dynamic–dynamic contacts always use friction.
    /// </summary>
    public bool WallFriction { get; set; }

    /// <summary>When true, every query first re-reads the scene (exact but slower). Default false: queries see the last step.</summary>
    public bool AutoSyncTransforms { get; set; }

    /// <summary>Number of steps simulated so far.</summary>
    public long StepCount { get; private set; }

    /// <summary>Bodies (dynamic + kinematic) simulated in the last step.</summary>
    public int BodyCount => _bodyCount;

    /// <summary>Shapes (all colliders, including static and provider boxes) in the last step.</summary>
    public int ShapeCount => _shapeCount;

    /// <summary>Collision and trigger contacts that were active at the end of the last step.</summary>
    public int ContactCount => _current.Count;

    /// <summary>How many other colliders each object touched in the last step.</summary>
    public IReadOnlyDictionary<GameObject, int> Touches()
    {
        var touches = new Dictionary<GameObject, int>();
        foreach (var pair in _current.Keys)
            foreach (var c in new[] { pair.A, pair.B })
                if (c.GameObject is { } o) touches[o] = touches.GetValueOrDefault(o) + 1;
        return touches;
    }

    // =====================================================================================================================
    // Step
    // =====================================================================================================================

    /// <inheritdoc />
    public void Step(float fixedDeltaTime)
    {
        if (!(fixedDeltaTime > 0) || !float.IsFinite(fixedDeltaTime)) return;
        if (_stepping || _dispatching)
        {
            WarnOnce(s_reentrantKey, "Physics2D.Step was called from inside a physics step or callback; the call was ignored.");
            return;
        }
        _stepping = true;
        try { StepCore(MathF.Min(fixedDeltaTime, 0.1f)); }
        finally { _stepping = false; }
        _dispatching = true;
        try { DispatchEvents(); }
        finally { _dispatching = false; }
    }

    private static readonly object s_reentrantKey = new();
    private bool _dispatching;

    private void StepCore(float dt)
    {
        _stamp++;
        StepCount++;
        (_previous, _current) = (_current, _previous);
        _current.Clear();

        Collect(resetGrounding: true);
        if (!EnsureBox2DWorld()) return;

        SyncToBox2D(dt);
        b2World_Step(_b2, dt, Math.Clamp(SolverIterations, 1, 16));
        EndOneWayStep();
        ReadFromBox2D();
        ReadJoints();
        WriteBack();
        RememberPositions();
        ReadContacts();
        DetectTriggers();

        // Persist per-body state and drop state of bodies that no longer exist.
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            body.State.Seen = _stamp;
            body.State.LastEnd = body.Pos;
            body.Rb.IsGrounded = body.Grounded;
            body.Rb.GroundNormal = body.Grounded ? body.GroundNormal : Vector2.Zero;
        }
        _staleStates.Clear();
        foreach (var kv in _states) if (kv.Value.Seen != _stamp) _staleStates.Add(kv.Key);
        foreach (var rb in _staleStates) _states.Remove(rb);

        _snapshotValid = true;
    }

    // =====================================================================================================================
    // Gathering
    // =====================================================================================================================

    private void Collect(bool resetGrounding)
    {
        _bodyCount = 0;
        _shapeCount = 0;
        _bodyIndex.Clear();
        _providers.Clear();
        var objects = Scene.Objects;
        bool anyAncestorChecks = false;

        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (!obj.Active) continue;
            Rigidbody2D? rb = null;
            _colliderBuffer.Clear();
            var comps = obj.Components;
            for (int c = 0; c < comps.Count; c++)
            {
                switch (comps[c])
                {
                    case Rigidbody2D r when rb is null: rb = r; break;
                    case Collider2D col: _colliderBuffer.Add(col); break;
                }
                if (comps[c] is IStaticColliderProvider2D p) _providers.Add(p);
            }
            if (rb is null && _colliderBuffer.Count == 0) continue;
            if (!Scene.IsActiveInHierarchy(obj))
            {
                RemoveTrailingProviders(obj);
                continue;
            }
            var tr = obj.Transform;
            if (tr is null) continue;

            if (rb is not null && resetGrounding)
            {
                rb.IsGrounded = false;
                rb.GroundNormal = Vector2.Zero;
            }

            PhysicsGeometry2D.GetFrame(Scene, obj, out var pos, out var scale, out var angle);
            if (!PhysicsGeometry2D.IsFinite(pos))
            {
                WarnOnce(obj, $"'{obj.Name}' has a non-finite world position; it is ignored by physics.");
                continue;
            }

            int bodyIndex = -1;
            if (rb is not null && rb.BodyType != BodyType2D.Static)
            {
                bodyIndex = AddBody(obj, tr, rb, pos, angle);
            }

            for (int c = 0; c < _colliderBuffer.Count; c++)
            {
                var col = _colliderBuffer[c];
                if (!PhysicsGeometry2D.TryGetShape(col, scale, out var geometry, out var problem))
                {
                    WarnOnce(col, $"{col.TypeName} on '{obj.Name}' is ignored: {problem}.");
                    continue;
                }
                var (offset, half, radius) = (geometry.Offset, geometry.Half, geometry.Radius);
                ref var sh = ref NewShape();
                sh.Comp = col;
                sh.Obj = obj;
                sh.Body = bodyIndex;
                sh.IgnoreBody = -1;
                sh.Geo = geometry.Kind;
                sh.Circle = geometry.Kind == ColliderKind2D.Circle;
                sh.Poly = geometry.Pieces;
                sh.LocalHalf = half;
                sh.Radius = radius;
                sh.Trigger = col.IsTrigger;
                sh.OneWay = col.OneWay && !col.IsTrigger;
                sh.Layer = Math.Clamp(col.Layer, 0, 31);
                sh.Friction = Clamp01(col.Friction);
                sh.Bounce = Clamp01(col.Bounciness);
                if (bodyIndex >= 0)
                {
                    ref var body = ref _bodies[bodyIndex];
                    sh.Kind = body.Dynamic ? ShapeKind.Dynamic : ShapeKind.Kinematic;
                    sh.Offset = offset;
                    sh.LocalAngle = 0;
                    sh.NeedsAncestorCheck = false;
                    body.ShapeCount++;
                    if (!sh.Trigger)
                    {
                        body.HasSolid = true;
                        body.MinHalf = MathF.Min(body.MinHalf, MathF.Min(half.X, half.Y));
                    }
                }
                else
                {
                    sh.Kind = ShapeKind.Static;
                    sh.Offset = pos + PhysicsGeometry2D.Rotate(offset, angle);
                    sh.LocalAngle = angle;
                    sh.NeedsAncestorCheck = obj.ParentId is not null;
                    anyAncestorChecks |= sh.NeedsAncestorCheck;
                }
                UpdateShape(ref sh);
            }
        }

        // Static colliders under a moving body move with it (through the hierarchy) and never block that body.
        if (anyAncestorChecks && _bodyCount > 0)
        {
            for (int s = 0; s < _shapeCount; s++)
            {
                ref var sh = ref _shapes[s];
                if (!sh.NeedsAncestorCheck) continue;
                int guard = Scene.Objects.Count;
                for (var p = Scene.Find(sh.Obj.ParentId); p is not null && guard-- > 0; p = Scene.Find(p.ParentId))
                    if (_bodyIndex.TryGetValue(p, out var bi)) { sh.IgnoreBody = bi; break; }
            }
        }

        CollectProviders();
    }

    private void RemoveTrailingProviders(GameObject obj)
    {
        for (int i = _providers.Count - 1; i >= 0; i--)
        {
            if (_providers[i] is Component c && ReferenceEquals(c.GameObject, obj)) _providers.RemoveAt(i);
            else break;
        }
    }

    private void CollectProviders()
    {
        for (int p = 0; p < _providers.Count; p++)
        {
            var provider = _providers[p];
            if (provider is Component pc && pc.GameObject is { } pObj && !Scene.IsActiveInHierarchy(pObj)) continue;
            _providerBuffer.Clear();
            try { provider.GetStaticColliders(Scene, _providerBuffer); }
            catch (Exception ex)
            {
                WarnOnce(provider, $"{provider.GetType().Name}.GetStaticColliders threw: {ex.Message}");
                continue;
            }
            for (int i = 0; i < _providerBuffer.Count; i++)
            {
                var sc = _providerBuffer[i];
                var owner = sc.Owner ?? provider as Component;
                var obj = owner?.GameObject;
                if (owner is null || obj is null) continue;
                var half = Vector2.Abs(sc.Size) * 0.5f;
                if (!PhysicsGeometry2D.IsFinite(sc.Center) || !PhysicsGeometry2D.IsFinite(half) || !(half.X > 0) || !(half.Y > 0))
                {
                    WarnOnce(provider, $"{provider.GetType().Name} on '{obj.Name}' returned a static collider with a non-finite or empty size; it was skipped.");
                    continue;
                }
                ref var sh = ref NewShape();
                sh.Comp = owner;
                sh.Obj = obj;
                sh.Body = -1;
                sh.IgnoreBody = -1;
                sh.NeedsAncestorCheck = false;
                sh.Kind = ShapeKind.Static;
                sh.Circle = false;
                sh.Geo = ColliderKind2D.Box;
                sh.Poly = null;
                sh.OneWay = false;
                sh.Trigger = sc.IsTrigger;
                sh.Layer = Math.Clamp(sc.Layer, 0, 31);
                sh.Friction = Clamp01(ProviderFriction);
                sh.Bounce = 0;
                sh.Offset = sc.Center;
                sh.LocalAngle = 0;
                sh.LocalHalf = half;
                sh.Radius = 0;
                UpdateShape(ref sh);
            }
        }
    }

    private int AddBody(GameObject obj, Transform tr, Rigidbody2D rb, Vector2 pos, float angle)
    {
        if (_bodyCount == _bodies.Length) Array.Resize(ref _bodies, _bodyCount * 2);
        int index = _bodyCount++;
        if (!_states.TryGetValue(rb, out var state))
        {
            state = new BodyState { Seen = long.MinValue };
            _states[rb] = state;
        }
        var vel = rb.Velocity;
        if (!PhysicsGeometry2D.IsFinite(vel))
        {
            WarnOnce(rb, $"Rigidbody2D on '{obj.Name}' has a non-finite velocity; it was reset to zero.");
            vel = Vector2.Zero;
            rb.Velocity = vel;
        }
        float mass = rb.Mass;
        if (!(mass > 0) || !float.IsFinite(mass)) mass = 1f;
        _bodies[index] = new Body
        {
            Obj = obj,
            Tr = tr,
            Rb = rb,
            Dynamic = rb.BodyType == BodyType2D.Dynamic,
            Continuous = rb.Continuous,
            Start = pos,
            Pos = pos,
            StartAngle = angle,
            Angle = angle,
            Cos = MathF.Cos(angle),
            Sin = MathF.Sin(angle),
            Turns = rb.BodyType == BodyType2D.Kinematic || rb.CanRotate,
            Vel = vel,
            InvMass = 1f / MathF.Max(mass, 0.0001f),
            MinHalf = float.MaxValue,
            FirstShape = _shapeCount,
            State = state,
        };
        _bodyIndex[obj] = index;
        return index;
    }

    private ref Shape NewShape()
    {
        if (_shapeCount == _shapes.Length) Array.Resize(ref _shapes, _shapeCount * 2);
        return ref _shapes[_shapeCount++];
    }

    private void UpdateShape(ref Shape sh)
    {
        if (sh.Body >= 0)
        {
            ref var body = ref _bodies[sh.Body];
            Place(ref sh, body.Pos + PhysicsGeometry2D.Rotate(sh.Offset, body.Cos, body.Sin), body.Angle + sh.LocalAngle);
        }
        else Place(ref sh, sh.Offset, sh.LocalAngle);
    }

    /// <summary>Puts a shape at a world center and angle, and works out its bounds.</summary>
    private static void Place(ref Shape sh, Vector2 center, float angle)
    {
        sh.Center = center;
        sh.Up = PhysicsGeometry2D.Rotate(Vector2.UnitY, angle);
        if (sh.Geo is ColliderKind2D.Capsule or ColliderKind2D.Polygon)
        {
            sh.Half = sh.LocalHalf;
            sh.Rotated = true;
            sh.Cos = MathF.Cos(angle);
            sh.Sin = MathF.Sin(angle);
            AnyBounds(ref sh, out sh.Min, out sh.Max);
            return;
        }
        if (sh.Circle)
        {
            sh.Half = new Vector2(sh.Radius);
            sh.Rotated = false;
            sh.Cos = 1;
            sh.Sin = 0;
        }
        else PhysicsGeometry2D.Orient(sh.LocalHalf, angle, out sh.Half, out sh.Cos, out sh.Sin, out sh.Rotated);
        var ext = sh.Rotated ? PhysicsGeometry2D.BoundsHalf(sh.Half, sh.Cos, sh.Sin) : sh.Half;
        sh.Min = sh.Center - ext;
        sh.Max = sh.Center + ext;
    }

    private void UpdateBodyShapes(int b)
    {
        ref var body = ref _bodies[b];
        body.Cos = MathF.Cos(body.Angle);
        body.Sin = MathF.Sin(body.Angle);
        int end = body.FirstShape + body.ShapeCount;
        for (int s = body.FirstShape; s < end; s++) UpdateShape(ref _shapes[s]);
    }

    private static float Clamp01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;

    // =====================================================================================================================
    // Narrow phase
    // =====================================================================================================================

    /// <summary>Overlap test between two shapes; <paramref name="normal"/> points from B towards A, <paramref name="depth"/> &gt; 0 when overlapping.</summary>
    private static bool Collide(ref Shape a, ref Shape b, out Vector2 normal, out float depth)
    {
        if (a.Geo > ColliderKind2D.Circle || b.Geo > ColliderKind2D.Circle) return CollideAny(ref a, ref b, out normal, out depth);
        if (!a.Circle && !b.Circle)
        {
            if (!a.Rotated && !b.Rotated) return BoxBox(a.Center, a.Half, b.Center, b.Half, out normal, out depth);
            return TurnedBoxBox(a.Center, a.Half, a.Cos, a.Sin, b.Center, b.Half, b.Cos, b.Sin, out normal, out depth);
        }
        if (a.Circle && b.Circle) return CircleCircle(a.Center, a.Radius, b.Center, b.Radius, out normal, out depth);
        if (a.Circle) return CircleTurnedBox(a.Center, a.Radius, ref b, out normal, out depth);
        bool hit = CircleTurnedBox(b.Center, b.Radius, ref a, out normal, out depth);
        normal = -normal;
        return hit;
    }

    /// <summary>Circle vs a box shape that may be turned; normal from the box towards the circle.</summary>
    private static bool CircleTurnedBox(Vector2 c, float r, ref Shape box, out Vector2 normal, out float depth)
    {
        if (!box.Rotated) return CircleBox(c, r, box.Center, box.Half, out normal, out depth);
        var local = PhysicsGeometry2D.Rotate(c - box.Center, box.Cos, -box.Sin);
        bool hit = CircleBox(local, r, Vector2.Zero, box.Half, out var n, out depth);
        normal = PhysicsGeometry2D.Rotate(n, box.Cos, box.Sin);
        return hit;
    }

    /// <summary>Separating-axis test of two turned boxes; normal from B towards A.</summary>
    private static bool TurnedBoxBox(Vector2 ac, Vector2 ah, float acos, float asin, Vector2 bc, Vector2 bh, float bcos, float bsin,
        out Vector2 normal, out float depth)
    {
        Span<Vector2> axes = [new(acos, asin), new(-asin, acos), new(bcos, bsin), new(-bsin, bcos)];
        var d = ac - bc;
        normal = default;
        depth = float.MaxValue;
        foreach (var n in axes)
        {
            float ra = ah.X * MathF.Abs(Vector2.Dot(axes[0], n)) + ah.Y * MathF.Abs(Vector2.Dot(axes[1], n));
            float rb = bh.X * MathF.Abs(Vector2.Dot(axes[2], n)) + bh.Y * MathF.Abs(Vector2.Dot(axes[3], n));
            float dist = Vector2.Dot(d, n);
            float overlap = ra + rb - MathF.Abs(dist);
            if (overlap <= 0) { normal = default; depth = 0; return false; }
            if (overlap < depth)
            {
                depth = overlap;
                normal = dist < 0 ? -n : n;
            }
        }
        return true;
    }

    private static bool BoxBox(Vector2 ac, Vector2 ah, Vector2 bc, Vector2 bh, out Vector2 normal, out float depth)
    {
        var d = ac - bc;
        float px = ah.X + bh.X - MathF.Abs(d.X);
        float py = ah.Y + bh.Y - MathF.Abs(d.Y);
        if (px <= 0 || py <= 0) { normal = default; depth = 0; return false; }
        if (px < py) { normal = new Vector2(d.X < 0 ? -1 : 1, 0); depth = px; }
        else { normal = new Vector2(0, d.Y < 0 ? -1 : 1); depth = py; }
        return true;
    }

    private static bool CircleCircle(Vector2 ac, float ar, Vector2 bc, float br, out Vector2 normal, out float depth)
    {
        var d = ac - bc;
        float r = ar + br;
        float dist2 = d.LengthSquared();
        if (dist2 >= r * r) { normal = default; depth = 0; return false; }
        float dist = MathF.Sqrt(dist2);
        normal = dist > 1e-7f ? d / dist : new Vector2(0, 1);
        depth = r - dist;
        return true;
    }

    /// <summary>Circle A vs box B; normal from the box towards the circle.</summary>
    private static bool CircleBox(Vector2 c, float r, Vector2 bc, Vector2 bh, out Vector2 normal, out float depth)
    {
        var min = bc - bh;
        var max = bc + bh;
        var closest = Vector2.Clamp(c, min, max);
        var d = c - closest;
        float dist2 = d.LengthSquared();
        if (dist2 > 1e-12f)
        {
            if (dist2 >= r * r) { normal = default; depth = 0; return false; }
            float dist = MathF.Sqrt(dist2);
            normal = d / dist;
            depth = r - dist;
            return true;
        }
        // Center inside the box: push out through the nearest face.
        float left = c.X - min.X, right = max.X - c.X, down = c.Y - min.Y, up = max.Y - c.Y;
        float m = MathF.Min(MathF.Min(left, right), MathF.Min(down, up));
        if (m == up) normal = new Vector2(0, 1);
        else if (m == down) normal = new Vector2(0, -1);
        else if (m == left) normal = new Vector2(-1, 0);
        else normal = new Vector2(1, 0);
        depth = m + r;
        return true;
    }

    // =====================================================================================================================
    // Write back
    // =====================================================================================================================

    private void WriteBack()
    {
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            if (body.Rb.IsAsleep && body.Rec.Resting) continue;
            if (body.Dynamic) body.Rb.Velocity = body.Vel;
            var tr = body.Tr;
            var parent = Scene.Find(body.Obj.ParentId);

            float turn = body.Turns ? PhysicsGeometry2D.WrapAngle(body.Angle - body.StartAngle) : 0f;
            if (turn != 0)
            {
                // A mirrored parent turns its children the other way.
                if (parent is not null)
                {
                    var pm = Scene.GetWorldMatrix(parent);
                    if (pm.M11 * pm.M22 - pm.M12 * pm.M21 < 0) turn = -turn;
                }
                tr.Rotation = tr.Rotation with { Z = tr.Rotation.Z + turn * (180f / MathF.PI) };
            }

            var delta = body.Pos - body.Start;
            if (delta == Vector2.Zero) continue;
            if (!PhysicsGeometry2D.IsFinite(delta))
            {
                WarnOnce(body.Rb, $"Physics produced a non-finite position for '{body.Obj.Name}'; the move was discarded.");
                body.Pos = body.Start;
                continue;
            }
            var local = tr.Position;
            if (parent is null)
            {
                tr.Position = new Vector3(local.X + delta.X, local.Y + delta.Y, local.Z);
                continue;
            }
            if (!Matrix4x4.Invert(Scene.GetWorldMatrix(parent), out var inv))
            {
                WarnOnce(body.Tr, $"Cannot move '{body.Obj.Name}': its parent '{parent.Name}' has a zero scale.");
                continue;
            }
            var ld = Vector3.TransformNormal(new Vector3(delta, 0), inv);
            tr.Position = new Vector3(local.X + ld.X, local.Y + ld.Y, local.Z);
        }
    }

    // =====================================================================================================================
    // Triggers and contacts
    // =====================================================================================================================

    /// <summary>The body a shape moves with: its own body, or the body it is attached to through the hierarchy (-1 = none).</summary>
    private static int MovingBody(ref Shape sh) => sh.Body >= 0 ? sh.Body : sh.IgnoreBody;

    /// <summary>Displacement of the shape's moving body during this step (zero for truly static shapes).</summary>
    private Vector2 StepDisplacement(ref Shape sh)
    {
        int b = MovingBody(ref sh);
        return b >= 0 ? _bodies[b].Pos - _bodies[b].Start : Vector2.Zero;
    }

    /// <summary>
    /// Colliders on a child of a moving body were placed at the body's start position (they are static shapes that must
    /// not block their own body). Before trigger detection, move them by the body's displacement so they are tested where
    /// they really are at the end of the step.
    /// </summary>
    private void FollowAttachedShapes()
    {
        for (int s = 0; s < _shapeCount; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Body >= 0 || sh.IgnoreBody < 0) continue;
            ref var parent = ref _bodies[sh.IgnoreBody];
            float turn = parent.Angle - parent.StartAngle;
            var d = parent.Pos - parent.Start;
            if (d == Vector2.Zero && turn == 0) continue;
            var center = parent.Pos + PhysicsGeometry2D.Rotate(sh.Offset - parent.Start, turn);
            Place(ref sh, center, sh.LocalAngle + turn);
        }
    }

    /// <summary>Bounds covering the shape at the start and end of the step (so fast movers can't skip triggers).</summary>
    private void SweptBounds(ref Shape sh, out Vector2 min, out Vector2 max)
    {
        var d = StepDisplacement(ref sh);
        min = Vector2.Min(sh.Min, sh.Min - d);
        max = Vector2.Max(sh.Max, sh.Max - d);
    }

    private void BuildAllGrid()
    {
        _allGrid.Clear(CellSize, _shapeCount);
        for (int s = 0; s < _shapeCount; s++)
        {
            SweptBounds(ref _shapes[s], out var min, out var max);
            _allGrid.Insert(s, min, max);
        }
    }

    private void DetectTriggers()
    {
        FollowAttachedShapes();
        bool any = false;
        for (int s = 0; s < _shapeCount && !any; s++) any = _shapes[s].Trigger;
        if (!any)
        {
            _allGrid.Clear(CellSize, 0); // the first question about the world (a ray, "what is here?") fills it
            return;
        }
        BuildAllGrid();
        for (int s = 0; s < _shapeCount; s++)
        {
            if (!_shapes[s].Trigger) continue;
            SweptBounds(ref _shapes[s], out var qMin, out var qMax);
            _allGrid.Query(qMin, qMax, _query);
            for (int q = 0; q < _query.Count; q++)
            {
                int o = _query[q];
                if (o == s) continue;
                ref var a = ref _shapes[s];
                ref var b = ref _shapes[o];
                if (b.Trigger && o < s) continue; // trigger-trigger pairs are handled once
                if (ReferenceEquals(a.Obj, b.Obj)) continue;
                int ma = MovingBody(ref a), mb = MovingBody(ref b);
                if (ma < 0 && mb < 0) continue; // two truly static shapes never generate events
                if (ma >= 0 && ma == mb) continue;
                if (!Collide(ref a, ref b, out var n, out var depth) || depth <= 0)
                {
                    // Not overlapping at the end of the step: did one of them pass through the other during it?
                    if (!SweptOverlap(ref a, ref b, out n)) continue;
                }
                var va = ma >= 0 ? _bodies[ma].Vel : Vector2.Zero;
                var vb = mb >= 0 ? _bodies[mb].Vel : Vector2.Zero;
                RecordContact(s, o, n, (a.Center + b.Center) * 0.5f, va - vb, trigger: true);
            }
        }
    }

    /// <summary>
    /// Swept test of two shapes' motion during this step (circles approximated by their bounding boxes): true when A's path
    /// relative to B crosses B. <paramref name="normal"/> points from B towards A at first contact.
    /// </summary>
    private bool SweptOverlap(ref Shape a, ref Shape b, out Vector2 normal)
    {
        normal = Vector2.Zero;
        var da = StepDisplacement(ref a);
        var db = StepDisplacement(ref b);
        var rel = da - db;
        if (rel.LengthSquared() < 1e-12f) return false;
        var ha = (a.Max - a.Min) * 0.5f; // bounds of turned boxes
        var hb = (b.Max - b.Min) * 0.5f;
        var ext = ha + hb;
        var aStart = a.Center - da;
        var bStart = b.Center - db;
        if (!RayBox(aStart, rel, bStart - ext, bStart + ext, out var tIn, out var tOut, out normal)) return false;
        if (tIn > 1f || tOut < 0f) return false;
        if (normal == Vector2.Zero) normal = -Vector2.Normalize(rel);
        return true;
    }

    private ContactRecord RecordContact(int sa, int sb, Vector2 normal, Vector2 point, Vector2 relVel, bool trigger)
    {
        ref var a = ref _shapes[sa];
        ref var b = ref _shapes[sb];
        var record = new ContactRecord
        {
            ObjA = a.Obj, ColA = a.Comp, ObjB = b.Obj, ColB = b.Comp,
            Normal = normal, Point = point, RelVel = relVel, Trigger = trigger,
        };
        if (!IsCanonical(a.Comp, b.Comp))
        {
            record = new ContactRecord
            {
                ObjA = b.Obj, ColA = b.Comp, ObjB = a.Obj, ColB = a.Comp,
                Normal = -normal, Point = point, RelVel = -relVel, Trigger = trigger,
            };
        }
        _current.TryAdd(new PairKey(record.ColA, record.ColB), record);
        return record;
    }

    /// <summary>
    /// Stable side order for a contact pair, so callback order (A's callbacks run before B's) is the same in every process:
    /// component ids are unique within a scene and saved in the file. Identity hashes are only a last-resort tie-break.
    /// </summary>
    private static bool IsCanonical(Component a, Component b)
    {
        int byId = string.CompareOrdinal(a.Id, b.Id);
        if (byId != 0) return byId < 0;
        return RuntimeHelpers.GetHashCode(a) <= RuntimeHelpers.GetHashCode(b);
    }

    private void DispatchEvents()
    {
        _events.Clear();
        foreach (var kv in _current)
            if (Heard(kv.Value)) _events.Add(new PendingEvent(kv.Value, _previous.ContainsKey(kv.Key) ? EventKind.Stay : EventKind.Enter));
        foreach (var kv in _previous)
            if (Heard(kv.Value) && !_current.ContainsKey(kv.Key)) _events.Add(new PendingEvent(kv.Value, EventKind.Exit));
        if (_events.Count == 0) return;

        // Enter first, then Stay, then Exit, each in a deterministic (insertion) order.
        for (int pass = 0; pass < 3; pass++)
        {
            var kind = (EventKind)pass;
            for (int i = 0; i < _events.Count; i++)
            {
                var ev = _events[i];
                if (ev.Kind != kind) continue;
                var c = ev.Contact;
                Deliver(c.ObjA, c.ObjB, c.ColA, c.ColB, c.Normal, c.Point, c.RelVel, c.Trigger, kind);
                Deliver(c.ObjB, c.ObjA, c.ColB, c.ColA, -c.Normal, c.Point, -c.RelVel, c.Trigger, kind);
            }
        }
        _events.Clear();
    }

    /// <summary>True when a component on either object wants to know: most crates and walls have nobody who listens.</summary>
    private static bool Heard(in ContactRecord contact)
    {
        byte need = contact.Trigger ? ListensTrigger : ListensCollision;
        return Listens(contact.ObjA, need) || Listens(contact.ObjB, need);
    }

    private static bool Listens(GameObject o, byte need)
    {
        var comps = o.Components;
        for (int i = 0; i < comps.Count; i++)
            if ((Flags(comps[i]) & need) != 0) return true;
        return false;
    }

    private void Deliver(GameObject target, GameObject other, Component thisCollider, Component otherCollider,
        Vector2 normal, Vector2 point, Vector2 relVel, bool trigger, EventKind kind)
    {
        if (!ReferenceEquals(target.Scene, Scene) || !Scene.IsActiveInHierarchy(target)) return;
        byte need = trigger ? ListensTrigger : ListensCollision;
        _targets.Clear();
        var comps = target.Components;
        for (int i = 0; i < comps.Count; i++)
            if ((Flags(comps[i]) & need) != 0) _targets.Add(comps[i]);
        if (_targets.Count == 0) return;

        var info = new Collision2D
        {
            Other = other, OtherCollider = otherCollider, ThisCollider = thisCollider,
            Normal = normal, Point = point, RelativeVelocity = relVel, IsTrigger = trigger,
        };
        for (int i = 0; i < _targets.Count; i++)
        {
            var comp = _targets[i];
            if (!ReferenceEquals(comp.GameObject, target) || !ReferenceEquals(target.Scene, Scene)) continue; // removed by an earlier callback
            try
            {
                switch (kind, trigger)
                {
                    case (EventKind.Enter, false): comp.OnCollisionEnter2D(info); break;
                    case (EventKind.Stay, false): comp.OnCollisionStay2D(info); break;
                    case (EventKind.Exit, false): comp.OnCollisionExit2D(info); break;
                    case (EventKind.Enter, true): comp.OnTriggerEnter2D(info); break;
                    case (EventKind.Stay, true): comp.OnTriggerStay2D(info); break;
                    case (EventKind.Exit, true): comp.OnTriggerExit2D(info); break;
                }
            }
            catch (Exception ex)
            {
                var name = (trigger ? "OnTrigger" : "OnCollision") + kind + "2D";
                Log.Error("physics", $"{comp.TypeName}.{name} on '{target.Name}' threw: {ex.Message}");
            }
        }
    }

    /// <summary>What the component listens for, remembered on it: asked for every contact in every step.</summary>
    private static byte Flags(Component c)
    {
        if (c.Listens == Component.NotAsked) c.Listens = ListenerFlags(c.GetType());
        return c.Listens;
    }

    private static byte ListenerFlags(Type type) => s_listenerFlags.GetOrAdd(type, static t =>
    {
        byte flags = 0;
        if (Overrides(t, nameof(Component.OnCollisionEnter2D)) || Overrides(t, nameof(Component.OnCollisionStay2D)) || Overrides(t, nameof(Component.OnCollisionExit2D)))
            flags |= ListensCollision;
        if (Overrides(t, nameof(Component.OnTriggerEnter2D)) || Overrides(t, nameof(Component.OnTriggerStay2D)) || Overrides(t, nameof(Component.OnTriggerExit2D)))
            flags |= ListensTrigger;
        return flags;
    });

    private static bool Overrides(Type t, string method)
    {
        var m = t.GetMethod(method, BindingFlags.Public | BindingFlags.Instance, [typeof(Collision2D)]);
        return m is not null && m.DeclaringType != typeof(Component);
    }

    private void WarnOnce(object key, string message)
    {
        if (_warned.Count > 4096) _warned.Clear();
        if (_warned.Add(key)) Log.Warn("physics", message);
    }

    // =====================================================================================================================
    // Queries
    // =====================================================================================================================

    /// <summary>
    /// Re-reads collider positions from the scene so queries see objects moved since the last step (scripts teleporting
    /// objects, newly created objects). Does not move anything or fire callbacks.
    /// </summary>
    public void SyncTransforms()
    {
        if (_stepping) return;
        Collect(resetGrounding: false);
        BuildAllGrid();
        _snapshotValid = true;
    }

    private void EnsureSnapshot()
    {
        if (_stepping) return; // during a step the arrays are current
        if (!_snapshotValid || AutoSyncTransforms) SyncTransforms();
        else if (!_allGrid.HasItems && _shapeCount > 0) BuildAllGrid();
    }

    private bool IsQueryable(ref Shape sh, int layerMask)
    {
        if ((layerMask & (1 << sh.Layer)) == 0) return false;
        var obj = sh.Obj;
        return ReferenceEquals(obj.Scene, Scene) && obj.Active && ReferenceEquals(sh.Comp.GameObject, obj);
    }

    /// <inheritdoc />
    public RaycastHit2D? Raycast(Vector2 origin, Vector2 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null)
    {
        if (!PhysicsGeometry2D.IsFinite(origin) || !PhysicsGeometry2D.IsFinite(direction) || float.IsNaN(maxDistance) || maxDistance < 0) return null;
        float len = direction.Length();
        if (len < 1e-8f) return null;
        var d = direction / len;
        EnsureSnapshot();
        if (!_allGrid.HasItems) return null;

        // Clip the ray to the world bounds so infinite rays terminate.
        var bMin = _allGrid.BoundsMin - Vector2.One;
        var bMax = _allGrid.BoundsMax + Vector2.One;
        if (!RayBox(origin, d, bMin, bMax, out var tEnter, out var tExit, out _)) return null;
        float t0 = MathF.Max(0, tEnter);
        float t1 = MathF.Min(maxDistance, tExit);
        if (t0 > t1) return null;

        float best = float.MaxValue;
        int bestShape = -1;
        var bestNormal = Vector2.Zero;
        _allGrid.BeginQuery();
        foreach (var id in _allGrid.Oversized)
            if (_allGrid.TryMark(id)) TestRay(id, origin, d, t1, layerMask, ignore, ref best, ref bestShape, ref bestNormal);

        float cell = _allGrid.CellSize;
        var p = origin + d * t0;
        int cx = _allGrid.Cell(p.X), cy = _allGrid.Cell(p.Y);
        int stepX = d.X > 0 ? 1 : d.X < 0 ? -1 : 0;
        int stepY = d.Y > 0 ? 1 : d.Y < 0 ? -1 : 0;
        float tMaxX = stepX > 0 ? ((cx + 1) * cell - origin.X) / d.X : stepX < 0 ? (cx * cell - origin.X) / d.X : float.PositiveInfinity;
        float tMaxY = stepY > 0 ? ((cy + 1) * cell - origin.Y) / d.Y : stepY < 0 ? (cy * cell - origin.Y) / d.Y : float.PositiveInfinity;
        float tDeltaX = stepX != 0 ? cell / MathF.Abs(d.X) : float.PositiveInfinity;
        float tDeltaY = stepY != 0 ? cell / MathF.Abs(d.Y) : float.PositiveInfinity;

        for (int guard = 0; guard < 200_000; guard++)
        {
            _query.Clear();
            _allGrid.CollectCell(cx, cy, _query);
            for (int i = 0; i < _query.Count; i++) TestRay(_query[i], origin, d, t1, layerMask, ignore, ref best, ref bestShape, ref bestNormal);
            float tNext = MathF.Min(tMaxX, tMaxY);
            if (best <= tNext || tNext > t1) break;
            if (tMaxX < tMaxY) { cx += stepX; tMaxX += tDeltaX; }
            else { cy += stepY; tMaxY += tDeltaY; }
        }

        if (bestShape < 0) return null;
        ref var hit = ref _shapes[bestShape];
        return new RaycastHit2D(hit.Obj, hit.Comp, origin + d * best, bestNormal, best);
    }

    private void TestRay(int id, Vector2 origin, Vector2 d, float maxT, int layerMask, GameObject? ignore,
        ref float best, ref int bestShape, ref Vector2 bestNormal)
    {
        ref var sh = ref _shapes[id];
        if (sh.Trigger) return;
        if (ignore is not null && (ReferenceEquals(sh.Obj, ignore) || (sh.IgnoreBody >= 0 && sh.IgnoreBody < _bodyCount && ReferenceEquals(_bodies[sh.IgnoreBody].Obj, ignore)))) return;
        float t;
        Vector2 n;
        if (sh.Geo > ColliderKind2D.Circle)
        {
            if (!RayAny(ref sh, origin, d, maxT, out t, out n)) return;
        }
        else if (sh.Circle)
        {
            if (!RayCircle(origin, d, sh.Center, sh.Radius, out t, out n)) return;
        }
        else if (!sh.Rotated)
        {
            if (!RayBox(origin, d, sh.Min, sh.Max, out var tIn, out var tOut, out n)) return;
            if (tOut < 0) return;
            if (tIn < 0) { t = 0; n = -d; } else t = tIn;
        }
        else
        {
            // Test in the box's own frame, then turn the normal back.
            var lo = PhysicsGeometry2D.Rotate(origin - sh.Center, sh.Cos, -sh.Sin);
            var ld = PhysicsGeometry2D.Rotate(d, sh.Cos, -sh.Sin);
            if (!RayBox(lo, ld, -sh.Half, sh.Half, out var tIn, out var tOut, out n)) return;
            if (tOut < 0) return;
            if (tIn < 0) { t = 0; n = -d; }
            else { t = tIn; n = PhysicsGeometry2D.Rotate(n, sh.Cos, sh.Sin); }
        }
        if (t > maxT || t >= best) return;
        if (!IsQueryable(ref sh, layerMask)) return;
        best = t;
        bestShape = id;
        bestNormal = n;
    }

    /// <summary>Slab test. Returns the entry/exit distances along the ray (entry may be negative when the origin is inside).</summary>
    private static float Axis(Vector2 v, int axis) => axis == 0 ? v.X : v.Y;

    private static bool RayBox(Vector2 o, Vector2 d, Vector2 min, Vector2 max, out float tIn, out float tOut, out Vector2 normal)
    {
        tIn = float.NegativeInfinity;
        tOut = float.PositiveInfinity;
        normal = Vector2.Zero;
        for (int axis = 0; axis < 2; axis++)
        {
            float oa = Axis(o, axis), da = Axis(d, axis), mn = Axis(min, axis), mx = Axis(max, axis);
            if (MathF.Abs(da) < 1e-12f)
            {
                if (oa < mn || oa > mx) return false;
                continue;
            }
            float inv = 1f / da;
            float t1 = (mn - oa) * inv, t2 = (mx - oa) * inv;
            float sign = -1;
            if (t1 > t2) { (t1, t2) = (t2, t1); sign = 1; }
            if (t1 > tIn)
            {
                tIn = t1;
                normal = axis == 0 ? new Vector2(sign, 0) : new Vector2(0, sign);
            }
            if (t2 < tOut) tOut = t2;
            if (tIn > tOut) return false;
        }
        return tOut >= 0;
    }

    private static bool RayCircle(Vector2 o, Vector2 d, Vector2 c, float r, out float t, out Vector2 normal)
    {
        var m = o - c;
        float b = Vector2.Dot(m, d);
        float cc = Vector2.Dot(m, m) - r * r;
        t = 0;
        normal = default;
        if (cc > 0 && b > 0) return false;
        float disc = b * b - cc;
        if (disc < 0) return false;
        if (cc <= 0) { t = 0; normal = -d; return true; } // origin inside
        t = -b - MathF.Sqrt(disc);
        if (t < 0) t = 0;
        var p = o + d * t;
        normal = Vector2.Normalize(p - c);
        return true;
    }

    /// <inheritdoc />
    public IReadOnlyList<GameObject> OverlapBox(Vector2 center, Vector2 size, int layerMask = -1, bool includeTriggers = false)
    {
        var list = new List<GameObject>();
        OverlapBox(center, size, list, layerMask, includeTriggers);
        return list;
    }

    /// <summary>Non-allocating <see cref="OverlapBox(Vector2, Vector2, int, bool)"/>: clears and fills <paramref name="results"/>, returns the count.</summary>
    public int OverlapBox(Vector2 center, Vector2 size, List<GameObject> results, int layerMask = -1, bool includeTriggers = false)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if (!PhysicsGeometry2D.IsFinite(center) || !PhysicsGeometry2D.IsFinite(size)) return 0;
        var half = Vector2.Abs(size) * 0.5f;
        EnsureSnapshot();
        var min = center - half;
        var max = center + half;
        _allGrid.Query(min, max, _query);
        _resultSet.Clear();
        Piece? query = null;
        for (int i = 0; i < _query.Count; i++)
        {
            ref var sh = ref _shapes[_query[i]];
            if (sh.Trigger && !includeTriggers) continue;
            if (sh.Geo > ColliderKind2D.Circle)
            {
                query ??= new Piece { Polygon = b2MakeOffsetBox(half.X, half.Y, ToB2(center), new B2Rot(1, 0)) };
                var q = query.Value;
                if (OverlapsPiece(ref sh, ref q) && IsQueryable(ref sh, layerMask) && _resultSet.Add(sh.Obj)) results.Add(sh.Obj);
                continue;
            }
            bool hit = sh.Circle
                ? CircleBox(sh.Center, sh.Radius, center, half, out _, out var depth) && depth > 0
                : sh.Rotated
                    ? TurnedBoxBox(center, half, 1, 0, sh.Center, sh.Half, sh.Cos, sh.Sin, out _, out var turnedDepth) && turnedDepth > 0
                    : sh.Min.X < max.X && sh.Max.X > min.X && sh.Min.Y < max.Y && sh.Max.Y > min.Y;
            if (hit && IsQueryable(ref sh, layerMask) && _resultSet.Add(sh.Obj)) results.Add(sh.Obj);
        }
        return results.Count;
    }

    /// <inheritdoc />
    public IReadOnlyList<GameObject> OverlapCircle(Vector2 center, float radius, int layerMask = -1, bool includeTriggers = false)
    {
        var list = new List<GameObject>();
        OverlapCircle(center, radius, list, layerMask, includeTriggers);
        return list;
    }

    /// <summary>Non-allocating <see cref="OverlapCircle(Vector2, float, int, bool)"/>: clears and fills <paramref name="results"/>, returns the count.</summary>
    public int OverlapCircle(Vector2 center, float radius, List<GameObject> results, int layerMask = -1, bool includeTriggers = false)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if (!PhysicsGeometry2D.IsFinite(center) || !float.IsFinite(radius) || radius < 0) return 0;
        EnsureSnapshot();
        var ext = new Vector2(radius);
        _allGrid.Query(center - ext, center + ext, _query);
        _resultSet.Clear();
        for (int i = 0; i < _query.Count; i++)
        {
            ref var sh = ref _shapes[_query[i]];
            if (sh.Trigger && !includeTriggers) continue;
            float depth;
            if (sh.Geo > ColliderKind2D.Circle)
            {
                var q = new Piece { IsCircle = true, Circle = new B2Circle(ToB2(center), radius) };
                if (OverlapsPiece(ref sh, ref q) && IsQueryable(ref sh, layerMask) && _resultSet.Add(sh.Obj)) results.Add(sh.Obj);
                continue;
            }
            bool hit = sh.Circle
                ? CircleCircle(center, radius, sh.Center, sh.Radius, out _, out depth)
                : CircleTurnedBox(center, radius, ref sh, out _, out depth);
            if (hit && depth > 0 && IsQueryable(ref sh, layerMask) && _resultSet.Add(sh.Obj)) results.Add(sh.Obj);
        }
        return results.Count;
    }

    // =====================================================================================================================
    // Debug
    // =====================================================================================================================

    /// <summary>Calls <paramref name="visit"/>(point, normal from B to A, isTrigger) for every contact active after the last step.</summary>
    public void ForEachContact(Action<Vector2, Vector2, bool> visit)
    {
        ArgumentNullException.ThrowIfNull(visit);
        foreach (var kv in _current) visit(kv.Value.Point, kv.Value.Normal, kv.Value.Trigger);
    }
}
