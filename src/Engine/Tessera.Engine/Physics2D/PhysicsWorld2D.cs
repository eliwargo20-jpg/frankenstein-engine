using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics2D;

/// <summary>
/// The 2D physics world of a playing scene: an arcade-style, platformer-quality simulation of axis-aligned boxes and
/// circles. Bodies and colliders are discovered from the scene on every <see cref="Step"/>, so objects may be added,
/// removed, activated or deactivated at any time.
/// </summary>
/// <remarks>
/// <para><b>Model.</b> An active object with a <see cref="Rigidbody2D"/> (Dynamic or Kinematic) is a body; its
/// <see cref="BoxCollider2D"/>/<see cref="CircleCollider2D"/> components are its shapes. Colliders on objects without a
/// Rigidbody2D (or with BodyType Static) are static, and so are the boxes returned by
/// <see cref="IStaticColliderProvider2D"/> components (tilemaps). Rotation is ignored: boxes are always axis-aligned.</para>
/// <para><b>Step order.</b> 1) gather bodies/shapes; 2) move kinematic bodies by their velocity; 3) integrate dynamic
/// velocity (semi-implicit Euler: gravity·gravityScale + force/mass, then damping); 4) for every dynamic body: carry it
/// with the kinematic body it stood on, push it out of anything it overlaps, then move it X-then-Y with swept AABB
/// tests (sub-stepped for fast or continuous bodies) and circle/box contact resolution; 5) resolve dynamic–dynamic
/// contacts (positional correction split by inverse mass, restitution and friction impulses); 6) write positions and
/// velocities back; 7) detect trigger overlaps; 8) fire Enter/Stay/Exit callbacks.</para>
/// <para>Queries (<see cref="Raycast"/>, <see cref="OverlapBox(Vector2, Vector2, int, bool)"/>,
/// <see cref="OverlapCircle(Vector2, float, int, bool)"/>) use the positions at the end of the last step. Call
/// <see cref="SyncTransforms"/> (or set <see cref="AutoSyncTransforms"/>) to see objects moved by scripts since then.</para>
/// </remarks>
public sealed class PhysicsWorld2D : IPhysicsWorld2D
{
    private const float Eps = 1e-4f;
    private const float BoxEmbedThreshold = 4 * Eps;
    private const float Slop = 0.002f;
    private const float CorrectionPercent = 0.8f;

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
        public float InvMass;
        public float MinHalf;
        public int FirstShape, ShapeCount;
        public bool HasSolid;
        public bool Grounded;
        public Vector2 GroundNormal;
        public Rigidbody2D? GroundKinematic;
        public BodyState State;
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
        public Vector2 Offset;    // relative to the body position; absolute center for static shapes
        public Vector2 Half;
        public float Radius;
        public int Layer;
        public float Friction, Bounce;
        public Vector2 Center, Min, Max;
    }

    private sealed class BodyState
    {
        public long Seen;
        public Vector2 LastEnd;
        public Rigidbody2D? GroundKinematic;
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

    private struct Hit
    {
        public int Self, Other;
        public float Gap;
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

    private readonly SpatialHash2D _solidGrid = new();
    private readonly SpatialHash2D _dynamicGrid = new();
    private readonly SpatialHash2D _allGrid = new();
    private readonly List<int> _query = new(64);
    private readonly List<int> _query2 = new(64);
    private readonly List<Hit> _hits = new(8);
    private readonly List<(int A, int B)> _pairs = new(64);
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

    /// <summary>Broadphase cell size in world units (default 2). Roughly 1–4× the size of a typical body works best.</summary>
    public float CellSize { get; set; } = 2f;

    /// <summary>Dynamic–dynamic position solver iterations per step (default 4, clamped to 1..16).</summary>
    public int SolverIterations { get; set; } = 4;

    /// <summary>Maximum sub-steps a fast body is split into per step (default 128, clamped to 1..1024). Each sub-step moves at most half the body's smallest size (a quarter for Continuous bodies).</summary>
    public int MaxSubsteps { get; set; } = 128;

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

        // Kinematic movement and dynamic velocity integration.
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            var state = body.State;
            if (!body.Dynamic)
            {
                var external = state.Seen == _stamp - 1 ? body.Start - state.LastEnd : Vector2.Zero;
                if (external.LengthSquared() > MaxCarryDistance * MaxCarryDistance) external = Vector2.Zero;
                var move = body.Vel * dt;
                body.Pos += move;
                body.Disp = external + move;
                UpdateBodyShapes(b);
            }
            else
            {
                var rb = body.Rb;
                var v = body.Vel + (Gravity * rb.GravityScale + rb.AccumulatedForce * body.InvMass) * dt;
                var damping = rb.LinearDamping;
                if (damping > 0 && float.IsFinite(damping)) v *= 1f / (1f + damping * dt);
                if (!PhysicsGeometry2D.IsFinite(v))
                {
                    WarnOnce(rb, $"Rigidbody2D on '{body.Obj.Name}' has a non-finite velocity or force; velocity was reset to zero.");
                    v = Vector2.Zero;
                }
                body.Vel = v;
            }
            body.Rb.ClearForces();
        }

        // Static + kinematic solids.
        _solidGrid.Clear(CellSize, _shapeCount);
        for (int s = 0; s < _shapeCount; s++)
        {
            ref var sh = ref _shapes[s];
            if (!sh.Trigger && sh.Kind != ShapeKind.Dynamic) _solidGrid.Insert(s, sh.Min, sh.Max);
        }

        // Dynamic bodies against solids.
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            if (!body.Dynamic) continue;

            // Moving-platform carry.
            var ground = body.State.GroundKinematic;
            if (ground is not null && ground.GameObject is { } gObj && _bodyIndex.TryGetValue(gObj, out var gi) && !_bodies[gi].Dynamic)
            {
                var disp = _bodies[gi].Disp;
                if (disp != Vector2.Zero) SweepMove(b, disp, exclude: gi);
            }

            if (!body.HasSolid)
            {
                body.Pos += body.Vel * dt;
                UpdateBodyShapes(b);
                continue;
            }

            ResolveSolidOverlaps(b, includeEmbeddedBoxes: true);
            MoveDynamic(b, body.Vel * dt);
        }

        SolveDynamicPairs();
        WriteBack();
        DetectTriggers();

        // Persist per-body state and drop state of bodies that no longer exist.
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            body.State.Seen = _stamp;
            body.State.LastEnd = body.Pos;
            body.State.GroundKinematic = body.GroundKinematic;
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

            PhysicsGeometry2D.GetFrame(Scene, obj, out var pos, out var scale);
            if (!PhysicsGeometry2D.IsFinite(pos))
            {
                WarnOnce(obj, $"'{obj.Name}' has a non-finite world position; it is ignored by physics.");
                continue;
            }

            int bodyIndex = -1;
            if (rb is not null && rb.BodyType != BodyType2D.Static)
            {
                bodyIndex = AddBody(obj, tr, rb, pos);
            }

            for (int c = 0; c < _colliderBuffer.Count; c++)
            {
                var col = _colliderBuffer[c];
                if (!PhysicsGeometry2D.TryGetShape(col, scale, out var isCircle, out var offset, out var half, out var radius))
                {
                    WarnOnce(col, $"{col.TypeName} on '{obj.Name}' has a zero, negative or non-finite size (or the object's scale is zero); it is ignored.");
                    continue;
                }
                ref var sh = ref NewShape();
                sh.Comp = col;
                sh.Obj = obj;
                sh.Body = bodyIndex;
                sh.IgnoreBody = -1;
                sh.Circle = isCircle;
                sh.Half = half;
                sh.Radius = radius;
                sh.Trigger = col.IsTrigger;
                sh.Layer = Math.Clamp(col.Layer, 0, 31);
                sh.Friction = Clamp01(col.Friction);
                sh.Bounce = Clamp01(col.Bounciness);
                if (bodyIndex >= 0)
                {
                    ref var body = ref _bodies[bodyIndex];
                    sh.Kind = body.Dynamic ? ShapeKind.Dynamic : ShapeKind.Kinematic;
                    sh.Offset = offset;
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
                    sh.Offset = pos + offset;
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
                sh.Trigger = sc.IsTrigger;
                sh.Layer = Math.Clamp(sc.Layer, 0, 31);
                sh.Friction = Clamp01(ProviderFriction);
                sh.Bounce = 0;
                sh.Offset = sc.Center;
                sh.Half = half;
                sh.Radius = 0;
                UpdateShape(ref sh);
            }
        }
    }

    private int AddBody(GameObject obj, Transform tr, Rigidbody2D rb, Vector2 pos)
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
        sh.Center = sh.Body >= 0 ? _bodies[sh.Body].Pos + sh.Offset : sh.Offset;
        sh.Min = sh.Center - sh.Half;
        sh.Max = sh.Center + sh.Half;
    }

    private void UpdateBodyShapes(int b)
    {
        ref var body = ref _bodies[b];
        int end = body.FirstShape + body.ShapeCount;
        for (int s = body.FirstShape; s < end; s++) UpdateShape(ref _shapes[s]);
    }

    private static float Clamp01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 0f;

    // =====================================================================================================================
    // Movement against solids
    // =====================================================================================================================

    private static float Axis(Vector2 v, int axis) => axis == 0 ? v.X : v.Y;

    /// <summary>Moves a dynamic body by <paramref name="delta"/>, sub-stepping fast bodies, with full contact response.</summary>
    private void MoveDynamic(int b, Vector2 delta)
    {
        ref var body = ref _bodies[b];
        float limit = body.MinHalf * (body.Continuous ? 0.5f : 1f);
        float maxMove = MathF.Max(MathF.Abs(delta.X), MathF.Abs(delta.Y));
        int n = 1;
        if (limit > 0 && limit < float.MaxValue && maxMove > limit)
            n = (int)Math.Min(MathF.Ceiling(maxMove / limit), Math.Clamp(MaxSubsteps, 1, 1024));
        var step = delta / n;
        for (int i = 0; i < n; i++)
        {
            if (step.X != 0 && Blocked(SweepAxis(b, 0, step.X, -1, respond: true), step.X)) step.X = 0;
            if (step.Y != 0 && Blocked(SweepAxis(b, 1, step.Y, -1, respond: true), step.Y)) step.Y = 0;
            ResolveSolidOverlaps(b, includeEmbeddedBoxes: false);
            if (step == Vector2.Zero) break;
        }
    }

    private static bool Blocked(float moved, float wanted) => wanted > 0 ? moved < wanted - 1e-7f : moved > wanted + 1e-7f;

    /// <summary>Moves a body X then Y against solids without changing its velocity or recording contacts.</summary>
    private Vector2 SweepMove(int b, Vector2 delta, int exclude)
    {
        var moved = Vector2.Zero;
        if (delta.X != 0) moved.X = SweepAxis(b, 0, delta.X, exclude, respond: false);
        if (delta.Y != 0) moved.Y = SweepAxis(b, 1, delta.Y, exclude, respond: false);
        return moved;
    }

    /// <summary>
    /// Swept AABB move of all solid box shapes of a body along one axis against static/kinematic boxes. Returns the
    /// distance actually moved (possibly slightly opposite to <paramref name="d"/> to remove sub-epsilon penetration).
    /// </summary>
    private float SweepAxis(int b, int axis, float d, int exclude, bool respond)
    {
        ref var body = ref _bodies[b];
        float allowed = d;
        _hits.Clear();
        int perp = 1 - axis;
        int end = body.FirstShape + body.ShapeCount;
        for (int s = body.FirstShape; s < end; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Trigger || sh.Circle) continue;
            var qMin = sh.Min;
            var qMax = sh.Max;
            if (axis == 0) { if (d > 0) qMax.X += d; else qMin.X += d; }
            else { if (d > 0) qMax.Y += d; else qMin.Y += d; }
            _solidGrid.Query(qMin, qMax, _query);
            for (int q = 0; q < _query.Count; q++)
            {
                int o = _query[q];
                ref var os = ref _shapes[o];
                if (os.Circle || os.Body == b || os.IgnoreBody == b || (exclude >= 0 && os.Body == exclude)) continue;
                if (!(Axis(sh.Min, perp) < Axis(os.Max, perp) - Eps && Axis(sh.Max, perp) > Axis(os.Min, perp) + Eps)) continue;
                float gap;
                if (d > 0)
                {
                    if (Axis(os.Min, axis) < Axis(sh.Max, axis) - Eps) continue; // behind or embedded
                    gap = Axis(os.Min, axis) - Axis(sh.Max, axis);
                    if (gap > allowed + Eps) continue;
                    if (gap < allowed) allowed = gap;
                }
                else
                {
                    if (Axis(os.Max, axis) > Axis(sh.Min, axis) + Eps) continue;
                    gap = Axis(os.Max, axis) - Axis(sh.Min, axis);
                    if (gap < allowed - Eps) continue;
                    if (gap > allowed) allowed = gap;
                }
                _hits.Add(new Hit { Self = s, Other = o, Gap = gap });
            }
        }

        if (axis == 0) body.Pos.X += allowed; else body.Pos.Y += allowed;
        UpdateBodyShapes(b);

        if (respond && Blocked(allowed, d) && _hits.Count > 0)
        {
            var normal = axis == 0 ? new Vector2(-MathF.Sign(d), 0) : new Vector2(0, -MathF.Sign(d));
            var velBefore = body.Vel;
            int best = -1;
            for (int h = 0; h < _hits.Count; h++)
            {
                var hit = _hits[h];
                if (MathF.Abs(hit.Gap - allowed) > Eps) continue;
                if (best < 0) best = h;
                ref var sh = ref _shapes[hit.Self];
                ref var os = ref _shapes[hit.Other];
                var point = ContactPoint(ref sh, ref os, normal);
                RecordSolidContact(b, hit.Self, hit.Other, normal, point, velBefore);
            }
            if (best >= 0)
            {
                ref var sh = ref _shapes[_hits[best].Self];
                ref var os = ref _shapes[_hits[best].Other];
                Respond(ref body.Vel, normal, MathF.Max(sh.Bounce, os.Bounce), SurfaceFriction(normal, sh.Friction, os.Friction));
            }
        }
        return allowed;
    }

    /// <summary>Pushes a dynamic body out of overlapping solids along the minimum translation (circles, embedded boxes, kinematic pushes).</summary>
    private void ResolveSolidOverlaps(int b, bool includeEmbeddedBoxes)
    {
        // Resolve the deepest overlap first, then re-test: a circle crossing a tile seam is pushed up by the tile below
        // it and no longer touches the neighbouring tile's corner, so it is never nudged sideways.
        ref var body = ref _bodies[b];
        int end = body.FirstShape + body.ShapeCount;
        for (int iter = 0; iter < 6; iter++)
        {
            bool moved = false;
            for (int s = body.FirstShape; s < end; s++)
            {
                if (_shapes[s].Trigger) continue;
                _solidGrid.Query(_shapes[s].Min - new Vector2(Eps), _shapes[s].Max + new Vector2(Eps), _query2);
                int best = -1;
                float bestDepth = 0;
                var bestNormal = Vector2.Zero;
                for (int q = 0; q < _query2.Count; q++)
                {
                    int o = _query2[q];
                    ref var sh = ref _shapes[s];
                    ref var os = ref _shapes[o];
                    if (os.Body == b || os.IgnoreBody == b) continue;
                    if (!Collide(ref sh, ref os, out var normal, out var depth)) continue;
                    if (!sh.Circle && !os.Circle)
                    {
                        // Box-box contacts are handled exactly by the sweeps; only fix real embedding (spawned inside,
                        // or a kinematic body moved into this one).
                        if (!includeEmbeddedBoxes && os.Kind != ShapeKind.Kinematic) continue;
                        if (depth <= BoxEmbedThreshold) continue;
                    }
                    else if (depth <= 1e-6f) continue;
                    if (depth > bestDepth) { best = o; bestDepth = depth; bestNormal = normal; }
                }
                if (best < 0) continue;

                ref var self = ref _shapes[s];
                ref var other = ref _shapes[best];
                var velBefore = body.Vel;
                body.Pos += bestNormal * bestDepth;
                UpdateBodyShapes(b);
                moved = true;
                var point = self.Circle ? self.Center - bestNormal * self.Radius : ContactPoint(ref self, ref other, bestNormal);
                RecordSolidContact(b, s, best, bestNormal, point, velBefore);
                Respond(ref body.Vel, bestNormal, MathF.Max(self.Bounce, other.Bounce), SurfaceFriction(bestNormal, self.Friction, other.Friction));
            }
            if (!moved) break;
        }
    }

    /// <summary>Removes velocity into a surface (with restitution above <see cref="BounceThreshold"/>) and applies Coulomb friction.</summary>
    private void Respond(ref Vector2 v, Vector2 n, float bounce, float friction)
    {
        float vn = Vector2.Dot(v, n);
        if (vn >= 0) return;
        float impactSpeed = -vn;
        v -= vn * n;
        if (bounce > 0 && impactSpeed > BounceThreshold) v += n * (impactSpeed * bounce);
        var tangent = v - n * Vector2.Dot(v, n);
        float tl = tangent.Length();
        if (tl > 1e-7f && friction > 0)
        {
            float newTl = MathF.Max(0, tl - friction * impactSpeed);
            v = n * Vector2.Dot(v, n) + tangent * (newTl / tl);
        }
    }

    private static float CombineFriction(float a, float b) => MathF.Sqrt(a * b);

    /// <summary>Friction against static/kinematic geometry: floors and ceilings always, walls only with <see cref="WallFriction"/>.</summary>
    private float SurfaceFriction(Vector2 normal, float a, float b) =>
        WallFriction || MathF.Abs(normal.Y) > 0.7f ? CombineFriction(a, b) : 0f;

    private void RecordSolidContact(int b, int self, int other, Vector2 normal, Vector2 point, Vector2 vel)
    {
        ref var body = ref _bodies[b];
        ref var os = ref _shapes[other];
        if (normal.Y > 0.7f)
        {
            if (!body.Grounded || normal.Y > body.GroundNormal.Y)
            {
                body.Grounded = true;
                body.GroundNormal = normal;
            }
            if (os.Kind == ShapeKind.Kinematic && os.Body >= 0) body.GroundKinematic = _bodies[os.Body].Rb;
        }
        var otherVel = os.Body >= 0 ? _bodies[os.Body].Vel : Vector2.Zero;
        RecordContact(self, other, normal, point, vel - otherVel, trigger: false);
    }

    private static Vector2 ContactPoint(ref Shape a, ref Shape b, Vector2 normal)
    {
        var min = Vector2.Max(a.Min, b.Min);
        var max = Vector2.Min(a.Max, b.Max);
        var mid = (min + max) * 0.5f;
        // On the contact axis use the surface of B.
        if (normal.X > 0.5f) mid.X = b.Max.X;
        else if (normal.X < -0.5f) mid.X = b.Min.X;
        if (normal.Y > 0.5f) mid.Y = b.Max.Y;
        else if (normal.Y < -0.5f) mid.Y = b.Min.Y;
        return mid;
    }

    // =====================================================================================================================
    // Narrow phase
    // =====================================================================================================================

    /// <summary>Overlap test between two shapes; <paramref name="normal"/> points from B towards A, <paramref name="depth"/> &gt; 0 when overlapping.</summary>
    private static bool Collide(ref Shape a, ref Shape b, out Vector2 normal, out float depth)
    {
        if (!a.Circle && !b.Circle) return BoxBox(a.Center, a.Half, b.Center, b.Half, out normal, out depth);
        if (a.Circle && b.Circle) return CircleCircle(a.Center, a.Radius, b.Center, b.Radius, out normal, out depth);
        if (a.Circle) return CircleBox(a.Center, a.Radius, b.Center, b.Half, out normal, out depth);
        bool hit = CircleBox(b.Center, b.Radius, a.Center, a.Half, out normal, out depth);
        normal = -normal;
        return hit;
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
    // Dynamic vs dynamic
    // =====================================================================================================================

    private void SolveDynamicPairs()
    {
        _dynamicGrid.Clear(CellSize, _shapeCount);
        bool any = false;
        for (int s = 0; s < _shapeCount; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Kind == ShapeKind.Dynamic && !sh.Trigger) { _dynamicGrid.Insert(s, sh.Min, sh.Max); any = true; }
        }
        if (!any) return;

        if (SweepContinuousAgainstDynamic())
        {
            // Bodies were moved back to their first contact; rebuild the grid at the corrected positions.
            _dynamicGrid.Clear(CellSize, _shapeCount);
            for (int s = 0; s < _shapeCount; s++)
            {
                ref var sh = ref _shapes[s];
                if (sh.Kind == ShapeKind.Dynamic && !sh.Trigger) _dynamicGrid.Insert(s, sh.Min, sh.Max);
            }
        }

        _pairs.Clear();
        for (int s = 0; s < _shapeCount; s++)
        {
            ref var sh = ref _shapes[s];
            if (sh.Kind != ShapeKind.Dynamic || sh.Trigger) continue;
            _dynamicGrid.Query(sh.Min, sh.Max, _query);
            for (int q = 0; q < _query.Count; q++)
            {
                int o = _query[q];
                if (o <= s || _shapes[o].Body == sh.Body) continue;
                ref var os = ref _shapes[o];
                if (sh.Min.X > os.Max.X || os.Min.X > sh.Max.X || sh.Min.Y > os.Max.Y || os.Min.Y > sh.Max.Y) continue;
                _pairs.Add((s, o));
            }
        }
        if (_pairs.Count == 0) return;

        int iterations = Math.Clamp(SolverIterations, 1, 16);
        for (int it = 0; it < iterations; it++)
        {
            for (int p = 0; p < _pairs.Count; p++)
            {
                var (sa, sb) = _pairs[p];
                if (!Collide(ref _shapes[sa], ref _shapes[sb], out var n, out var depth) || depth <= 0) continue;
                int a = _shapes[sa].Body, b = _shapes[sb].Body;
                ref var A = ref _bodies[a];
                ref var B = ref _bodies[b];
                float invSum = A.InvMass + B.InvMass;

                if (it == 0)
                {
                    var rel = A.Vel - B.Vel;
                    ref var shA = ref _shapes[sa];
                    ref var shB = ref _shapes[sb];
                    var point = shA.Circle ? shA.Center - n * shA.Radius : shB.Circle ? shB.Center + n * shB.Radius : ContactPoint(ref shA, ref shB, n);
                    RecordContact(sa, sb, n, point, rel, trigger: false);
                    if (n.Y > 0.7f && (!A.Grounded || n.Y > A.GroundNormal.Y)) { A.Grounded = true; A.GroundNormal = n; }
                    if (-n.Y > 0.7f && (!B.Grounded || -n.Y > B.GroundNormal.Y)) { B.Grounded = true; B.GroundNormal = -n; }

                    float vn = Vector2.Dot(rel, n);
                    if (vn < 0)
                    {
                        float e = -vn > BounceThreshold ? MathF.Max(shA.Bounce, shB.Bounce) : 0f;
                        float j = -(1 + e) * vn / invSum;
                        A.Vel += n * (j * A.InvMass);
                        B.Vel -= n * (j * B.InvMass);
                        rel = A.Vel - B.Vel;
                        var t = rel - n * Vector2.Dot(rel, n);
                        float tl = t.Length();
                        if (tl > 1e-7f)
                        {
                            t /= tl;
                            float jt = MathF.Min(tl / invSum, CombineFriction(shA.Friction, shB.Friction) * j);
                            A.Vel -= t * (jt * A.InvMass);
                            B.Vel += t * (jt * B.InvMass);
                        }
                    }
                }

                float corr = MathF.Max(depth - Slop, 0f) * CorrectionPercent / invSum;
                if (corr <= 0) continue;
                var dA = n * (corr * A.InvMass);
                var dB = -n * (corr * B.InvMass);
                // If one body is blocked by a wall, give the remainder to the other one.
                var movedA = SweepMoveOrFree(a, dA);
                dB -= dA - movedA;
                var movedB = SweepMoveOrFree(b, dB);
                var restB = dB - movedB;
                if (restB.LengthSquared() > 1e-12f) SweepMoveOrFree(a, -restB);
            }
        }
    }

    /// <summary>
    /// Continuous bodies are swept against other dynamic bodies: if a fast body's path crossed another body during this
    /// step but they no longer overlap at the end (tunnelling), it is moved back to where they first touched so the normal
    /// pair solve applies the impulse. Returns true when any body was moved.
    /// </summary>
    private bool SweepContinuousAgainstDynamic()
    {
        bool movedAny = false;
        for (int b = 0; b < _bodyCount; b++)
        {
            if (!_bodies[b].Dynamic || !_bodies[b].Continuous) continue;
            int end = _bodies[b].FirstShape + _bodies[b].ShapeCount;
            for (int s = _bodies[b].FirstShape; s < end; s++)
            {
                if (_shapes[s].Trigger) continue;
                SweptBounds(ref _shapes[s], out var qMin, out var qMax);
                _dynamicGrid.Query(qMin, qMax, _query2);
                float bestT = float.MaxValue;
                int bestOther = -1;
                var bestNormal = Vector2.Zero;
                for (int q = 0; q < _query2.Count; q++)
                {
                    int o = _query2[q];
                    if (_shapes[o].Body == b) continue;
                    if (Collide(ref _shapes[s], ref _shapes[o], out _, out var depth) && depth > 0) continue; // the solver handles it
                    var ds = StepDisplacement(ref _shapes[s]);
                    var dO = StepDisplacement(ref _shapes[o]);
                    var rel = ds - dO;
                    if (rel.LengthSquared() < 1e-12f) continue;
                    var hs = _shapes[s].Circle ? new Vector2(_shapes[s].Radius) : _shapes[s].Half;
                    var ho = _shapes[o].Circle ? new Vector2(_shapes[o].Radius) : _shapes[o].Half;
                    var ext = hs + ho;
                    var sStart = _shapes[s].Center - ds;
                    var oStart = _shapes[o].Center - dO;
                    if (!RayBox(sStart, rel, oStart - ext, oStart + ext, out var tIn, out _, out var n)) continue;
                    if (tIn < 0f || tIn > 1f || tIn >= bestT || n == Vector2.Zero) continue;
                    bestT = tIn; bestOther = o; bestNormal = n;
                }
                if (bestOther < 0) continue;

                // Place this body touching the other one's END position along the contact normal (keeping its time-of-impact
                // position on the other axis), so the pair solver sees a contact with the approach velocity and responds.
                ref var body = ref _bodies[b];
                ref var self = ref _shapes[s];
                ref var target = ref _shapes[bestOther];
                var selfHalf = self.Circle ? new Vector2(self.Radius) : self.Half;
                var otherHalf = target.Circle ? new Vector2(target.Radius) : target.Half;
                var newPos = body.Start + (body.Pos - body.Start) * bestT;
                if (MathF.Abs(bestNormal.X) > 0.5f)
                    newPos.X = target.Center.X + bestNormal.X * (selfHalf.X + otherHalf.X - Slop * 0.5f) - self.Offset.X;
                else
                    newPos.Y = target.Center.Y + bestNormal.Y * (selfHalf.Y + otherHalf.Y - Slop * 0.5f) - self.Offset.Y;
                body.Pos = newPos;
                UpdateBodyShapes(b);
                movedAny = true;
                break;
            }
        }
        return movedAny;
    }

    private Vector2 SweepMoveOrFree(int b, Vector2 delta)
    {
        if (delta == Vector2.Zero) return delta;
        return SweepMove(b, delta, exclude: -1);
    }

    // =====================================================================================================================
    // Write back
    // =====================================================================================================================

    private void WriteBack()
    {
        for (int b = 0; b < _bodyCount; b++)
        {
            ref var body = ref _bodies[b];
            if (body.Dynamic) body.Rb.Velocity = body.Vel;
            var delta = body.Pos - body.Start;
            if (delta == Vector2.Zero) continue;
            if (!PhysicsGeometry2D.IsFinite(delta))
            {
                WarnOnce(body.Rb, $"Physics produced a non-finite position for '{body.Obj.Name}'; the move was discarded.");
                body.Pos = body.Start;
                continue;
            }
            var tr = body.Tr;
            var local = tr.Position;
            var parent = Scene.Find(body.Obj.ParentId);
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
            var d = _bodies[sh.IgnoreBody].Pos - _bodies[sh.IgnoreBody].Start;
            if (d == Vector2.Zero) continue;
            sh.Center += d;
            sh.Min += d;
            sh.Max += d;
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
        var ha = a.Circle ? new Vector2(a.Radius) : a.Half;
        var hb = b.Circle ? new Vector2(b.Radius) : b.Half;
        var ext = ha + hb;
        var aStart = a.Center - da;
        var bStart = b.Center - db;
        if (!RayBox(aStart, rel, bStart - ext, bStart + ext, out var tIn, out var tOut, out normal)) return false;
        if (tIn > 1f || tOut < 0f) return false;
        if (normal == Vector2.Zero) normal = -Vector2.Normalize(rel);
        return true;
    }

    private void RecordContact(int sa, int sb, Vector2 normal, Vector2 point, Vector2 relVel, bool trigger)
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
            _events.Add(new PendingEvent(kv.Value, _previous.ContainsKey(kv.Key) ? EventKind.Stay : EventKind.Enter));
        foreach (var kv in _previous)
            if (!_current.ContainsKey(kv.Key)) _events.Add(new PendingEvent(kv.Value, EventKind.Exit));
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

    private void Deliver(GameObject target, GameObject other, Component thisCollider, Component otherCollider,
        Vector2 normal, Vector2 point, Vector2 relVel, bool trigger, EventKind kind)
    {
        if (!ReferenceEquals(target.Scene, Scene) || !Scene.IsActiveInHierarchy(target)) return;
        byte need = trigger ? ListensTrigger : ListensCollision;
        _targets.Clear();
        var comps = target.Components;
        for (int i = 0; i < comps.Count; i++)
            if ((ListenerFlags(comps[i].GetType()) & need) != 0) _targets.Add(comps[i]);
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
        if (sh.Circle)
        {
            if (!RayCircle(origin, d, sh.Center, sh.Radius, out t, out n)) return;
        }
        else
        {
            if (!RayBox(origin, d, sh.Min, sh.Max, out var tIn, out var tOut, out n)) return;
            if (tOut < 0) return;
            if (tIn < 0) { t = 0; n = -d; } else t = tIn;
        }
        if (t > maxT || t >= best) return;
        if (!IsQueryable(ref sh, layerMask)) return;
        best = t;
        bestShape = id;
        bestNormal = n;
    }

    /// <summary>Slab test. Returns the entry/exit distances along the ray (entry may be negative when the origin is inside).</summary>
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
        for (int i = 0; i < _query.Count; i++)
        {
            ref var sh = ref _shapes[_query[i]];
            if (sh.Trigger && !includeTriggers) continue;
            bool hit = sh.Circle
                ? CircleBox(sh.Center, sh.Radius, center, half, out _, out var depth) && depth > 0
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
            bool hit = sh.Circle
                ? CircleCircle(center, radius, sh.Center, sh.Radius, out _, out depth)
                : CircleBox(center, radius, sh.Center, sh.Half, out _, out depth);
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
