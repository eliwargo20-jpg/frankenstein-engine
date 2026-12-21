using System.Numerics;
using Box2D.NET;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Manifolds;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Worlds;

namespace Tessera.Physics2D;

/// <summary>
/// Capsules, polygons and one-way platforms. The engine's own trigger, ray and overlap tests use Box2D's geometry
/// functions for these shapes, so they agree with the shapes Box2D simulates.
/// </summary>
public sealed partial class PhysicsWorld2D
{
    /// <summary>One shape, or one convex piece of a polygon, in world coordinates.</summary>
    private struct Piece
    {
        public bool IsCircle;
        public B2Circle Circle;
        public B2Polygon Polygon;
    }

    private static readonly B2Transform s_identity = new() { p = new B2Vec2(0, 0), q = new B2Rot(1, 0) };

    /// <summary>A one-way platform blocks things only when they are this little inside it (plus one step's fall), from its top side.</summary>
    private const float OneWayTolerance = 0.02f;

    /// <summary>How far up a contact's direction must point (dot with the platform's up) for a one-way platform to block.</summary>
    private const float OneWayMinUp = 0.7f;

    private HashSet<PairKey> _passing = new(), _passingSeen = new();   // let through: stays so until apart or clear above
    private HashSet<PairKey> _holding = new(), _holdingSeen = new();   // blocked: stays so while touching
    private WeakReference<PhysicsWorld2D>? _self;

    /// <summary>Number of pieces a shape is tested as (a polygon's convex pieces; one otherwise).</summary>
    private static int PieceCount(ref Shape sh) => sh.Geo == ColliderKind2D.Polygon && sh.Poly is { } p ? p.Hulls.Length : 1;

    /// <summary>Piece <paramref name="i"/> of a shape, where the shape is now.</summary>
    private static Piece GetPiece(ref Shape sh, int i)
    {
        var rot = new B2Rot(sh.Cos, sh.Sin);
        switch (sh.Geo)
        {
            case ColliderKind2D.Circle:
                return new Piece { IsCircle = true, Circle = new B2Circle(ToB2(sh.Center), sh.Radius) };
            case ColliderKind2D.Capsule:
            {
                PhysicsGeometry2D.CapsuleEnds(sh.LocalHalf, out var e1, out var e2, out var r);
                var p1 = sh.Center + PhysicsGeometry2D.Rotate(e1, sh.Cos, sh.Sin);
                var p2 = sh.Center + PhysicsGeometry2D.Rotate(e2, sh.Cos, sh.Sin);
                return new Piece { Polygon = b2MakeCapsule(ToB2(p1), ToB2(p2), r) };
            }
            case ColliderKind2D.Polygon when sh.Poly is { } poly:
                return new Piece { Polygon = b2MakeOffsetPolygon(in poly.Hulls[i], ToB2(sh.Center), rot) };
            default:
                return new Piece { Polygon = b2MakeOffsetBox(sh.Half.X, sh.Half.Y, ToB2(sh.Center), rot) };
        }
    }

    /// <summary>Overlap of two pieces; <paramref name="normal"/> points from B towards A, <paramref name="depth"/> &gt; 0 when they overlap.</summary>
    private static bool Overlap(ref Piece a, ref Piece b, out Vector2 normal, out float depth)
    {
        var xf = s_identity;
        B2Manifold m;
        bool flip = false;
        if (a.IsCircle && b.IsCircle) return CircleCircle(FromB2(a.Circle.center), a.Circle.radius, FromB2(b.Circle.center), b.Circle.radius, out normal, out depth);
        if (b.IsCircle) m = b2CollidePolygonAndCircle(ref a.Polygon, in xf, in b.Circle, in xf);
        else if (a.IsCircle)
        {
            m = b2CollidePolygonAndCircle(ref b.Polygon, in xf, in a.Circle, in xf);
            flip = true;
        }
        else m = b2CollidePolygons(ref a.Polygon, in xf, ref b.Polygon, in xf);
        normal = default;
        depth = 0;
        if (m.pointCount <= 0) return false;
        float sep = float.MaxValue;
        for (int p = 0; p < m.pointCount; p++) sep = MathF.Min(sep, m.points[p].separation);
        if (!(sep < 0)) return false;
        // Box2D's normal points from its first shape to its second.
        var n = FromB2(m.normal);
        normal = flip ? n : -n;
        depth = -sep;
        return true;
    }

