using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Physics2D;

/// <summary>
/// Draws 2D collider outlines as debug lines into a <see cref="RenderQueue2D"/>. Used by the runtime's physics overlay
/// (F2 / <c>--debug-physics</c>) and the editor's scene view. Works without a physics world (editor), reading the
/// colliders straight from the scene with the same shape math as the simulation.
/// </summary>
/// <remarks>
/// Colors: static green, dynamic cyan, kinematic orange, triggers yellow (any body type), joints pink. When a
/// <see cref="PhysicsWorld2D"/> is passed, active contacts are also drawn as short red normal lines.
/// </remarks>
public static class PhysicsDebugDraw
{
    /// <summary>Outline color of static colliders (no Rigidbody2D, BodyType Static, tilemap boxes).</summary>
    public static readonly Color StaticColor = new(0.25f, 0.95f, 0.35f);
    /// <summary>Outline color of dynamic bodies.</summary>
    public static readonly Color DynamicColor = new(0.2f, 0.9f, 1f);
    /// <summary>Outline color of kinematic bodies.</summary>
    public static readonly Color KinematicColor = new(1f, 0.6f, 0.1f);
    /// <summary>Outline color of triggers.</summary>
    public static readonly Color TriggerColor = new(1f, 0.92f, 0.2f);
    /// <summary>Color of joints (anchors and what they connect to).</summary>
    public static readonly Color JointColor = new(1f, 0.45f, 1f);
    /// <summary>Color of contact normals.</summary>
    public static readonly Color ContactColor = new(1f, 0.2f, 0.2f);

    /// <summary>Number of segments used to outline circles.</summary>
    public const int CircleSegments = 16;

    [ThreadStatic] private static List<StaticCollider2D>? t_providerBuffer;

    /// <summary>Adds outlines of every active collider (and static-provider box) in <paramref name="scene"/> to <paramref name="queue"/>.</summary>
    /// <param name="scene">Scene to draw.</param>
    /// <param name="queue">Queue receiving the lines (call after <see cref="RenderQueue2D.Build"/>).</param>
    /// <param name="world">Optional physics world; when it is a <see cref="PhysicsWorld2D"/>, contact normals are drawn too.</param>
    /// <param name="lineWidth">Line width in world units.</param>
    public static void AddColliders(Scene scene, RenderQueue2D queue, IPhysicsWorld2D? world = null, float lineWidth = 0.04f)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(queue);
        var providers = t_providerBuffer ??= new List<StaticCollider2D>(256);
        var objects = scene.Objects;
        for (int i = 0; i < objects.Count; i++)
            if (objects[i].Active && scene.IsActiveInHierarchy(objects[i]) && objects[i].GetComponent<Joint2D>() is not null)
                AddJoints(scene, queue, objects[i], lineWidth);
        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            if (!obj.Active) continue;
            Rigidbody2D? rb = null;
            bool hasCollider = false, hasProvider = false;
            var comps = obj.Components;
            for (int c = 0; c < comps.Count; c++)
            {
                if (comps[c] is Rigidbody2D r && rb is null) rb = r;
                else if (comps[c] is Collider2D) hasCollider = true;
                if (comps[c] is IStaticColliderProvider2D) hasProvider = true;
            }
            if (!hasCollider && !hasProvider) continue;
            if (!scene.IsActiveInHierarchy(obj)) continue;

            if (hasCollider)
            {
                PhysicsGeometry2D.GetFrame(scene, obj, out var pos, out var scale, out var angle);
                if (!PhysicsGeometry2D.IsFinite(pos)) continue;
                var bodyColor = rb?.BodyType switch
                {
                    BodyType2D.Dynamic => DynamicColor,
                    BodyType2D.Kinematic => KinematicColor,
                    _ => StaticColor,
                };
                for (int c = 0; c < comps.Count; c++)
                {
                    if (comps[c] is not Collider2D col) continue;
                    if (!PhysicsGeometry2D.TryGetShape(col, scale, out var isCircle, out var offset, out var half, out var radius)) continue;
                    var color = col.IsTrigger ? TriggerColor : bodyColor;
                    var center = pos + PhysicsGeometry2D.Rotate(offset, angle);
                    if (isCircle) AddCircle(queue, center, radius, color, lineWidth);
                    else AddTurnedBox(queue, center, half, angle, color, lineWidth);
                }
            }

