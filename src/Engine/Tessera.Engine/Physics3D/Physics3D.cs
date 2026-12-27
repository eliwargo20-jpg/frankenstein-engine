using System.Numerics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Physics3D;

/// <summary>How a 3D body moves.</summary>
public enum BodyType3D
{
    /// <summary>Gravity, forces and collisions move it.</summary>
    Dynamic,
    /// <summary>Moves only by its velocity; pushes dynamic bodies but is not pushed.</summary>
    Kinematic,
}

/// <summary>Makes an object part of the 3D physics simulation. Needs a 3D collider on the same object.</summary>
[ComponentInfo("Rigidbody3D", Category = "Physics 3D",
    Description = "Simulates the object with 3D physics (gravity, velocity, collisions). Needs a 3D collider on the same object. 'canRotate' lets it tip over and roll (only when the project's 3D physics has turning, which new projects have).")]
public sealed class Rigidbody3D : Component
{
    [Property("Dynamic (gravity + collisions) or Kinematic (moved by velocity only).")]
    public BodyType3D BodyType { get; set; } = BodyType3D.Dynamic;

    [Property("Mass in kilograms (heavier bodies push lighter ones more).", Min = 0.0001)]
    public float Mass { get; set; } = 1f;

    [Property("Multiplier for world gravity (the project's gravity y is 'down' in 3D).")]
    public float GravityScale { get; set; } = 1f;

    [Property("Fraction of velocity removed per second (0 = none).", Min = 0)]
    public float LinearDamping { get; set; }

    [Property("Initial velocity in units per second.")]
    public Vector3 Velocity { get; set; }

    [Property("Let bumps and pushes turn this object, so it can tip over and roll (crates, balls). Off: it stays upright, like a player character. Needs the project setting 'realistic3D'.")]
    public bool CanRotate { get; set; }

    [Property("Turning speed around x, y and z in degrees per second. Dynamic bodies need 'canRotate' to turn; Kinematic bodies always do. Needs the project setting 'realistic3D'.")]
    public Vector3 AngularVelocity { get; set; }

    [Property("Turning drag: how quickly spinning slows down by itself (0 = never).", Min = 0)]
    public float AngularDamping { get; set; } = 0.1f;

    /// <summary>True when the body rested on an upward-facing surface during the last step.</summary>
    public bool IsGrounded { get; set; }

    /// <summary>Which way the ground it stands on faces, and how that moves. Only set by the turning physics.</summary>
    internal Vector3 GroundNormal { get; set; } = Vector3.UnitY;
    internal Vector3 GroundVelocity { get; set; }

    /// <summary>For how many more steps it counts as somebody who walks, after a block said so. They don't slide down where they can stand.</summary>
    internal int WalkingSteps { get; set; }

    /// <summary>Moves over the ground, up and down slopes. Falling and jumping go on.</summary>
    internal void Walk(Vector3 velocity)
    {
        WalkingSteps = 8;
        Velocity = velocity with { Y = AlongSlope(velocity with { Y = Velocity.Y }) };
    }

    /// <summary>The speed up or down that keeps it on the slope it stands on while it walks this way.</summary>
    internal float AlongSlope(Vector3 velocity)
    {
        if (!IsGrounded || GroundNormal.Y > 0.999f) return velocity.Y;
        var over = velocity - GroundVelocity;
        float along = GroundVelocity.Y - (GroundNormal.X * over.X + GroundNormal.Z * over.Z) / GroundNormal.Y;
        return velocity.Y > along + 1 ? velocity.Y : along; // something throws it up
    }
    public Vector3 AccumulatedForce { get; private set; }
    /// <summary>Velocity in this step before anything was hit: how fast two bodies really met.</summary>
    internal Vector3 VelocityBeforeHits { get; set; }
    public void AddForce(Vector3 force) => AccumulatedForce += force;
    public void AddImpulse(Vector3 impulse) => Velocity += impulse / MathF.Max(Mass, 0.0001f);
    internal void ClearForces() => AccumulatedForce = Vector3.Zero;
}

/// <summary>Settings shared by 3D colliders.</summary>
public abstract class Collider3D : Component
{
    [Property("Offset of the shape from the object's position, in local units.")]
    public Vector3 Center { get; set; }

    [Property("Triggers report overlaps (OnTriggerEnter3D) but don't block movement.")]
    public bool IsTrigger { get; set; }

    [Property("Collision layer 0-31 (for raycast layer masks).", Min = 0, Max = 31)]
    public int Layer { get; set; }

    [Property("Surface friction 0..1.", Min = 0, Max = 1)]
    public float Friction { get; set; } = 0.4f;

    [Property("Bounciness 0..1.", Min = 0, Max = 1)]
    public float Bounciness { get; set; }
}