    /// <summary>Overlap of any two shapes (at least one a capsule or polygon): the deepest overlap of their pieces.</summary>
    private static bool CollideAny(ref Shape a, ref Shape b, out Vector2 normal, out float depth)
    {
        normal = default;
        depth = 0;
        bool any = false;
        int na = PieceCount(ref a), nb = PieceCount(ref b);
        for (int i = 0; i < na; i++)
        {
            var pa = GetPiece(ref a, i);
            for (int j = 0; j < nb; j++)
            {
                var pb = GetPiece(ref b, j);
                if (!Overlap(ref pa, ref pb, out var n, out var d) || d <= depth) continue;
                normal = n;
                depth = d;
                any = true;
            }
        }
        return any;
    }

    /// <summary>Overlap of a shape and a query piece (a box or circle being asked about).</summary>
    private static bool OverlapsPiece(ref Shape sh, ref Piece query)
    {
        int n = PieceCount(ref sh);
        for (int i = 0; i < n; i++)
        {
            var p = GetPiece(ref sh, i);
            if (Overlap(ref p, ref query, out _, out var d) && d > 0) return true;
        }
        return false;
    }

    /// <summary>Ray against a capsule or polygon. <paramref name="t"/> is the distance along the unit direction <paramref name="d"/>.</summary>
    private static bool RayAny(ref Shape sh, Vector2 origin, Vector2 d, float maxT, out float t, out Vector2 normal)
    {
        t = float.MaxValue;
        normal = default;
        bool any = false;
        int n = PieceCount(ref sh);
        float reach = MathF.Min(maxT, 1e6f);
        var input = new B2RayCastInput(ToB2(origin), ToB2(d * reach), 1f);
        if (sh.Geo == ColliderKind2D.Capsule)
        {
            // Exact round ends (a capsule polygon's ray test is a little rounded off).
            PhysicsGeometry2D.CapsuleEnds(sh.LocalHalf, out var e1, out var e2, out var r);
            var capsule = new B2Capsule(ToB2(sh.Center + PhysicsGeometry2D.Rotate(e1, sh.Cos, sh.Sin)), ToB2(sh.Center + PhysicsGeometry2D.Rotate(e2, sh.Cos, sh.Sin)), r);
            if (b2PointInCapsule(in capsule, ToB2(origin)))
            {
                t = 0;
                normal = -d;
                return true;
            }
            var cast = b2RayCastCapsule(in capsule, in input);
            if (!cast.hit) return false;
            t = cast.fraction * reach;
            normal = FromB2(cast.normal);
            return true;
        }
        for (int i = 0; i < n; i++)
        {
            var p = GetPiece(ref sh, i);
            if (b2PointInPolygon(ref p.Polygon, ToB2(origin)))
            {
                t = 0;
                normal = -d;
                return true;
            }
            var hit = b2RayCastPolygon(ref p.Polygon, in input);
            if (!hit.hit) continue;
            float ti = hit.fraction * reach;
            if (ti >= t) continue;
            t = ti;
            normal = FromB2(hit.normal);
            any = true;
        }
        return any;
    }

    /// <summary>Bounds of a capsule or polygon placed at <paramref name="sh"/>'s centre and angle.</summary>
    private static void AnyBounds(ref Shape sh, out Vector2 min, out Vector2 max)
    {
        if (sh.Geo == ColliderKind2D.Capsule)
        {
            PhysicsGeometry2D.CapsuleEnds(sh.LocalHalf, out var e1, out var e2, out var r);
            var p1 = sh.Center + PhysicsGeometry2D.Rotate(e1, sh.Cos, sh.Sin);
            var p2 = sh.Center + PhysicsGeometry2D.Rotate(e2, sh.Cos, sh.Sin);
            min = Vector2.Min(p1, p2) - new Vector2(r);
            max = Vector2.Max(p1, p2) + new Vector2(r);
            return;
        }
        min = new Vector2(float.MaxValue);
        max = new Vector2(float.MinValue);
        if (sh.Poly is { } poly)
            foreach (var v in poly.Outline)
            {
                var w = sh.Center + PhysicsGeometry2D.Rotate(v, sh.Cos, sh.Sin);
                min = Vector2.Min(min, w);
                max = Vector2.Max(max, w);
            }
        if (min.X > max.X) min = max = sh.Center;
    }