            if (hasProvider)
            {
                for (int c = 0; c < comps.Count; c++)
                {
                    if (comps[c] is not IStaticColliderProvider2D provider) continue;
                    providers.Clear();
                    try { provider.GetStaticColliders(scene, providers); }
                    catch (Exception) { continue; } // the physics world logs provider failures
                    foreach (var sc in providers)
                    {
                        var half = Vector2.Abs(sc.Size) * 0.5f;
                        if (!PhysicsGeometry2D.IsFinite(sc.Center) || !PhysicsGeometry2D.IsFinite(half)) continue;
                        AddBox(queue, sc.Center - half, sc.Center + half, sc.IsTrigger ? TriggerColor : StaticColor, lineWidth);
                    }
                }
            }
        }

        if (world is PhysicsWorld2D pw)
            pw.ForEachContact((point, normal, trigger) =>
            {
                if (!trigger) queue.AddLine(point, point + normal * 0.35f, ContactColor, lineWidth);
            });
    }

    /// <summary>Adds the four edges of an axis-aligned box.</summary>
    public static void AddBox(RenderQueue2D queue, Vector2 min, Vector2 max, Color color, float lineWidth = 0.04f)
    {
        var a = min;
        var b = new Vector2(max.X, min.Y);
        var c = max;
        var d = new Vector2(min.X, max.Y);
        queue.AddLine(a, b, color, lineWidth);
        queue.AddLine(b, c, color, lineWidth);
        queue.AddLine(c, d, color, lineWidth);
        queue.AddLine(d, a, color, lineWidth);
    }

    /// <summary>
    /// Adds the joints on <paramref name="obj"/>: a small circle at each anchor, a line to what it is connected to (or
    /// to its world point), and for sliders the line it slides along.
    /// </summary>
    public static void AddJoints(Scene scene, RenderQueue2D queue, GameObject obj, float lineWidth = 0.04f)
    {
        var comps = obj.Components;
        for (int c = 0; c < comps.Count; c++)
        {
            if (comps[c] is not Joint2D joint) continue;
            var world = scene.GetWorldMatrix(obj);
            var anchor = Vector2.Transform(joint.Anchor, world);
            if (!PhysicsGeometry2D.IsFinite(anchor)) continue;
            var color = joint.IsBroken ? JointColor with { A = 0.35f } : JointColor;
            float r = MathF.Max(lineWidth * 3, 0.08f);
            AddCircle(queue, anchor, r, color, lineWidth);
            var target = joint.ConnectedBody.IsEmpty ? null : scene.Find(joint.ConnectedBody.Id);
            Vector2? other = null;
            if (joint is DistanceJoint2D d)
                other = target is not null ? Vector2.Transform(d.ConnectedAnchor, scene.GetWorldMatrix(target)) : d.ConnectedAnchor;
            else if (target is not null)
                other = Vector2.Transform(Vector2.Zero, scene.GetWorldMatrix(target));
            if (other is { } o && PhysicsGeometry2D.IsFinite(o))
            {
                queue.AddLine(anchor, o, color, lineWidth);
                AddCircle(queue, o, r * 0.6f, color, lineWidth);
            }
            if (joint is SliderJoint2D s)
            {
                PhysicsGeometry2D.GetFrame(scene, obj, out _, out _, out var angle);
                var dir = PhysicsGeometry2D.Rotate(Vector2.UnitX, angle + s.Angle * (MathF.PI / 180f));
                float lo = s.UseLimits ? MathF.Min(s.LowerLimit, s.UpperLimit) : -1f;
                float hi = s.UseLimits ? MathF.Max(s.LowerLimit, s.UpperLimit) : 1f;
                if (float.IsFinite(lo) && float.IsFinite(hi)) queue.AddLine(anchor + dir * lo, anchor + dir * hi, color, lineWidth);
            }
        }
    }

    /// <summary>Adds the four edges of a box turned by <paramref name="angle"/> radians about its center.</summary>
    public static void AddTurnedBox(RenderQueue2D queue, Vector2 center, Vector2 half, float angle, Color color, float lineWidth = 0.04f)
    {
        if (angle == 0) { AddBox(queue, center - half, center + half, color, lineWidth); return; }
        Span<Vector2> c = stackalloc Vector2[4];
        PhysicsGeometry2D.Corners(center, half, angle, c);
        for (int i = 0; i < 4; i++) queue.AddLine(c[i], c[(i + 1) & 3], color, lineWidth);
    }

    /// <summary>Adds a circle outline as a <see cref="CircleSegments"/>-sided polygon.</summary>
    public static void AddCircle(RenderQueue2D queue, Vector2 center, float radius, Color color, float lineWidth = 0.04f)
    {
        var prev = center + new Vector2(radius, 0);
        for (int i = 1; i <= CircleSegments; i++)
        {
            float a = i * (MathF.PI * 2f / CircleSegments);
            var next = center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
            queue.AddLine(prev, next, color, lineWidth);
            prev = next;
        }
    }
}