/// <summary>Box collider (scaled by the object's world scale). It turns with the object when the project's 3D physics has turning.</summary>
[ComponentInfo("BoxCollider3D", Category = "Physics 3D",
    Description = "Box collision shape. Size is scaled by the object's scale. It turns with the object, except in older projects without 'realistic3D'. Without a Rigidbody3D it is a static wall/floor.")]
public sealed class BoxCollider3D : Collider3D
{
    [Property("Box size in local units.")]
    public Vector3 Size { get; set; } = Vector3.One;
}

/// <summary>Sphere collider (radius scaled by the object's largest world scale).</summary>
[ComponentInfo("SphereCollider3D", Category = "Physics 3D",
    Description = "Sphere collision shape. Radius is scaled by the object's largest scale. Without a Rigidbody3D it is static.")]
public sealed class SphereCollider3D : Collider3D
{
    [Property("Radius in local units.", Min = 0.0001)]
    public float Radius { get; set; } = 0.5f;
}

/// <summary>Upright capsule: a cylinder with round ends. It slides over small steps and edges, so it suits characters.</summary>
[ComponentInfo("CapsuleCollider3D", Category = "Physics 3D",
    Description = "Capsule collision shape (a cylinder with round ends), good for characters: it glides over small steps. Scaled by the object's scale. In older projects without 'realistic3D' it collides like a box of the same size.")]
public sealed class CapsuleCollider3D : Collider3D
{
    [Property("Radius in local units.", Min = 0.0001)]
    public float Radius { get; set; } = 0.5f;

    [Property("Whole height with the round ends, in local units.", Min = 0.0001)]
    public float Height { get; set; } = 2f;
}

/// <summary>
/// Collides by the real surface of the model or shape that the object draws, for levels: houses with doors, caves, hills. Only for things
/// that stand still or are moved by blocks. Something that falls collides as the box around it.
/// </summary>
[ComponentInfo("ModelCollider3D", Category = "Physics 3D",
    Description = "Collides by the real surface of the object's 3D model or shape, so one can walk through the door of a house, into a cave or over a hill. For things that stand still or are moved by blocks: something that gravity moves, a trigger, and every object in older projects without 'realistic3D' uses the box around the model instead. Animations don't change the shape. Needs a MeshRenderer.")]
public sealed class ModelCollider3D : Collider3D;

/// <summary>A collision or trigger contact passed to OnCollision*3D / OnTrigger*3D.</summary>
public sealed class Collision3D
{
    public required GameObject Other { get; init; }
    public required Collider3D OtherCollider { get; init; }
    /// <summary>Normal pointing from the other object towards this one.</summary>
    public Vector3 Normal { get; init; }
    /// <summary>Where they touch, in the world.</summary>
    public Vector3 Point { get; init; }
    /// <summary>Velocity of this body relative to the other just before they met.</summary>
    public Vector3 RelativeVelocity { get; init; }
    public bool IsTrigger { get; init; }
}

public readonly record struct RaycastHit3D(GameObject Object, Collider3D Collider, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>The 3D physics world of a playing scene.</summary>
public interface IPhysicsWorld3D
{
    Vector3 Gravity { get; set; }
    /// <summary>Pairs of colliders that touched in the last step.</summary>
    int ContactCount { get; }
    void Step(float fixedDeltaTime);
    RaycastHit3D? Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null);
    IReadOnlyList<GameObject> OverlapSphere(Vector3 center, float radius, int layerMask = -1, bool includeTriggers = false);
}

/// <summary>
/// Simple, deterministic 3D physics: axis-aligned boxes and spheres, gravity, damping, sub-stepped movement for fast bodies,
/// push-out collision resolution with friction and bounce, grounded detection, triggers and enter/exit callbacks. Bodies do
/// not rotate. Projects made before turning was added keep this world; the others use <see cref="RigidWorld3D"/>. Colliders are discovered from the scene every step, so objects may be added or removed at any time.
/// </summary>
public sealed class PhysicsWorld3D : IPhysicsWorld3D
{
    private readonly Scene _scene;
    private readonly List<Shape> _shapes = new();
    private readonly List<Shape> _spare = new();
    private readonly ShapeGrid3D _grid = new();
    private readonly List<int> _near = new();
    private readonly List<(float Lowest, int First)> _moving = new();
    private HashSet<(Collider3D, Collider3D)> _contacts = new();
    private HashSet<(Collider3D, Collider3D)> _next = new();

    public PhysicsWorld3D(Scene scene, Vector3 gravity)
    {
        _scene = scene;
        Gravity = gravity;
    }

