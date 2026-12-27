using System.Numerics;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;

namespace Tessera.Navigation;

/// <summary>
/// Walks to places and after other objects, around everything solid. Works in 3D and in 2D games seen from above. Blocks tell it where to
/// go ("walk to", "follow"). It moves the object's body, or the object itself when it has none.
/// </summary>
[ComponentInfo("PathWalker", Category = "Gameplay",
    Description = "Lets blocks such as \"walk to\" and \"follow\" find the way around walls, over ramps and up steps, in 3D and in 2D games seen from above. Select the object to see where it can walk.")]
public sealed class PathWalker : Component
{
    private enum Aim { Nothing, Place, Somebody }

    private const double SoonAgain = 0.2, LateAgain = 2, StuckFor = 0.5, GiveUpAfter = 5;

    private Aim _aim;
    private Vector3 _place, _searchedFor;
    private GameObject? _somebody;
    private float _distance, _speed;
    private WalkWay? _way;
    private int _next, _version;
    private double _searchAt, _checkAt, _stuck;
    private Vector3 _checkedPlace;
    private bool _there, _saidNoWay, _saidSideView;

    [Property("Walking speed in units per second, when the block doesn't say another one.", Min = 0)]
    public float Speed { get; set; } = 3;

    [Property("Turn to where it walks. In 2D the picture is mirrored when it walks to the left.")]
    public bool FaceDirection { get; set; } = true;

    [Property("Half of its width: how much room it needs beside walls. 0 = as its colliders are.", Min = 0)]
    public float Radius { get; set; }

    [Property("How much room it needs above the floor (3D only). 0 = as its colliders are.", Min = 0)]
    public float Height { get; set; }

    [Property("The highest step it walks up (3D only).", Min = 0)]
    public float StepHeight { get; set; } = 0.3f;

    [Property("The steepest ramp it walks on, in degrees (3D only).", Min = 0, Max = 80)]
    public float MaxSlope { get; set; } = 45;

    /// <summary>True from "walk to" or "follow" until it is there, or stops.</summary>
    public bool IsWalking => _aim != Aim.Nothing && !_there;

    /// <summary>The way it is on now, for tests and the debugger.</summary>
    public WalkWay? Way => _way;

    /// <summary>It got to the place, or to the object it follows.</summary>
    public event Action? Arrived;

    /// <summary>There is no way to where it should go.</summary>
    public event Action? FoundNoWay;

    // ------------------------------------------------------------------------------------------------- orders

    /// <summary>Walks to a place. Asking for the same place again changes nothing, so it can be used every frame.</summary>
    public void WalkTo(Vector3 place, float? speed = null)
    {
        if (!IsFinite(place)) return;
        _speed = Usable(speed);
        if (_aim == Aim.Place && Vector3.DistanceSquared(place, _place) < 1e-6f) return;
        if (_aim != Aim.Place) Begin();
        else (_there, _saidNoWay, _stuck) = (false, false, 0);
        (_aim, _place) = (Aim.Place, place);
    }

    /// <summary>Walks after an object until something else is asked for. It waits when it is as near as <paramref name="distance"/>.</summary>
    public void Follow(GameObject somebody, float distance = 0, float? speed = null)
    {
        _speed = Usable(speed);
        _distance = float.IsFinite(distance) ? MathF.Max(0, distance) : 0;
        if (_aim == Aim.Somebody && _somebody == somebody) return;
        Begin();
        (_aim, _somebody) = (Aim.Somebody, somebody);
    }

    /// <summary>Stands still.</summary>
    public void Stop()
    {
        if (_aim == Aim.Nothing) return;
        Begin();
        Move(Vector3.Zero, 0);
    }

    /// <summary>The way from here to a place, without walking there.</summary>
    public static WalkWay WayTo(GameObject walker, GameServices game, Vector3 place)
    {
        if (walker.Scene is not { } scene) return WalkWay.None;
        var own = walker.GetComponent<PathWalker>() ?? new PathWalker();
        return WalkMaps.For(game).Get(scene, game, own.SizeOf(scene, walker)).Find(FeetOf(scene, walker), place);
    }

    private float Usable(float? speed) => (speed ?? Speed) is var s && float.IsFinite(s) ? Math.Clamp(s, 0, 1000) : 0;