    // =====================================================================================================================
    // One-way platforms
    // =====================================================================================================================

    private void SetUpPreSolve()
    {
        _self ??= new WeakReference<PhysicsWorld2D>(this);
        // Box2D keeps the callback and its context for as long as the world lives: a weak reference lets a world nobody
        // disposed still be collected.
        b2World_SetPreSolveCallback(_b2, s_preSolve, _self);
    }

    private static readonly b2PreSolveFcn s_preSolve = PreSolveStatic;

    private static bool PreSolveStatic(B2ShapeId a, B2ShapeId b, B2Vec2 point, B2Vec2 normal, object context) =>
        context is not WeakReference<PhysicsWorld2D> w || !w.TryGetTarget(out var world) || world.PreSolve(a, b, normal);

    /// <summary>
    /// Box2D asks before solving each contact that involves a one-way shape. It is called at the start of a step (and for
    /// fast bodies caught by continuous collision), when the shapes are still where <see cref="Collect"/> put them.
    /// </summary>
    private bool PreSolve(B2ShapeId shapeA, B2ShapeId shapeB, B2Vec2 normal)
    {
        if (b2Shape_GetUserData(shapeA).oValue is not ShapeLink la || b2Shape_GetUserData(shapeB).oValue is not ShapeLink lb) return true;
        if (la.Index < 0 || lb.Index < 0 || la.Index >= _shapeCount || lb.Index >= _shapeCount) return true;
        var n = FromB2(normal); // from A to B
        bool solid = true;
        if (_shapes[la.Index].OneWay) solid &= Blocks(la.Index, lb.Index, n);
        if (_shapes[lb.Index].OneWay) solid &= Blocks(lb.Index, la.Index, -n);
        return solid;
    }

    /// <summary>
    /// Whether one-way shape <paramref name="platform"/> blocks <paramref name="other"/>: only from its top side, only when
    /// the other is not already part way through it, and not while the other is dropping through. A pair that was let
    /// through stays let through until the two are apart (or the other is clear above); a pair that was blocked stays
    /// blocked while they touch, even when the other sinks in a little on landing.
    /// </summary>
    private bool Blocks(int platform, int other, Vector2 platformToOther)
    {
        ref var p = ref _shapes[platform];
        ref var o = ref _shapes[other];
        var key = new PairKey(p.Comp, o.Comp);
        int body = MovingBody(ref o);
        bool dropping = body >= 0 && _bodies[body].Rb.DropRequested;
        bool passing = _passing.Contains(key);
        if (!dropping && !passing && _holding.Contains(key))
        {
            _holdingSeen.Add(key);
            return true;
        }
        bool fromAbove = Vector2.Dot(platformToOther, p.Up) > OneWayMinUp;
        // Something landing may already be up to one step's fall inside when Box2D first reports the contact.
        var approach = Vector2.Dot(StartVelocity(platform) - StartVelocity(other), p.Up);
        float allowed = passing ? 0f : OneWayTolerance + MathF.Max(0, approach) * _stepDt + Gravity.Length() * _stepDt * _stepDt;
        bool inside = Collide(ref p, ref o, out _, out var depth) && depth > allowed;
        if (!dropping && fromAbove && !inside)
        {
            _holdingSeen.Add(key);
            return true;
        }
        _passingSeen.Add(key);
        return false;
    }

    /// <summary>Velocity of a shape's moving body as given to Box2D for this step (zero for static shapes).</summary>
    private Vector2 StartVelocity(int shape)
    {
        int body = MovingBody(ref _shapes[shape]);
        return body >= 0 && _b2Bodies.TryGetValue(_bodies[body].Rb, out var rec) ? rec.StepVelocity : Vector2.Zero;
    }

    /// <summary>After Box2D's step: pairs not let through this step are apart now; drop requests are used up.</summary>
    private void EndOneWayStep()
    {
        (_passing, _passingSeen) = (_passingSeen, _passing);
        _passingSeen.Clear();
        (_holding, _holdingSeen) = (_holdingSeen, _holding);
        _holdingSeen.Clear();
        _holding.ExceptWith(_passing); // blocked by one call and let through by another this step: let through
        for (int b = 0; b < _bodyCount; b++) _bodies[b].Rb.DropRequested = false;
    }
}