    public Vector3 Gravity { get; set; }
    public int MaxSubSteps { get; set; } = 8;
    public int ShapeCount => _shapes.Count;
    /// <summary>Pairs of colliders that touched in the last step.</summary>
    public int ContactCount => _contacts.Count;

    private sealed class Shape
    {
        public required Collider3D Collider;
        public required GameObject Object;
        public Rigidbody3D? Body;
        public GameObject? Carrier; // who holds it, for something attached to a 3D model
        public int Index;        // in the list of shapes
        public int First, Count; // the shapes of the same object
        public bool IsSphere;
        public Vector3 Center;      // world
        public Vector3 HalfExtents; // world (boxes)
        public float Radius;        // world (spheres)
        public Vector3 Min => IsSphere ? Center - new Vector3(Radius) : Center - HalfExtents;
        public Vector3 Max => IsSphere ? Center + new Vector3(Radius) : Center + HalfExtents;
        public bool Moves => Carrier is null && Body is { BodyType: BodyType3D.Dynamic };
    }

    private void Collect()
    {
        _spare.AddRange(_shapes);
        _shapes.Clear();
        var objects = _scene.Objects;
        double sizes = 0;
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            if (!o.Active) continue;
            var components = o.Components;
            Rigidbody3D? body = null;
            int first = _shapes.Count;
            bool active = false;
            for (int c = 0; c < components.Count; c++)
            {
                if (components[c] is Rigidbody3D rb) { body ??= rb; continue; }
                if (components[c] is not Collider3D col) continue;
                if (!active && !_scene.IsActiveInHierarchy(o)) break;
                active = true;
                var s = NewShape(col, o);
                s.Index = _shapes.Count;
                s.First = first;
                _shapes.Add(s);
                Measure(s);
                sizes += Math.Log(Math.Max(1e-4, s.IsSphere ? s.Radius * 2 : MathF.Max(s.HalfExtents.X, MathF.Max(s.HalfExtents.Y, s.HalfExtents.Z)) * 2));
            }
            var carrier = first < _shapes.Count && o.ParentId is not null ? _scene.CarrierOf(o) : null;
            for (int s = first; s < _shapes.Count; s++)
            {
                _shapes[s].Body = body;
                _shapes[s].Carrier = carrier;
                _shapes[s].Count = _shapes.Count - first;
            }
        }
        _grid.Clear(_shapes.Count, _shapes.Count == 0 ? 1 : (float)Math.Exp(sizes / _shapes.Count));
        foreach (var s in _shapes) _grid.Add(s.Index, s.Min, s.Max);
        // Nothing may be kept in memory by a shape that isn't used any more.
        foreach (var s in _spare) { s.Collider = null!; s.Object = null!; s.Body = null; s.Carrier = null; }
    }

    private Shape NewShape(Collider3D collider, GameObject o)
    {
        if (_spare.Count == 0) return new Shape { Collider = collider, Object = o };
        var s = _spare[^1];
        _spare.RemoveAt(_spare.Count - 1);
        s.Collider = collider;
        s.Object = o;
        s.IsSphere = false;
        return s;
    }

    /// <summary>Reads where a shape of the world is now.</summary>
    private void Refresh(Shape s)
    {
        Measure(s);
        _grid.Move(s.Index, s.Min, s.Max);
    }

    private void Measure(Shape s)
    {
        Vector3 scale, translation;
        if (s.Object is { ParentId: null, Transform: { } t } && t.Rotation == Vector3.Zero) (scale, translation) = (t.Scale, t.Position);
        else Matrix4x4.Decompose(_scene.GetWorldMatrix(s.Object), out scale, out _, out translation);
        scale = Vector3.Abs(scale);
        s.Center = translation + s.Collider.Center * scale;
        if (s.Collider is SphereCollider3D sp)
        {
            s.IsSphere = true;
            s.Radius = MathF.Max(1e-4f, sp.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
        }
        else if (s.Collider is BoxCollider3D box)
            s.HalfExtents = Vector3.Max(Vector3.Abs(box.Size * scale) * 0.5f, new Vector3(1e-4f));
        else if (s.Collider is CapsuleCollider3D pill)
            s.HalfExtents = Vector3.Max(new Vector3(pill.Radius, MathF.Max(pill.Height / 2, pill.Radius), pill.Radius) * scale, new Vector3(1e-4f));
        else if (s.Collider is ModelCollider3D)
        {
            var around = ModelSurface.Of(s.Object)?.Bounds is { IsEmpty: false } known ? known : new Rendering3D.BoundingBox(new Vector3(-0.5f), new Vector3(0.5f));
            s.Center += around.Center * scale;
            s.HalfExtents = Vector3.Max(around.Size * scale / 2, new Vector3(1e-4f));
        }
    }

    public void Step(float dt)
    {
        if (dt <= 0 || !float.IsFinite(dt)) return;
        Collect();
        // Integrate velocities. The shapes of one object are next to each other in the list.
        _moving.Clear();
        for (int i = 0; i < _shapes.Count; i += _shapes[i].Count)
        {
            if (_shapes[i].Body is not { } body) continue;
            body.IsGrounded = false;
            if (_shapes[i].Carrier is not null) body.Velocity = Vector3.Zero; // it goes where the hand goes
            else if (body.BodyType == BodyType3D.Dynamic)
            {
                var v = body.Velocity + (Gravity * body.GravityScale + body.AccumulatedForce / MathF.Max(body.Mass, 1e-4f)) * dt;
                if (body.LinearDamping > 0) v *= MathF.Max(0, 1 - body.LinearDamping * dt);
                body.Velocity = Finite(v);
                float lowest = float.MaxValue;
                for (int s = i; s < i + _shapes[i].Count; s++) lowest = MathF.Min(lowest, _shapes[s].Min.Y);
                _moving.Add((lowest, i));
            }
            body.ClearForces();
            body.VelocityBeforeHits = body.Velocity;
        }

        // Move kinematic bodies first, then dynamic bodies with collision resolution.
        for (int i = 0; i < _shapes.Count; i += _shapes[i].Count)
            if (_shapes[i].Body is { BodyType: BodyType3D.Kinematic } body && _shapes[i].Carrier is null) MoveObject(_shapes[i].Object, body.Velocity * dt);

        // Lowest bodies first, so a stack settles from the ground up.
        _moving.Sort();
        var profiler = _scene.Services?.Get<Debugging.FrameProfiler>() is { Enabled: true } p ? p : null;
        foreach (var (_, first) in _moving)
        {
            long began = profiler is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            var mine = _shapes[first];
            var body = mine.Body!;
            var delta = body.Velocity * dt;
            float minSize = float.MaxValue;
            for (int i = first; i < first + mine.Count; i++)
                minSize = MathF.Min(minSize, _shapes[i] is { IsSphere: true } s ? s.Radius : MathF.Min(_shapes[i].HalfExtents.X, MathF.Min(_shapes[i].HalfExtents.Y, _shapes[i].HalfExtents.Z)));
            int steps = Math.Clamp((int)MathF.Ceiling(delta.Length() / MathF.Max(minSize, 0.01f)), 1, MaxSubSteps);
            for (int i = 0; i < steps; i++)
            {
                MoveObject(mine.Object, delta / steps);
                RefreshObject(mine);
                Resolve(mine, body);
            }
            profiler?.Add(body, System.Diagnostics.Stopwatch.GetTimestamp() - began);
        }

        DetectContacts();
    }

    /// <summary>Reads where all shapes of the same object are now.</summary>
    private void RefreshObject(Shape one)
    {
        for (int i = one.First; i < one.First + one.Count; i++) Refresh(_shapes[i]);
    }

    private void Resolve(Shape mine, Rigidbody3D body)
    {
        for (int iteration = 0; iteration < 3; iteration++)
        {
            bool any = false;
            for (int m = mine.First; m < mine.First + mine.Count; m++)
            {
                var a = _shapes[m];
                if (a.Collider.IsTrigger) continue;
                // Search a little further than the shape reaches, so that not every small push needs a new search.
                var reach = new Vector3(0.05f);
                Vector3 from = a.Min - reach, to = a.Max + reach;
                _grid.Find(from, to, -1, _near);
                int last = -1;
                bool searchAgain = false;
                for (int k = 0; ; k++)
                {
                    if (searchAgain || !Inside(a.Min, a.Max, from, to))
                    {
                        (from, to) = (a.Min - reach, a.Max + reach);
                        _grid.Find(from, to, last, _near);
                        k = 0;
                        searchAgain = false;
                    }
                    if (k >= _near.Count) break;
                    last = _near[k];
                    var b = _shapes[last];
                    if (b.Object == a.Object || b.Collider.IsTrigger || Together(_scene, a.Object, a.Carrier, b.Object, b.Carrier)) continue;
                    if (!Overlaps(a.Min, a.Max, b.Min, b.Max)) continue;
                    if (!Penetration(a, b, out var normal, out var depth) || depth <= 1e-6f) continue;
                    any = true;
                    // Against a static/kinematic shape this body moves fully. Between two dynamic bodies, the upper one
                    // rests on the lower one (it takes the whole correction); side-by-side contacts split it by mass.
                    float share = !b.Moves ? 1f : normal.Y > 0.5f ? 1f : normal.Y < -0.5f ? 0f : MassShare(body, b.Body!);
                    MoveObject(a.Object, normal * depth * share);
                    if (b.Moves && share < 1f)
                    {
                        MoveObject(b.Object, -normal * depth * (1 - share));
                        RefreshObject(b);
                        searchAgain = true;
                        if (share == 0f)
                        {
                            // This body is under the other one: lift the other instead and let it inherit our upward speed.
                            var ov = b.Body!.Velocity;
                            if (ov.Y < body.Velocity.Y) b.Body.Velocity = new Vector3(ov.X, body.Velocity.Y, ov.Z);
                            continue;
                        }
                    }
                    RefreshObject(mine);

                    // Velocity response relative to the other body.
                    var otherV = b.Body?.Velocity ?? Vector3.Zero;
                    var rel = body.Velocity - otherV;
                    float vn = Vector3.Dot(rel, normal);
                    if (vn < 0)
                    {
                        float bounce = MathF.Max(a.Collider.Bounciness, b.Collider.Bounciness);
                        if (MathF.Abs(vn) < 1f) bounce = 0; // resting contact: no jitter
                        var tangent = rel - vn * normal;
                        float friction = MathF.Sqrt(a.Collider.Friction * b.Collider.Friction);
                        var newRel = tangent * MathF.Max(0, 1 - friction * 0.25f) - vn * bounce * normal;
                        if (b.Moves && MathF.Abs(normal.Y) <= 0.5f)
                        {
                            // A hit from the side: both change speed by their mass, and no momentum gets lost. (On top of each other the lower one carries.)
                            float given = MassShare(b.Body!, body); // the part of the speed that the other body takes
                            b.Body!.Velocity = Finite(otherV + vn * (1 + bounce) * given * normal);
                            newRel += vn * (1 + bounce) * given * normal;
                        }
                        body.Velocity = Finite(otherV + newRel);
                    }
                    if (normal.Y > 0.6f) body.IsGrounded = true;
                }
            }
            if (!any) break;
        }
    }

    private static float MassShare(Rigidbody3D a, Rigidbody3D b)
    {
        float ma = MathF.Max(a.Mass, 1e-4f), mb = MathF.Max(b.Mass, 1e-4f);
        return mb / (ma + mb);
    }

    /// <summary>Separation direction for <paramref name="a"/> (out of <paramref name="b"/>) and depth.</summary>
    private static bool Penetration(Shape a, Shape b, out Vector3 normal, out float depth)
    {
        normal = Vector3.UnitY;
        depth = 0;
        if (a.IsSphere && b.IsSphere)
        {
            var d = a.Center - b.Center;
            float dist = d.Length(), sum = a.Radius + b.Radius;
            if (dist >= sum) return false;
            normal = dist > 1e-6f ? d / dist : Vector3.UnitY;
            depth = sum - dist;
            return true;
        }
        if (a.IsSphere || b.IsSphere)
        {
            var sphere = a.IsSphere ? a : b;
            var box = a.IsSphere ? b : a;
            var closest = Vector3.Clamp(sphere.Center, box.Min, box.Max);
            var d = sphere.Center - closest;
            float dist = d.Length();
            Vector3 n;
            if (dist > 1e-6f)
            {
                if (dist >= sphere.Radius) return false;
                n = d / dist;
                depth = sphere.Radius - dist;
            }
            else
            {
                // Sphere center inside the box: push out along the axis of least penetration.
                BoxBox(sphere.Center - new Vector3(sphere.Radius), sphere.Center + new Vector3(sphere.Radius), box.Min, box.Max, out n, out depth);
            }
            normal = a.IsSphere ? n : -n;
            return true;
        }
        return BoxBox(a.Min, a.Max, b.Min, b.Max, out normal, out depth);
    }

    private static bool BoxBox(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax, out Vector3 normal, out float depth)
    {
        normal = Vector3.UnitY; depth = 0;
        float px = MathF.Min(aMax.X, bMax.X) - MathF.Max(aMin.X, bMin.X);
        float py = MathF.Min(aMax.Y, bMax.Y) - MathF.Max(aMin.Y, bMin.Y);
        float pz = MathF.Min(aMax.Z, bMax.Z) - MathF.Max(aMin.Z, bMin.Z);
        if (px <= 0 || py <= 0 || pz <= 0) return false;
        var ac = (aMin + aMax) * 0.5f; var bc = (bMin + bMax) * 0.5f;
        if (py <= px && py <= pz) { normal = new Vector3(0, ac.Y >= bc.Y ? 1 : -1, 0); depth = py; }
        else if (px <= pz) { normal = new Vector3(ac.X >= bc.X ? 1 : -1, 0, 0); depth = px; }
        else { normal = new Vector3(0, 0, ac.Z >= bc.Z ? 1 : -1); depth = pz; }
        return true;
    }

    private static bool Inside(Vector3 min, Vector3 max, Vector3 from, Vector3 to) =>
        min.X >= from.X && min.Y >= from.Y && min.Z >= from.Z && max.X <= to.X && max.Y <= to.Y && max.Z <= to.Z;

    private static bool Overlaps(Vector3 aMin, Vector3 aMax, Vector3 bMin, Vector3 bMax) =>
        aMin.X < bMax.X && aMax.X > bMin.X && aMin.Y < bMax.Y && aMax.Y > bMin.Y && aMin.Z < bMax.Z && aMax.Z > bMin.Z;

    private void MoveObject(GameObject o, Vector3 worldDelta)
    {
        if (o.Transform is not { } t || worldDelta == Vector3.Zero) return;
        var local = worldDelta;
        if (o.ParentId is not null && Matrix4x4.Invert(_scene.GetParentMatrix(o), out var inv))
            local = Vector3.TransformNormal(worldDelta, inv);
        t.Position = Finite(t.Position + local);
    }

    private static Vector3 Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? v : Vector3.Zero;

    private void DetectContacts()
    {
        _next.Clear();
        foreach (var s in _shapes) Refresh(s);
        for (int i = 0; i < _shapes.Count; i++)
        {
            var a = _shapes[i];
            // Touching counts as contact: expand a little so resting objects keep their contact.
            var pad = new Vector3(0.01f);
            _grid.Find(a.Min - pad, a.Max + pad, i, _near);
            foreach (int j in _near)
            {
                var b = _shapes[j];
                if (a.Object == b.Object || (a.Body is null && b.Body is null)) continue;
                if (!Overlaps(a.Min - pad, a.Max + pad, b.Min, b.Max) || Together(_scene, a.Object, a.Carrier, b.Object, b.Carrier)) continue;
                if ((a.IsSphere || b.IsSphere) && !Penetration(Grow(a, 0.01f), b, out _, out _)) continue;
                _next.Add((a.Collider, b.Collider));
            }
        }
        foreach (var pair in _next) if (!_contacts.Contains(pair)) Fire(pair, enter: true);
        foreach (var pair in _contacts) if (!_next.Contains(pair)) Fire(pair, enter: false);
        (_contacts, _next) = (_next, _contacts);
    }

    /// <summary>True for a character and what it holds, and for two things held by the same one. They don't touch each other.</summary>
    internal static bool Together(Scene scene, GameObject a, GameObject? carrierOfA, GameObject b, GameObject? carrierOfB)
    {
        if (carrierOfA is null && carrierOfB is null) return false;
        if (carrierOfA == carrierOfB) return true;
        return carrierOfA is not null && (scene.IsInside(b, carrierOfA) || scene.IsInside(carrierOfA, b))
            || carrierOfB is not null && (scene.IsInside(a, carrierOfB) || scene.IsInside(carrierOfB, a));
    }

    private Shape? ShapeOf(Collider3D c)
    {
        if (c.GameObject is not { } o || c is not (BoxCollider3D or SphereCollider3D or CapsuleCollider3D or ModelCollider3D)) return null;
        var s = new Shape { Collider = c, Object = o, Body = o.GetComponent<Rigidbody3D>() };
        Measure(s);
        return s;
    }

    /// <summary>Which way and where two colliders touch. The normal points from <paramref name="b"/> to <paramref name="a"/>.</summary>
    private (Vector3 Normal, Vector3 Point) Touch(Collider3D a, Collider3D b)
    {
        if (ShapeOf(a) is not { } s || ShapeOf(b) is not { } other) return (Vector3.UnitY, Vector3.Zero);
        if (!Penetration(Grow(s, 0.01f), other, out var normal, out _))
            normal = s.Center - other.Center is var d && d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY; // they part
        if (s.IsSphere) return (normal, s.Center - normal * s.Radius);
        if (other.IsSphere) return (normal, other.Center + normal * other.Radius);
        return (normal, (Vector3.Max(s.Min, other.Min) + Vector3.Min(s.Max, other.Max)) / 2); // the middle of the part they share
    }

    private static Shape Grow(Shape s, float by) => new()
    {
        Collider = s.Collider, Object = s.Object, Body = s.Body, IsSphere = s.IsSphere, Center = s.Center,
        HalfExtents = s.HalfExtents + new Vector3(by), Radius = s.Radius + by,
    };

    private void Fire((Collider3D A, Collider3D B) pair, bool enter)
    {
        var (a, b) = pair;
        if (a.GameObject is null || b.GameObject is null) return;
        bool trigger = a.IsTrigger || b.IsTrigger;
        var (n, at) = Touch(a, b);
        var speed = (a.GameObject.GetComponent<Rigidbody3D>()?.VelocityBeforeHits ?? Vector3.Zero) - (b.GameObject.GetComponent<Rigidbody3D>()?.VelocityBeforeHits ?? Vector3.Zero);
        var forA = new Collision3D { Other = b.GameObject, OtherCollider = b, Normal = n, Point = at, RelativeVelocity = speed, IsTrigger = trigger };
        var forB = new Collision3D { Other = a.GameObject, OtherCollider = a, Normal = -n, Point = at, RelativeVelocity = -speed, IsTrigger = trigger };
        Notify(a.GameObject, forA, enter, trigger);
        Notify(b.GameObject, forB, enter, trigger);
    }

    internal static void Notify(GameObject o, Collision3D c, bool enter, bool trigger)
    {
        foreach (var comp in o.Components.ToArray())
        {
            try
            {
                if (trigger) { if (enter) comp.OnTriggerEnter3D(c); else comp.OnTriggerExit3D(c); }
                else { if (enter) comp.OnCollisionEnter3D(c); else comp.OnCollisionExit3D(c); }
            }
            catch (Exception ex) { Log.Error("physics", $"{comp.TypeName} on '{o.Name}' threw in a 3D contact callback: {ex.Message}"); }
        }
    }

    public RaycastHit3D? Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null)
    {
        if (direction.LengthSquared() < 1e-12f) return null;
        var dir = Vector3.Normalize(direction);
        if (_shapes.Count == 0) Collect();
        RaycastHit3D? best = null;
        foreach (var s in _shapes)
        {
            if (s.Collider.IsTrigger || s.Object == ignore || ignore is not null && s.Carrier == ignore || (layerMask & (1 << s.Collider.Layer)) == 0) continue;
            Refresh(s);
            float t; Vector3 n;
            if (s.IsSphere)
            {
                var oc = origin - s.Center;
                float b = Vector3.Dot(oc, dir), c = oc.LengthSquared() - s.Radius * s.Radius, disc = b * b - c;
                if (disc < 0) continue;
                t = -b - MathF.Sqrt(disc);
                if (t < 0) t = -b + MathF.Sqrt(disc);
                if (t < 0) continue;
                n = Vector3.Normalize(origin + dir * t - s.Center);
            }
            else if (!RayBox(origin, dir, s.Min, s.Max, out t, out n)) continue;
            if (t > maxDistance || (best is { } h && h.Distance <= t)) continue;
            best = new RaycastHit3D(s.Object, s.Collider, origin + dir * t, n, t);
        }
        return best;
    }

    private static bool RayBox(Vector3 o, Vector3 d, Vector3 min, Vector3 max, out float t, out Vector3 normal)
    {
        float tmin = 0, tmax = float.MaxValue;
        normal = Vector3.Zero; t = 0;
        Vector3 nEnter = Vector3.Zero;
        for (int axis = 0; axis < 3; axis++)
        {
            float oa = axis == 0 ? o.X : axis == 1 ? o.Y : o.Z, da = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
            float mn = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z, mx = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;
            if (MathF.Abs(da) < 1e-9f) { if (oa < mn || oa > mx) return false; continue; }
            float t1 = (mn - oa) / da, t2 = (mx - oa) / da;
            var axisN = axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
            var n1 = -axisN;
            if (t1 > t2) { (t1, t2) = (t2, t1); n1 = axisN; }
            if (t1 > tmin) { tmin = t1; nEnter = n1; }
            tmax = MathF.Min(tmax, t2);
            if (tmin > tmax) return false;
        }
        t = tmin;
        normal = nEnter == Vector3.Zero ? -Vector3.Normalize(d) : nEnter;
        return true;
    }

    public IReadOnlyList<GameObject> OverlapSphere(Vector3 center, float radius, int layerMask = -1, bool includeTriggers = false)
    {
        if (_shapes.Count == 0) Collect();
        var probe = new Shape { Collider = null!, Object = null!, IsSphere = true, Center = center, Radius = radius };
        var result = new List<GameObject>();
        foreach (var s in _shapes)
        {
            if ((!includeTriggers && s.Collider.IsTrigger) || (layerMask & (1 << s.Collider.Layer)) == 0 || result.Contains(s.Object)) continue;
            Refresh(s);
            if (Penetration(probe, s, out _, out _)) result.Add(s.Object);
        }
        return result;
    }
}

