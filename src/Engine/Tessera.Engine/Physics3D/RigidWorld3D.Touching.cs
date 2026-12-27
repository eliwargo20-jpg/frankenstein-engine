using System.Numerics;
using Jitter2.Collision;
using Jitter2.Collision.Shapes;
using Jitter2.Dynamics;
using Jitter2.LinearMath;
using Tessera.EntityComponentSystem;

namespace Tessera.Physics3D;

/// <summary>What touches what, and the questions that blocks ask about the world.</summary>
public sealed partial class RigidWorld3D
{
    /// <summary>Solid things that touch may lose each other for a moment (a rolling ball, a small bounce). That is not "stopped touching" yet.</summary>
    private const int StepsApart = 3;

    private readonly record struct Pair(Part A, Part B);
    private sealed class Touch { public int Seen; public Vector3 Normal, Point; public bool Solid; }

    private readonly Dictionary<Pair, Touch> _touching = new();
    private readonly List<Part> _triggers = new();
    private readonly List<IDynamicTreeProxy> _found = new();
    private readonly List<(Part Part, RigidBodyShape Shape)> _around = new();
    private readonly List<(Pair Pair, Touch Touch, bool Enter)> _news = new();
    private int _step;

    // ---- surfaces ------------------------------------------------------------------------------------------------

    /// <summary>Friction and bounciness can change while the game runs, for example with the property blocks.</summary>
    private void ReadSurface(Item item)
    {
        bool changed = false;
        foreach (var p in item.Parts)
        {
            var c = p.Collider;
            if (p.Friction == c.Friction && p.Bounciness == c.Bounciness) continue;
            (p.Friction, p.Bounciness) = (c.Friction, c.Bounciness);
            changed = true;
        }
        if (!changed || item.Body is not { } body) return;
        // How high something bounces is decided at the first touch, before SetSurface; the library takes the bounciest of the two bodies there.
        float bounce = 0;
        foreach (var p in item.Parts) if (!p.Trigger) bounce = MathF.Max(bounce, Safe(p.Bounciness));
        body.Restitution = MathF.Min(bounce, 1);
        foreach (var a in body.Contacts) SetSurface(a);
    }

    private static float Safe(float v) => v > 0 && float.IsFinite(v) ? v : 0;

    private void SetSurface(Arbiter touch)
    {
        ref var data = ref touch.Handle.Data;
        if (!_partOf.TryGetValue(data.Key.Key1, out var a) || !_partOf.TryGetValue(data.Key.Key2, out var b)) return;
        // A character that walks into a wall would hold on to it. It stops by itself, so it needs no friction.
        data.Friction = a.Item.Walks || b.Item.Walks ? 0 : MathF.Sqrt(Safe(a.Collider.Friction) * Safe(b.Collider.Friction));
        data.Restitution = Math.Clamp(MathF.Max(Safe(a.Collider.Bounciness), Safe(b.Collider.Bounciness)), 0, 1);
    }

    /// <summary>
    /// A contact point is let go when the two surfaces slide on, also in the middle of a step. So the points that were used during the step
    /// (the same bits, four places further) count too: otherwise someone who runs would be in the air.
    /// </summary>
    private static uint Points(in ContactData data) => (data.UsageMask | data.UsageMask >> 4) & ContactData.MaskContactAll;
    private static bool Touches(in ContactData data) => Points(data) != 0;

    private static bool StandsOnSomething(RigidBody body, Rigidbody3D rigid)
    {
        float flattest = 0.6f;
        foreach (var a in body.Contacts)
        {
            ref var data = ref a.Handle.Data;
            // The normal points from the first body to the second. Whoever just jumped off is not standing any more.
            var normal = a.Body2 == body ? data.Normal : -data.Normal;
            if (!Touches(data) || normal.Y <= flattest || JVector.Dot(a.Body2.Velocity - a.Body1.Velocity, data.Normal) >= 0.5f) continue;
            flattest = normal.Y;
            (rigid.GroundNormal, rigid.GroundVelocity) = (Vec(normal), Vec((a.Body2 == body ? a.Body1 : a.Body2).Velocity));
        }
        return flattest > 0.6f;
    }

    // ---- began and stopped touching ------------------------------------------------------------------------------

