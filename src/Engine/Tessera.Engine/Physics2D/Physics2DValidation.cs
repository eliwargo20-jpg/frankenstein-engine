using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Physics2D;

/// <summary>
/// Scene-level checks for 2D physics setups that load fine but would misbehave at play time (a Rigidbody2D that can't
/// collide, a zero-sized box, nested bodies, …). Used by the project validator (CLI <c>tessera validate</c>, the
/// runtime's pre-launch validation and the editor's Problems panel). Never throws and never modifies the scene.
/// </summary>
public static class Physics2DValidation
{
    /// <summary>Colliders larger than this (in world units) or further from the origin are reported (<see cref="Physics2DIssueCodes.HugeCollider"/>).</summary>
    public const float HugeLimit = 100_000f;

    /// <summary>Upper bound on dynamic×static pair tests for the start-overlap check (keeps validation fast on huge scenes).</summary>
    private const long MaxOverlapTests = 2_000_000;

    /// <summary>
    /// Validates the physics components of <paramref name="scene"/> and appends issues to <paramref name="issues"/>.
    /// JSON paths have the form <c>objects[i].components[j].property</c>, matching the scene file's object and component
    /// order.
    /// </summary>
    /// <param name="scene">The loaded scene (object order must match the file, as produced by the scene serializer).</param>
    /// <param name="issues">Issue list to append to.</param>
    /// <param name="sceneFilePath">Project-relative scene file path used as the issues' file (e.g. "Scenes/Main.scene.json").</param>
    public static void Validate(Scene scene, IssueList issues, string sceneFilePath)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(issues);
        var objects = scene.Objects;
        var dynamicBoxes = new List<(int Obj, int Comp, Vector2 Min, Vector2 Max)>();
        var staticBoxes = new List<(Vector2 Min, Vector2 Max)>();