    private void Begin()
    {
        (_aim, _somebody, _way, _next) = (Aim.Nothing, null, null, 0);
        (_there, _saidNoWay, _searchAt, _checkAt, _stuck) = (false, false, 0, 0, 0);
    }

    // ------------------------------------------------------------------------------------------------- walking

    public override void OnStart()
    {
        if (Game is { } game) WalkMaps.For(game).LookAgain(); // this object is no wall any more
    }

    public override void OnDestroy()
    {
        Begin();
        (Arrived, FoundNoWay) = (null, null);
    }

    public override void OnFixedUpdate(float dt)
    {
        if (_aim == Aim.Nothing || Game is not { } game || GameObject is not { Scene: { } scene } self || !(dt > 0)) return;
        if (_aim == Aim.Somebody && (_somebody?.Scene != scene || !scene.IsActiveInHierarchy(_somebody))) { Stop(); return; }
        var here = FeetOf(scene, self);
        var to = _aim == Aim.Somebody ? FeetOf(scene, _somebody!) : _place;
        bool flat = scene.Dimension != SceneDimension.ThreeD;
        if (flat && IsSideView(game, self)) { WalkSideways(game, here, to, dt); return; }

        var size = SizeOf(scene, self);
        var maps = WalkMaps.For(game);
        var map = maps.Get(scene, game, size);
        double now = game.Time.Time;
        bool moved = Vector3.DistanceSquared(to, _searchedFor) > 1e-4f;
        if (_way is null || moved || maps.Version != _version)
        {
            // Somebody near who walks around is followed in every step; long ways are only searched for a few times in a second.
            bool later = _way is not null && maps.Version == _version && now < _searchAt;
            var way = moved && _way is not null ? map.Direct(here, to) : null;
            if (way is null && !later) way = maps.Find(game, map, here, to);
            if (way is not null)
            {
                (_way, _next, _searchedFor, _version) = (way, 0, to, maps.Version);
                // Far away, it doesn't matter yet where exactly the other one goes; and ways that were hard to find are looked for less often.
                double wait = Math.Max(way.Length / Math.Max(_speed, 0.1) * 0.1, way.Searched / 20_000.0);
                _searchAt = now + Math.Clamp(wait, SoonAgain, LateAgain);
                if (way.Reaches) _saidNoWay = false;
                else if (!_saidNoWay) { _saidNoWay = true; FoundNoWay?.Invoke(); if (_way != way) return; } // a script may have given another order
            }
        }
        if (_way is not { } on || _aim == Aim.Nothing) return; // it gets its turn in the next frame

        var points = on.Points;
        float near = MathF.Max(map.CellSize * 0.6f, _speed * dt);
        while (_next < points.Count - 1 && Between(flat, here, points[_next]).Length() < near) _next++;
        float left = 0;
        for (int i = _next; i < points.Count; i++) left += Between(flat, i == _next ? here : points[i - 1], points[i]).Length();

        float close = MathF.Max(0.02f, _speed * dt * 0.5f);
        if (_aim == Aim.Place)
        {
            if (left <= close) { End(on.Reaches); return; }
        }
        else
        {
            // Two bodies can't come nearer than until they touch. Without a distance it still goes on pushing, so that hits are noticed.
            float touching = size.Radius + SizeOf(scene, _somebody!).Radius + 0.15f, reached = MathF.Max(_distance, touching);
            bool there = on.Reaches && left <= (_there ? reached + 0.3f : reached);
            bool arrived = there && !_there;
            _there = there;
            if (arrived) { Arrived?.Invoke(); if (_aim != Aim.Somebody) return; }
            if (on.Reaches && left <= _distance || left <= close) { Move(Vector3.Zero, dt); return; }
        }

        var step = Between(flat, here, points[_next]);
        var direction = step.Length() is > 1e-5f and var far ? step / far : Vector3.Zero;
        // The last bit is done slower, so that it doesn't run past the place.
        Move(direction * (_next == points.Count - 1 ? MathF.Min(_speed, step.Length() / dt) : _speed), dt, map, here, size);
        if (FaceDirection) Face(scene, self, direction, dt);
        LookIfStuck(now, here, left, size, on);
    }