/// <summary>
/// Third-person character movement for 3D: walks with the MoveX/MoveY axes (relative to the camera by default), turns
/// to face where it walks and jumps with the Jump action. Needs a Rigidbody3D and a 3D collider.
/// </summary>
[ComponentInfo("CharacterController3D", Category = "Gameplay",
    Description = "Walks with MoveX/MoveY (WASD/arrows, relative to the camera), turns to face the walking direction and jumps with Jump. Needs Rigidbody3D + a 3D collider.")]
public sealed class CharacterController3D : Component
{
    [Property("Walking speed in units per second.", Min = 0)]
    public float MoveSpeed { get; set; } = 5f;

    [Property("How fast it reaches walking speed (units/s²).", Min = 0)]
    public float Acceleration { get; set; } = 40f;

    [Property("Upward speed when jumping.", Min = 0)]
    public float JumpSpeed { get; set; } = 7f;

    [Property("Turning speed in degrees per second (0 = never turn).", Min = 0)]
    public float TurnSpeed { get; set; } = 720f;

    [Property("Move relative to the main camera's view (W = away from the camera). Off = W moves towards -Z.")]
    public bool CameraRelative { get; set; } = true;

    [Property("Input axis for left/right.")]
    public string HorizontalAxis { get; set; } = "MoveX";