    private void FindTouching()
    {
        _step++;
        _news.Clear();
        foreach (var item in _order)
        {
            if (item.Body is not { } body) continue;
            if (item.Moves)
            {
                foreach (var a in body.Contacts)
                {
                    if (a.Body1 != body && a.Body1.MotionType == MotionType.Dynamic) continue; // the other one reports it
                    ref var data = ref a.Handle.Data;
                    if (!Touches(data) || !_partOf.TryGetValue(data.Key.Key1, out var p1) || !_partOf.TryGetValue(data.Key.Key2, out var p2)) continue;
                    if (IsNew(p1, p2, solid: true, out var touch, out bool swapped))
                    {
                        touch.Normal = Vec(data.Normal) * (swapped ? 1 : -1);
                        touch.Point = PointOf(data, a.Body1);
                    }
                }
            }
            else if (item.Type == BodyType3D.Kinematic) FindNextToKinematic(item);
        }
        FindInTriggers();

        foreach (var (pair, touch) in _touching)
            if (_step - touch.Seen >= (touch.Solid ? StepsApart : 1) || Gone(pair.A) || Gone(pair.B)) _news.Add((pair, touch, false));
        foreach (var n in _news) if (!n.Enter) _touching.Remove(n.Pair);
        // Last of all: the blocks that run now may change anything.
        foreach (var (pair, touch, enter) in _news) Report(pair, touch, enter);
    }

    private bool Gone(Part p) => p.Item.Stamp != _stamp || !p.Item.Parts.Contains(p);

    /// <summary>Notes that two colliders touch in this step. True when they didn't before.</summary>
    private bool IsNew(Part p1, Part p2, bool solid, out Touch touch, out bool swapped)
    {
        swapped = p1.Index > p2.Index;
        var pair = swapped ? new Pair(p2, p1) : new Pair(p1, p2);
        bool isNew = !_touching.TryGetValue(pair, out touch!);
        if (isNew)
        {
            _touching.Add(pair, touch = new Touch { Solid = solid });
            _news.Add((pair, touch, true));
        }
        touch.Seen = _step;
        return isNew;
    }

    /// <summary>The middle of the places where two things touch.</summary>
    private static Vector3 PointOf(in ContactData data, RigidBody first)
    {
        uint points = Points(data);
        var sum = JVector.Zero;
        int n = 0;
        if ((points & ContactData.MaskContact0) != 0) { sum += data.Contact0.RelativePosition1; n++; }
        if ((points & ContactData.MaskContact1) != 0) { sum += data.Contact1.RelativePosition1; n++; }
        if ((points & ContactData.MaskContact2) != 0) { sum += data.Contact2.RelativePosition1; n++; }
        if ((points & ContactData.MaskContact3) != 0) { sum += data.Contact3.RelativePosition1; n++; }
        return Vec(first.Position) + Vec(sum) / Math.Max(n, 1);
    }

    /// <summary>The library doesn't look at kinematic things that touch walls or each other, because nothing gives way there. Blocks want to know.</summary>
    private void FindNextToKinematic(Item item)
    {
        foreach (var p in item.Parts)
        {
            if (p.Trigger) continue;
            var box = p.Shape.WorldBoundingBox;
            // The library keeps no box for the one around a model, because only its triangles are in the world.
            if (p.Triangles is not null) p.Shape.CalculateBoundingBox(item.Orientation, item.Center, out box);
            foreach (var (other, shape) in Around(box))
                if (other.Item != item && !Together(item, other.Item) && !other.Item.Moves && (other.Item.Type is null || other.Index > p.Index) && Inside(p, other, shape, out var normal, out var point)
                    && IsNew(p, other, solid: true, out var touch, out bool swapped)) (touch.Normal, touch.Point) = (swapped ? normal : -normal, point);
        }
    }

    /// <summary>
    /// Triggers are not in the library's world: what is inside them is looked up in every step. So it doesn't matter whether something
    /// sleeps, and nothing "leaves" a trigger by waking up in it.
    /// </summary>
    private void FindInTriggers()
    {
        _triggers.Clear();
        foreach (var item in _order)
            foreach (var p in item.Parts)
            {
                if (!p.Trigger) continue;
                p.Shape.CalculateBoundingBox(item.Orientation, item.Center, out p.Bounds);
                _triggers.Add(p);
            }
        foreach (var p in _triggers)
        {
            foreach (var (other, shape) in Around(p.Bounds)) Check(p, other, shape);
            if (p.Item.Rigid is null) continue;
            foreach (var other in _triggers)
                if ((other.Item.Rigid is null || other.Index > p.Index) && !JBoundingBox.Disjoint(p.Bounds, other.Bounds)) Check(p, other, other.Shape);
        }

        void Check(Part p, Part other, RigidBodyShape shape)
        {
            if (other.Item == p.Item || (p.Item.Rigid is null && other.Item.Rigid is null) || Together(p.Item, other.Item)) return;
            if (Inside(p, other, shape, out var normal, out var point) && IsNew(p, other, solid: false, out var touch, out bool swapped))
                (touch.Normal, touch.Point) = (swapped ? normal : -normal, point);
        }
    }

