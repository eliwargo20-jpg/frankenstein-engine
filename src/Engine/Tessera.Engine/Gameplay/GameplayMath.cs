using System.Numerics;
using Tessera.Animation;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Gameplay;

/// <summary>
/// Allocation-free math and scene helpers shared by the gameplay components (movement smoothing, world-space positions
/// of parented objects, animation lookup). Public so scripts and custom components can reuse the same behaviour.
/// </summary>
public static class GameplayMath
{
    /// <summary>Moves <paramref name="current"/> towards <paramref name="target"/> by at most <paramref name="maxDelta"/> (never overshoots).</summary>
    public static float MoveTowards(float current, float target, float maxDelta)
    {
        if (!float.IsFinite(current)) return target;
        if (maxDelta <= 0 || !float.IsFinite(maxDelta)) return float.IsPositiveInfinity(maxDelta) ? target : current;
        var diff = target - current;
        return MathF.Abs(diff) <= maxDelta ? target : current + MathF.Sign(diff) * maxDelta;
    }

    /// <summary>Moves a vector towards <paramref name="target"/> by at most <paramref name="maxDelta"/> units (straight line, never overshoots).</summary>
    public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDelta)
    {
        if (!IsFinite(current)) return target;
        if (maxDelta <= 0 || !float.IsFinite(maxDelta)) return float.IsPositiveInfinity(maxDelta) ? target : current;
        var diff = target - current;
        var dist = diff.Length();
        return dist <= maxDelta || dist == 0 ? target : current + diff / dist * maxDelta;
    }

    /// <summary>
    /// Critically damped spring towards <paramref name="target"/> (the classic "SmoothDamp" from Game Programming Gems 4).
    /// <paramref name="smoothTime"/> is roughly the time to reach the target; <paramref name="velocity"/> is state the caller
    /// keeps between calls. Never overshoots. <paramref name="smoothTime"/> &lt;= 0 snaps.
    /// </summary>
    public static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float deltaTime)
    {
        if (!float.IsFinite(current) || !float.IsFinite(velocity)) { velocity = 0; return target; }
        if (smoothTime <= 0 || !float.IsFinite(smoothTime)) { velocity = 0; return target; }
        if (deltaTime <= 0 || !float.IsFinite(deltaTime)) return current;
        smoothTime = MathF.Max(0.0001f, smoothTime);
        var omega = 2f / smoothTime;
        var x = omega * deltaTime;
        var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        var change = current - target;
        var temp = (velocity + omega * change) * deltaTime;
        velocity = (velocity - omega * temp) * exp;
        var output = target + (change + temp) * exp;
        // Prevent overshooting.
        if (target - current > 0 == output > target)
        {
            output = target;
            velocity = 0;
        }
        return output;
    }

    /// <summary>Per-axis <see cref="SmoothDamp(float, float, ref float, float, float)"/> for 2D vectors.</summary>
    public static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float deltaTime)
    {
        float vx = velocity.X, vy = velocity.Y;
        var x = SmoothDamp(current.X, target.X, ref vx, smoothTime, deltaTime);
        var y = SmoothDamp(current.Y, target.Y, ref vy, smoothTime, deltaTime);
        velocity = new Vector2(vx, vy);
        return new Vector2(x, y);
    }

    /// <summary>True when both components are finite numbers.</summary>
    public static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    /// <summary>World-space position of an object (translation of its world matrix).</summary>
    public static Vector3 GetWorldPosition(GameObject obj)
    {
        if (obj.Scene is null) return obj.Transform?.Position ?? Vector3.Zero;
        var m = obj.Scene.GetWorldMatrix(obj);
        return new Vector3(m.M41, m.M42, m.M43);
    }

    /// <summary>World-space x/y position of an object.</summary>
    public static Vector2 GetWorldPosition2D(GameObject obj)
    {
        var p = GetWorldPosition(obj);
        return new Vector2(p.X, p.Y);
    }

    /// <summary>
    /// Moves an object so its world-space x/y equals <paramref name="worldXY"/>, keeping its world z. Works for parented
    /// objects (the local position is computed through the inverse of the parent's world matrix). Non-finite input is ignored.
    /// </summary>
    public static void SetWorldPosition2D(GameObject obj, Vector2 worldXY)
    {
        var t = obj.Transform;
        if (t is null || !IsFinite(worldXY)) return;
        var scene = obj.Scene;
        var parent = scene?.Find(obj.ParentId);
        if (scene is null || parent is null)
        {
            t.Position = new Vector3(worldXY.X, worldXY.Y, t.Position.Z);
            return;
        }
        var parentWorld = scene.GetWorldMatrix(parent);
        if (!Matrix4x4.Invert(parentWorld, out var inv)) return; // degenerate parent scale (0): cannot place the child
        var current = GetWorldPosition(obj);
        var local = Vector3.Transform(new Vector3(worldXY.X, worldXY.Y, current.Z), inv);
        if (float.IsFinite(local.X) && float.IsFinite(local.Y) && float.IsFinite(local.Z)) t.Position = local;
    }

    /// <summary>
    /// Moves an object by a world-space x/y delta. Transform-based movers use this so they move in world units even under
    /// a scaled or rotated parent.
    /// </summary>
    public static void TranslateWorld2D(GameObject obj, Vector2 worldDelta)
    {
        if (worldDelta == Vector2.Zero || !IsFinite(worldDelta)) return;
        SetWorldPosition2D(obj, GetWorldPosition2D(obj) + worldDelta);
    }

    /// <summary>First component on the object that implements <see cref="IAnimationPlayer"/>, or null. Allocation-free.</summary>
    public static IAnimationPlayer? FindAnimationPlayer(GameObject? obj)
    {
        if (obj is null) return null;
        var comps = obj.Components;
        for (int i = 0; i < comps.Count; i++)
            if (comps[i] is IAnimationPlayer p) return p;
        return null;
    }

    /// <summary>First component of type <typeparamref name="T"/> (including subclasses) on the object, or null. Allocation-free.</summary>
    public static T? Find<T>(GameObject? obj) where T : class
    {
        if (obj is null) return null;
        var comps = obj.Components;
        for (int i = 0; i < comps.Count; i++)
            if (comps[i] is T t) return t;
        return null;
    }

    /// <summary>
    /// Plays the first non-empty clip of <paramref name="preferred"/>, <paramref name="fallback1"/>, <paramref name="fallback2"/>
    /// on <paramref name="player"/>, unless that clip is already <paramref name="lastRequested"/>. Returns the clip id now
    /// requested (unchanged when every reference is empty, so an animator driven by something else is left alone).
    /// </summary>
    public static string? PlayClip(IAnimationPlayer? player, string? lastRequested, AssetRef preferred, AssetRef fallback1 = default, AssetRef fallback2 = default)
    {
        if (player is null) return lastRequested;
        var id = !preferred.IsEmpty ? preferred.Id : !fallback1.IsEmpty ? fallback1.Id : !fallback2.IsEmpty ? fallback2.Id : null;
        if (id is null) return lastRequested;
        if (id == lastRequested && player.CurrentClipId == id) return id;
        player.Play(id);
        return id;
    }

    /// <summary>Aspect ratio (width / height) of the game window, or 16:9 when unknown.</summary>
    public static float ScreenAspect(GameServices? game)
    {
        var s = game?.ScreenSize ?? Vector2.Zero;
        var a = s.Y > 0 ? s.X / s.Y : 0;
        return a > 0 && float.IsFinite(a) ? a : 16f / 9f;
    }
}