    [Property("Input axis for forward/back.")]
    public string VerticalAxis { get; set; } = "MoveY";

    [Property("Input action that jumps.")]
    public string JumpAction { get; set; } = "Jump";

    private bool _jumpQueued;

    /// <summary>True while a <see cref="FirstPersonCamera"/> turns it.</summary>
    internal bool LookedThrough { get; set; }

    public override void OnUpdate(float deltaTime)
    {
        if (Game?.Input is { } input && !string.IsNullOrEmpty(JumpAction) && input.WasActionPressed(JumpAction)) _jumpQueued = true;
    }

    public override void OnFixedUpdate(float dt)
    {
        if (Game is not { } game || GameObject is not { } self) return;
        var body = self.GetComponent<Rigidbody3D>();
        if (body is null) return;
        var input = game.Input;
        var move = new Vector2(input.GetAxis(HorizontalAxis), input.GetAxis(VerticalAxis));
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        var wish = (CameraRelative && self.Scene is { } scene ? Space3D.WalkDirection(scene, move) : new Vector3(move.X, 0, -move.Y)) * MoveSpeed;
        var v = body.Velocity;
        var horizontal = new Vector3(v.X, 0, v.Z);
        var change = wish - horizontal;
        float maxChange = Acceleration * dt;
        if (change.Length() > maxChange) change = Vector3.Normalize(change) * maxChange;
        v += change;
        v.Y = _jumpQueued && body.IsGrounded ? JumpSpeed : body.AlongSlope(v);
        _jumpQueued = false;
        body.Velocity = v;

        if (TurnSpeed > 0 && !LookedThrough && wish.LengthSquared() > 0.01f && self.Transform is { } t)
        {
            float target = MathF.Atan2(-wish.X, -wish.Z) * 180f / MathF.PI;
            float current = t.Rotation.Y;
            float delta = ((target - current) % 360 + 540) % 360 - 180;
            float stepDeg = TurnSpeed * dt;
            current += Math.Clamp(delta, -stepDeg, stepDeg);
            t.Rotation = new Vector3(t.Rotation.X, current, t.Rotation.Z);
        }
    }
}