    private void End(bool there)
    {
        Begin();
        Move(Vector3.Zero, 0);
        if (there) Arrived?.Invoke();
    }

    /// <summary>Something that isn't on the map can be in the way, such as another character: then it looks for the way again, and gives up in the end.</summary>
    private void LookIfStuck(double now, Vector3 here, float left, WalkerSize size, WalkWay on)
    {
        if (now < _checkAt) return;
        bool first = _checkAt == 0;
        float went = Vector3.Distance(here, _checkedPlace);
        (_checkAt, _checkedPlace) = (now + StuckFor, here);
        if (first || _speed <= 0) return;
        if (went > _speed * StuckFor * 0.15f) { _stuck = 0; return; }
        _stuck += StuckFor;
        _way = null;
        if (_aim != Aim.Place) return;
        if (_stuck >= StuckFor * 2 && on.Reaches && left < size.Radius * 3) End(true); // somebody else stands on the very place
        else if (_stuck >= GiveUpAfter)
        {
            bool said = _saidNoWay;
            End(false);
            if (!said) FoundNoWay?.Invoke();
        }
    }

    private void Move(Vector3 velocity, float dt, WalkMap? map = null, Vector3 here = default, WalkerSize size = default)
    {
        if (GameObject is not { Scene: { } scene } self) return;
        if (self.GetComponent<Rigidbody2D>() is { } flatBody) { flatBody.Velocity = new(velocity.X, velocity.Y); return; }
        if (self.GetComponent<Rigidbody3D>() is { BodyType: BodyType3D.Dynamic } body)
        {
            float up = body.AlongSlope(velocity with { Y = body.Velocity.Y });
            if (velocity.LengthSquared() > 0.01f && map?.FloorAt(here + Vector3.Normalize(velocity) * (size.Radius + map.CellSize) + new Vector3(0, 0.02f, 0)) is { Level: true } ahead
                && ahead.Height - here.Y is > 0.03f and var rise && rise <= StepHeight + 0.02f)
                up = MathF.Max(up, MathF.Min(4, rise / 0.08f)); // lifts its foot onto the step
            body.Velocity = velocity with { Y = up };
            return;
        }
        // Nothing pulls these down, so they are put on the floor.
        var delta = velocity * dt;
        if (map?.FloorAt(here + delta + new Vector3(0, 0.02f, 0)) is { } floor)
        {
            float most = MathF.Max(2, velocity.Length() * 2) * dt;
            delta.Y = Math.Clamp(floor.Height - here.Y, -most, most);
        }
        if (self.GetComponent<Rigidbody3D>() is { } pushed) { pushed.Velocity = dt > 0 ? delta / dt : Vector3.Zero; return; }
        if (delta != Vector3.Zero) Space3D.MoveBy(scene, self, delta);
    }