        for (int i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            var objPath = Serialization.JsonPaths.Object(scene, i);
            Rigidbody2D? rb = null;
            int rbIndex = -1;
            int colliderCount = 0;
            var comps = obj.Components;
            for (int j = 0; j < comps.Count; j++)
            {
                if (comps[j] is Rigidbody2D r && rb is null) { rb = r; rbIndex = j; }
                if (comps[j] is Collider2D) colliderCount++;
            }
            CheckJoints(issues, scene, sceneFilePath, i, obj, rb);
            if (rb is null && colliderCount == 0) continue;

            Matrix4x4 world;
            Vector2 pos, scale;
            float angle;
            try
            {
                world = scene.GetWorldMatrix(obj);
                PhysicsGeometry2D.GetFrame(scene, obj, out pos, out scale, out angle);
            }
            catch (Exception) { continue; } // malformed hierarchy is reported by the scene validator

            // ---- Rigidbody2D --------------------------------------------------------------------------------------
            if (rb is not null)
            {
                var rbPath = Serialization.JsonPaths.Component(scene, i, rbIndex);
                if (colliderCount == 0)
                    Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.RigidbodyWithoutCollider,
                        $"Rigidbody2D on '{obj.Name}' has no collider, so it will fall through everything and never fire collision callbacks.",
                        sceneFilePath, rbPath,
                        "Add a BoxCollider2D, CircleCollider2D, CapsuleCollider2D or PolygonCollider2D component to the same object, or remove the Rigidbody2D.");

                CheckFinite(issues, sceneFilePath, obj, rbPath + ".velocity", "velocity", rb.Velocity);
                CheckFinite(issues, sceneFilePath, obj, rbPath + ".gravityScale", "gravityScale", rb.GravityScale);
                CheckFinite(issues, sceneFilePath, obj, rbPath + ".mass", "mass", rb.Mass);
                CheckFinite(issues, sceneFilePath, obj, rbPath + ".linearDamping", "linearDamping", rb.LinearDamping);
                CheckFinite(issues, sceneFilePath, obj, rbPath + ".angularVelocity", "angularVelocity", rb.AngularVelocity);
                CheckFinite(issues, sceneFilePath, obj, rbPath + ".angularDamping", "angularDamping", rb.AngularDamping);

                if (rb.Continuous && rb.BodyType != BodyType2D.Dynamic)
                    Add(issues, IssueSeverity.Info, Physics2DIssueCodes.ContinuousHasNoEffect,
                        $"\"continuous\" is set on the {rb.BodyType} Rigidbody2D of '{obj.Name}', where it has no effect.",
                        sceneFilePath, rbPath + ".continuous", "Only Dynamic bodies use continuous collision; set it to false or change bodyType to Dynamic.");

                if (rb.BodyType != BodyType2D.Static)
                {
                    var ancestor = FindMovingAncestor(scene, obj);
                    if (ancestor is not null)
                        Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.NestedRigidbody,
                            $"Rigidbody2D on '{obj.Name}' is inside '{ancestor.Name}', which also has a {ancestor.GetComponent<Rigidbody2D>()!.BodyType} Rigidbody2D. Both would move the same transform chain.",
                            sceneFilePath, rbPath,
                            $"Move '{obj.Name}' out of '{ancestor.Name}' (make it a root object), or remove one of the Rigidbody2D components.");
                }
            }
            else if (FindMovingAncestor(scene, obj) is { } movingParent)
            {
                Add(issues, IssueSeverity.Info, Physics2DIssueCodes.ColliderUnderMovingBody,
                    $"'{obj.Name}' has a collider but no Rigidbody2D and is inside the moving body '{movingParent.Name}'. It becomes part of '{movingParent.Name}': it moves with it and collides with the world as one body.",
                    sceneFilePath, objPath,
                    $"That's fine for a body made of several shapes. To make it a hitbox or sensor instead, set isTrigger; to let it move on its own, give it a Rigidbody2D.");
            }

            bool movingBody = rb is not null && rb.BodyType == BodyType2D.Dynamic;

            // ---- Colliders --------------------------------------------------------------------------------------
            for (int j = 0; j < comps.Count; j++)
            {
                if (comps[j] is not Collider2D col) continue;
                var cPath = Serialization.JsonPaths.Component(scene, i, j);
                CheckFinite(issues, sceneFilePath, obj, cPath + ".offset", "offset", col.Offset);

                if (col is BoxCollider2D box)
                {
                    var s = box.Size;
                    if (!(s.X > 0) || !(s.Y > 0) || !float.IsFinite(s.X) || !float.IsFinite(s.Y))
                    {
                        Add(issues, IssueSeverity.Error, Physics2DIssueCodes.InvalidBoxSize,
                            $"BoxCollider2D on '{obj.Name}' has size [{Fmt(s.X)}, {Fmt(s.Y)}]; both values must be positive numbers.",
                            sceneFilePath, cPath + ".size",
                            "Set \"size\" to the box's width and height in local units, e.g. [1, 1]. Mirror objects with a negative transform scale instead.");
                        continue;
                    }
                }
                else if (col is CapsuleCollider2D capsule)
                {
                    var s = capsule.Size;
                    if (!(s.X > 0) || !(s.Y > 0) || !float.IsFinite(s.X) || !float.IsFinite(s.Y))
                    {
                        Add(issues, IssueSeverity.Error, Physics2DIssueCodes.InvalidCapsuleSize,
                            $"CapsuleCollider2D on '{obj.Name}' has size [{Fmt(s.X)}, {Fmt(s.Y)}]; both values must be positive numbers.",
                            sceneFilePath, cPath + ".size",
                            "Set \"size\" to the capsule's width and height in local units, e.g. [1, 2] for a standing character.");
                        continue;
                    }
                }
                else if (col is PolygonCollider2D polygon)
                {
                    if (!PolygonDecomposition2D.TryDecompose(polygon.Points, out _, out _, out var problem))
                    {
                        Add(issues, IssueSeverity.Error, Physics2DIssueCodes.InvalidPolygon,
                            $"PolygonCollider2D on '{obj.Name}' can't be used: {problem}",
                            sceneFilePath, cPath + ".points",
                            "List the outline's corners in order around the shape, at least 3 of them, without the edges crossing, e.g. [[-1, 0], [1, 0], [0, 1]].");
                        continue;
                    }
                }
                else if (col is CircleCollider2D circle && (!(circle.Radius > 0) || !float.IsFinite(circle.Radius)))
                {
                    // Out-of-range radius values from JSON are already reported as TS1210; this catches non-finite values.
                    if (!float.IsFinite(circle.Radius))
                        Add(issues, IssueSeverity.Error, Physics2DIssueCodes.NonFiniteValue,
                            $"CircleCollider2D on '{obj.Name}' has a non-finite radius.", sceneFilePath, cPath + ".radius",
                            "Set \"radius\" to a positive number such as 0.5.");
                    continue;
                }

                if (col.OneWay && col.IsTrigger)
                    Add(issues, IssueSeverity.Info, Physics2DIssueCodes.OneWayOnTrigger,
                        $"\"oneWay\" is set on the {col.TypeName} of '{obj.Name}', which is a trigger: triggers never block anything, so it has no effect.",
                        sceneFilePath, cPath + ".oneWay", "Turn \"isTrigger\" off to make it a platform you can jump up through, or turn \"oneWay\" off.");

                if (scale.X == 0 || scale.Y == 0)
                {
                    Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.ZeroScaleCollider,
                        $"{col.TypeName} on '{obj.Name}' is ignored by physics because the object's world scale is [{Fmt(scale.X)}, {Fmt(scale.Y)}].",
                        sceneFilePath, cPath,
                        "Give the object (and its parents) a non-zero transform scale; use a negative scale to mirror.");
                    continue;
                }

                if (!PhysicsGeometry2D.TryGetShape(col, scale, out ColliderShape2D shape, out _)) continue;
                bool isCircle = shape.Kind == ColliderKind2D.Circle;
                var half = shape.Half;
                var center = pos + PhysicsGeometry2D.Rotate(shape.Offset, angle);
                PhysicsGeometry2D.Orient(half, angle, out var alignedHalf, out var cos, out var sin, out bool turned);
                turned &= !isCircle;
                // Capsules and polygons are only roughly a box: like turned boxes, they stay out of the overlap check.
                if (shape.Kind is ColliderKind2D.Capsule or ColliderKind2D.Polygon)
                {
                    turned = true;
                    if (shape.Pieces is { } pieces) half = Vector2.Max(Vector2.Abs(pieces.Min), Vector2.Abs(pieces.Max));
                    if (cos == 1 && sin == 0) { cos = MathF.Cos(angle); sin = MathF.Sin(angle); }
                }
                if (!turned && !isCircle) half = alignedHalf;
                if (turned) half = PhysicsGeometry2D.BoundsHalf(half, cos, sin);
                if (MathF.Max(half.X, half.Y) * 2 > HugeLimit || MathF.Abs(center.X) > HugeLimit || MathF.Abs(center.Y) > HugeLimit)
                    Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.HugeCollider,
                        $"{col.TypeName} on '{obj.Name}' is very large or very far from the origin (center [{Fmt(center.X)}, {Fmt(center.Y)}], size [{Fmt(half.X * 2)}, {Fmt(half.Y * 2)}]). Float precision suffers beyond {HugeLimit} units.",
                        sceneFilePath, cPath,
                        "Keep levels within a few thousand units of the origin and split huge colliders into smaller ones.");

                // Turned boxes, capsules and polygons are left out of the "starts inside the ground" check, which compares
                // upright boxes; so are one-way platforms, which things may stand inside of on purpose.
                if (!col.IsTrigger && !turned && !col.OneWay && scene.IsActiveInHierarchy(obj))
                {
                    if (movingBody) dynamicBoxes.Add((i, j, center - half, center + half));
                    else if (rb is null || rb.BodyType == BodyType2D.Static) staticBoxes.Add((center - half, center + half));
                }
            }
        }

        // ---- Dynamic bodies that start inside static geometry -----------------------------------------------------
        if ((long)dynamicBoxes.Count * staticBoxes.Count > MaxOverlapTests) return;
        foreach (var d in dynamicBoxes)
        {
            foreach (var s in staticBoxes)
            {
                float ox = MathF.Min(d.Max.X, s.Max.X) - MathF.Max(d.Min.X, s.Min.X);
                float oy = MathF.Min(d.Max.Y, s.Max.Y) - MathF.Max(d.Min.Y, s.Min.Y);
                if (ox <= 0.01f || oy <= 0.01f) continue;
                var obj = objects[d.Obj];
                Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.StartsOverlapping,
                    $"The collider of dynamic body '{obj.Name}' starts {Fmt(MathF.Min(ox, oy))} units inside static geometry; it will be pushed out on the first physics step.",
                    sceneFilePath, Serialization.JsonPaths.Component(scene, d.Obj, d.Comp),
                    $"Move '{obj.Name}' so its collider rests on top of the ground instead of inside it.");
                break;
            }
        }
    }

    private static void CheckJoints(IssueList issues, Scene scene, string file, int index, GameObject obj, Rigidbody2D? rb)
    {
        var comps = obj.Components;
        for (int j = 0; j < comps.Count; j++)
        {
            if (comps[j] is not Joint2D joint) continue;
            var path = Serialization.JsonPaths.Component(scene, index, j);
            string what = $"The {joint.TypeName} on '{obj.Name}'";
            if (rb is null || rb.BodyType == BodyType2D.Static)
                Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.JointWithoutBody,
                    $"{what} does nothing: a joint needs a Dynamic or Kinematic Rigidbody2D on the same object.",
                    file, path, "Add a Rigidbody2D (Dynamic) and a collider to this object, or remove the joint.");
            if (!joint.ConnectedBody.IsEmpty)
            {
                var target = scene.Find(joint.ConnectedBody.Id);
                if (target is null)
                    Add(issues, IssueSeverity.Warning, Physics2DIssueCodes.JointTargetMissing,
                        $"{what} is connected to an object that isn't in this scene, so it holds nothing.",
                        file, path + ".connectedBody", "Pick another object for \"connectedBody\", or leave it empty to pin it to the world.");
                else if (ReferenceEquals(target, obj))
                    Add(issues, IssueSeverity.Error, Physics2DIssueCodes.JointToItself,
                        $"{what} is connected to '{obj.Name}' itself.",
                        file, path + ".connectedBody", "Connect it to a different object, or leave \"connectedBody\" empty to pin it to the world.");
            }
            if (rb is { BodyType: BodyType2D.Dynamic, CanRotate: false } && joint is HingeJoint2D)
                Add(issues, IssueSeverity.Info, Physics2DIssueCodes.JointBodyCannotTurn,
                    $"{what} can't swing: the Rigidbody2D on '{obj.Name}' has 'canRotate' off, so it stays at the same angle.",
                    file, path, "Turn on 'canRotate' in its Rigidbody2D to let it swing around the hinge.");
            CheckFinite(issues, file, obj, path + ".anchor", "anchor", joint.Anchor);
        }
    }

    private static GameObject? FindMovingAncestor(Scene scene, GameObject obj)
    {
        int guard = scene.Objects.Count;
        for (var p = scene.Find(obj.ParentId); p is not null && guard-- > 0; p = scene.Find(p.ParentId))
            if (p.GetComponent<Rigidbody2D>() is { BodyType: not BodyType2D.Static }) return p;
        return null;
    }

    private static void CheckFinite(IssueList issues, string file, GameObject obj, string path, string name, float value)
    {
        if (!float.IsFinite(value))
            Add(issues, IssueSeverity.Error, Physics2DIssueCodes.NonFiniteValue,
                $"\"{name}\" on '{obj.Name}' is {Fmt(value)}, which is not a finite number.", file, path,
                $"Set \"{name}\" to a regular number.");
    }

    private static void CheckFinite(IssueList issues, string file, GameObject obj, string path, string name, Vector2 value)
    {
        if (!PhysicsGeometry2D.IsFinite(value))
            Add(issues, IssueSeverity.Error, Physics2DIssueCodes.NonFiniteValue,
                $"\"{name}\" on '{obj.Name}' is [{Fmt(value.X)}, {Fmt(value.Y)}], which is not a finite vector.", file, path,
                $"Set \"{name}\" to two regular numbers, e.g. [0, 0].");
    }

    private static void Add(IssueList issues, IssueSeverity severity, string code, string message, string file, string path, string hint) =>
        issues.Add(new ValidationIssue(severity, code, message, file, path, hint));

    private static string Fmt(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}