/// <summary>Keeps the camera behind and above a target object and looking at it (third-person camera).</summary>
[ComponentInfo("CameraFollow3D", Category = "Gameplay",
    Description = "Follows a target in 3D from a fixed offset (world space) and looks at it. Put it on the camera.")]
public sealed class CameraFollow3D : Component
{
    [Property("The object to follow.")]
    public EntityRef Target { get; set; }

    [Property("Camera position relative to the target, in world units.")]
    public Vector3 Offset { get; set; } = new(0, 5, 9);

    [Property("How quickly the camera catches up (higher = snappier; 0 = instantly).", Min = 0)]
    public float Smoothing { get; set; } = 6f;

    [Property("Point the camera at the target.")]
    public bool LookAtTarget { get; set; } = true;

    public override void OnLateUpdate(float dt) => Follow(dt);
    public override void OnStart() => Follow(0);

    private void Follow(float dt)
    {
        if (GameObject?.Scene is not { } scene || GameObject.Transform is not { } t || Target.IsEmpty || scene.Find(Target.Id) is not { } target) return;
        var targetPos = scene.GetWorldMatrix(target).Translation;
        var desired = targetPos + Offset;
        var k = Smoothing <= 0 || dt <= 0 ? 1f : 1f - MathF.Exp(-Smoothing * dt);
        t.Position = Vector3.Lerp(t.Position, desired, k);
        if (!LookAtTarget) return;
        var dir = targetPos + new Vector3(0, 0.5f, 0) - t.Position;
        if (dir.LengthSquared() < 1e-6f) return;
        t.Rotation = Space3D.LookRotation(dir);
    }
}