    private static void Face(Scene scene, GameObject self, Vector3 direction, float dt)
    {
        if (scene.Dimension != SceneDimension.ThreeD)
        {
            if (MathF.Abs(direction.X) > 0.05f && self.GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = direction.X < 0;
            return;
        }
        if (self.Transform is not { } t || Space3D.LookRotation(scene, self, direction) is not { } wanted) return;
        float most = 600 * dt;
        t.Rotation = t.Rotation with { Y = t.Rotation.Y + Math.Clamp(MathF.IEEERemainder(wanted.Y - t.Rotation.Y, 360), -most, most) };
    }

    // ------------------------------------------------------------------------------------------------- games seen from the side

    /// <summary>True when gravity pulls this object down in a 2D game: there it can only walk left and right.</summary>
    internal static bool IsSideView(GameServices game, GameObject o) =>
        o.GetComponent<Rigidbody2D>() is { BodyType: BodyType2D.Dynamic } body && body.GravityScale != 0 && game.Physics2D?.Gravity is { } g && g != Vector2.Zero;

    private void WalkSideways(GameServices game, Vector3 here, Vector3 to, float dt)
    {
        var body = GameObject!.GetComponent<Rigidbody2D>()!;
        if (!_saidSideView)
        {
            _saidSideView = true;
            Log.Warn("gameplay", $"'{GameObject.Name}' is pulled down by gravity, so it only walks left and right, without looking for a way. Ways around walls work in 2D games seen from above: set the Gravity Scale of its Rigidbody2D to 0.");
        }
        float d = to.X - here.X, reach = _aim == Aim.Somebody ? MathF.Max(_distance, 0.05f) : 0.05f;
        bool there = MathF.Abs(d) <= (_there ? reach + 0.2f : reach);
        bool arrived = there && !_there;
        _there = there;
        body.Velocity = body.Velocity with { X = there ? 0 : Math.Clamp(d / dt, -_speed, _speed) };
        if (!there && FaceDirection && GameObject.GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = d < 0;
        if (!arrived) return;
        if (_aim == Aim.Place) Begin();
        Arrived?.Invoke();
    }

    // ------------------------------------------------------------------------------------------------- sizes

    private static Vector3 Between(bool flat, Vector3 a, Vector3 b) => flat ? new(b.X - a.X, b.Y - a.Y, 0) : new(b.X - a.X, 0, b.Z - a.Z);
    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>Where an object stands: the middle of its lower side in 3D, its middle in 2D.</summary>
    public static Vector3 FeetOf(Scene scene, GameObject o)
    {
        var at = scene.GetWorldMatrix(o).Translation;
        return scene.Dimension != SceneDimension.ThreeD ? at with { Z = 0 } : at with { Y = Measure(scene, o).Bottom };
    }

    /// <summary>The room it needs, from its own settings and its colliders.</summary>
    public WalkerSize SizeOf(Scene scene, GameObject o)
    {
        var (radius, bottom, top) = Measure(scene, o);
        if (Radius > 0) radius = Radius;
        // Rounded, so that a character that grows a tiny bit doesn't need another map.
        return new(MathF.Round(Math.Clamp(radius, 0.05f, 50), 2), MathF.Round(Height > 0 ? Height : MathF.Max(0.1f, top - bottom), 2), StepHeight, MaxSlope);
    }

    private static (float Radius, float Bottom, float Top) Measure(Scene scene, GameObject o)
    {
        var world = scene.GetWorldMatrix(o);
        var at = world.Translation;
        var scale = new Vector3(new Vector3(world.M11, world.M12, world.M13).Length(), new Vector3(world.M21, world.M22, world.M23).Length(), new Vector3(world.M31, world.M32, world.M33).Length());
        float radius = 0, bottom = float.MaxValue, top = float.MinValue;
        foreach (var c in o.Components)
        {
            if (c is Collider2D { IsTrigger: false } flat && PhysicsGeometry2D.TryGetShape(flat, new(scale.X, scale.Y), out ColliderShape2D shape, out _))
                radius = MathF.Max(radius, MathF.Max(MathF.Abs(shape.Offset.X) + shape.Half.X, MathF.Abs(shape.Offset.Y) + shape.Half.Y));
            if (c is not Collider3D { IsTrigger: false } solid) continue;
            Vector3 half = solid switch
            {
                BoxCollider3D b => Vector3.Abs(b.Size) * scale / 2,
                CapsuleCollider3D p => new(p.Radius * MathF.Max(scale.X, scale.Z), MathF.Max(p.Height * scale.Y / 2, p.Radius * MathF.Max(scale.X, scale.Z)), p.Radius * MathF.Max(scale.X, scale.Z)),
                SphereCollider3D s => new(s.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z))),
                _ => new(0.5f),
            }, middle = solid.Center * scale;
            radius = MathF.Max(radius, MathF.Max(MathF.Abs(middle.X) + half.X, MathF.Abs(middle.Z) + half.Z));
            (bottom, top) = (MathF.Min(bottom, at.Y + middle.Y - half.Y), MathF.Max(top, at.Y + middle.Y + half.Y));
        }
        if (radius > 0) return top > bottom ? (radius, bottom, top) : (radius, at.Y, at.Y + 1);
        // No collider. The shapes made here have their middle in the object's position, imported characters their feet.
        if (o.GetComponent<MeshRenderer>() is { Model.IsEmpty: true }) return (MathF.Max(scale.X, scale.Z) / 2, at.Y - scale.Y / 2, at.Y + scale.Y / 2);
        return (0.35f, at.Y, at.Y + 1.7f);
    }
}