    /// <summary>
    /// The colliders whose boxes meet this one, always in the same order. A model comes once for each triangle there.
    /// The list is used again by the next call.
    /// </summary>
    private List<(Part Part, RigidBodyShape Shape)> Around(in JBoundingBox box)
    {
        _found.Clear();
        _world.DynamicTree.Query(_found, box);
        var parts = _around;
        parts.Clear();
        foreach (var f in _found) if (f is RigidBodyShape s && _partOf.TryGetValue(s.ShapeId, out var p)) parts.Add((p, s));
        if (parts.Count > 1) parts.Sort(static (a, b) => a.Part.Index != b.Part.Index ? a.Part.Index.CompareTo(b.Part.Index) : a.Shape.ShapeId.CompareTo(b.Shape.ShapeId));
        return parts;
    }

    /// <summary>True when two colliders overlap. The normal points from <paramref name="a"/> to <paramref name="b"/>.</summary>
    private static bool Inside(Part a, Part b, RigidBodyShape shapeOfB, out Vector3 normal, out Vector3 point)
    {
        (normal, point) = (Vector3.UnitY, Vector3.Zero);
        JQuaternion qa = a.Item.Orientation, qb = b.Item.Orientation;
        JVector pa = a.Item.Center, pb = b.Item.Center;
        if (!NarrowPhase.Overlap(a.Shape, shapeOfB, qa, qb, pa, pb)) return false;
        if (NarrowPhase.Collision(a.Shape, shapeOfB, qa, qb, pa, pb, out var on, out _, out var n, out _) && IsFinite(Vec(n)) && n.LengthSquared() > 0.5f)
            (normal, point) = (Vec(n), Vec(on));
        else point = Vec(pb);
        return true;
    }

    private static void Report(Pair pair, Touch touch, bool enter)
    {
        Collider3D a = pair.A.Collider, b = pair.B.Collider;
        if (a.GameObject is not { } first || b.GameObject is not { } second) return;
        bool trigger = pair.A.Trigger || pair.B.Trigger;
        var speed = (pair.A.Item.Rigid?.VelocityBeforeHits ?? Vector3.Zero) - (pair.B.Item.Rigid?.VelocityBeforeHits ?? Vector3.Zero);
        PhysicsWorld3D.Notify(first, new Collision3D { Other = second, OtherCollider = b, Normal = touch.Normal, Point = touch.Point, RelativeVelocity = speed, IsTrigger = trigger }, enter, trigger);
        PhysicsWorld3D.Notify(second, new Collision3D { Other = first, OtherCollider = a, Normal = -touch.Normal, Point = touch.Point, RelativeVelocity = -speed, IsTrigger = trigger }, enter, trigger);
    }

    // ---- questions -----------------------------------------------------------------------------------------------

    public RaycastHit3D? Raycast(Vector3 origin, Vector3 direction, float maxDistance, int layerMask = -1, GameObject? ignore = null)
    {
        if (_disposed || !IsFinite(origin) || !IsFinite(direction) || direction.LengthSquared() < 1e-12f || !(maxDistance >= 0)) return null;
        Sync(); // blocks may have moved something since the last step
        var dir = Vector3.Normalize(direction);
        if (!_world.DynamicTree.RayCast(Vec(origin), Vec(dir), MathF.Min(maxDistance, 1e7f), Counts, null, out var proxy, out var normal, out float distance)) return null;
        if (proxy is not RigidBodyShape shape || !_partOf.TryGetValue(shape.ShapeId, out var part)) return null;
        var n = Vec(normal);
        return new RaycastHit3D(part.Item.Object, part.Collider, origin + dir * distance, IsFinite(n) && n.LengthSquared() > 1e-6f ? Vector3.Normalize(n) : -dir, distance);

        bool Counts(IDynamicTreeProxy p) => p is RigidBodyShape s && _partOf.TryGetValue(s.ShapeId, out var part) && part.Item.Object != ignore && (ignore is null || part.Item.Carrier != ignore) && InLayers(part, layerMask);
    }

    private static bool InLayers(Part p, int mask) => (mask & (1 << p.Collider.Layer)) != 0;

    public IReadOnlyList<GameObject> OverlapSphere(Vector3 center, float radius, int layerMask = -1, bool includeTriggers = false)
    {
        var result = new List<GameObject>();
        if (_disposed || !IsFinite(center) || !float.IsFinite(radius) || radius <= 0) return result;
        Sync();
        var ball = SupportPrimitives.CreateSphere(radius);
        var box = new JBoundingBox(Vec(center - new Vector3(radius)), Vec(center + new Vector3(radius)));
        var parts = Around(box);
        if (includeTriggers) parts.AddRange(_order.SelectMany(i => i.Parts).Where(p => p.Trigger).Select(p => (p, p.Shape)));
        foreach (var (p, shape) in parts)
            if (InLayers(p, layerMask) && !result.Contains(p.Item.Object)
                && NarrowPhase.Overlap(ball, shape, JQuaternion.Identity, p.Item.Orientation, Vec(center), p.Item.Center)) result.Add(p.Item.Object);
        return result;
    }
}
