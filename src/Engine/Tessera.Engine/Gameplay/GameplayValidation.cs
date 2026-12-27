using System.Numerics;
using Tessera.Animation;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Gameplay;

/// <summary>
/// Stable validation codes of the gameplay components (range TS1701-TS1749). Codes never change meaning; new checks get
/// new codes. All gameplay checks are warnings: the game still runs, but the component will not behave as intended.
/// </summary>
public static class GameplayIssueCodes
{
    /// <summary>warning: PlatformerController2D without a Rigidbody2D on the same object (it cannot move).</summary>
    public const string PlatformerMissingRigidbody = "TS1701";
    /// <summary>warning: PlatformerController2D without a BoxCollider2D/CircleCollider2D (falls through the ground, never grounded).</summary>
    public const string PlatformerMissingCollider = "TS1702";
    /// <summary>warning: PlatformerController2D's Rigidbody2D is not Dynamic (no gravity, no landing).</summary>
    public const string PlatformerBodyNotDynamic = "TS1703";
    /// <summary>warning: TopDownController2D with a Dynamic Rigidbody2D whose gravityScale is not 0 (character slides down).</summary>
    public const string TopDownGravity = "TS1704";
    /// <summary>warning: CameraFollow2D has no target.</summary>
    public const string CameraFollowNoTarget = "TS1705";
    /// <summary>warning: CameraFollow2D is on an object without a Camera component.</summary>
    public const string CameraFollowNotOnCamera = "TS1706";
    /// <summary>warning: CameraFollow2D uses bounds but boundsMin is not below/left of boundsMax.</summary>
    public const string CameraFollowInvalidBounds = "TS1707";
    /// <summary>warning: CameraFollow2D targets its own object or one of its children (feedback loop).</summary>
    public const string CameraFollowTargetIsSelfOrChild = "TS1708";
    /// <summary>warning: Parallax2D's camera is not a Camera object, or the scene has no camera.</summary>
    public const string ParallaxCameraInvalid = "TS1709";
    /// <summary>warning: Parallax2D layer is a child of its camera (motion applied twice).</summary>
    public const string ParallaxUnderCamera = "TS1710";
    /// <summary>warning: MovingPlatform2D's Rigidbody2D is not Kinematic.</summary>
    public const string MovingPlatformBodyNotKinematic = "TS1711";
    /// <summary>warning: MovingPlatform2D has zero travel or zero speed, so it never moves.</summary>
    public const string MovingPlatformNoMovement = "TS1712";
    /// <summary>warning: several movement components (PlatformerController2D, TopDownController2D, MovingPlatform2D) on one object.</summary>
    public const string ConflictingMovers = "TS1713";
    /// <summary>warning: a controller has animation clips set but the object has no animation player (SpriteAnimator).</summary>
    public const string ClipsWithoutAnimationPlayer = "TS1714";
    /// <summary>warning: PathWalker with a Dynamic Rigidbody2D whose gravityScale is not 0 (it only walks left and right).</summary>
    public const string WalkerGravity = "TS1715";
    /// <summary>warning: PathWalker with a Static Rigidbody2D (it never moves).</summary>
    public const string WalkerBodyStatic = "TS1716";
}

/// <summary>
/// Scene checks for the gameplay components. Called by the project validator for every scene (and usable by the editor's
/// Problems panel on the scene being edited). Never throws; never modifies the scene.
/// </summary>
public static class GameplayValidation
{
    /// <summary>
    /// Adds warnings for gameplay components that are set up so they cannot work. Issues use
    /// <see cref="IssueList.CurrentFile"/> as the file and JSON paths of the form <c>objects[i].components[j].property</c>.
    /// </summary>
    public static void Validate(Scene scene, IssueList issues)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(issues);
        var objects = scene.Objects;
        bool? sceneHasCamera = null;

        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            var comps = o.Components;
            int movers = 0;
            Rigidbody2D? rb = null;
            bool hasCollider = false, hasAnimPlayer = false, hasCamera = false;
            for (int j = 0; j < comps.Count; j++)
            {
                switch (comps[j])
                {
                    case Rigidbody2D r: rb ??= r; break;
                    case Collider2D: hasCollider = true; break;
                    case Camera: hasCamera = true; break;
                }
                if (comps[j] is IAnimationPlayer) hasAnimPlayer = true;
                if (comps[j] is PlatformerController2D or TopDownController2D or MovingPlatform2D or Physics3D.CharacterController3D or Navigation.PathWalker) movers++;
            }

            for (int j = 0; j < comps.Count; j++)
            {
                var path = Serialization.JsonPaths.Component(scene, i, j);
                switch (comps[j])
                {
                    case PlatformerController2D pc:
                        if (rb is null)
                            issues.Warning(GameplayIssueCodes.PlatformerMissingRigidbody,
                                $"PlatformerController2D on '{o.Name}' needs a Rigidbody2D on the same object; without one the character cannot move.", path,
                                "Add { \"type\": \"Rigidbody2D\", \"bodyType\": \"Dynamic\" } to this object's components.");
                        else if (rb.BodyType != BodyType2D.Dynamic)
                            issues.Warning(GameplayIssueCodes.PlatformerBodyNotDynamic,
                                $"PlatformerController2D on '{o.Name}' needs a Dynamic Rigidbody2D, but it is {rb.BodyType}; gravity and landing will not work.", RbPath(scene, i, rb, "bodyType"),
                                "Set the Rigidbody2D's \"bodyType\" to \"Dynamic\".");
                        if (!hasCollider)
                            issues.Warning(GameplayIssueCodes.PlatformerMissingCollider,
                                $"PlatformerController2D on '{o.Name}' has no collider, so the character falls through the ground and is never grounded.", path,
                                "Add { \"type\": \"BoxCollider2D\", \"size\": [w, h] } matching the sprite's size.");
                        if (!hasAnimPlayer && (!pc.IdleClip.IsEmpty || !pc.RunClip.IsEmpty || !pc.JumpClip.IsEmpty || !pc.FallClip.IsEmpty))
                            ClipsWarning(issues, o, "PlatformerController2D", path);
                        break;

                    case TopDownController2D td:
                        if (rb is { BodyType: BodyType2D.Dynamic } && rb.GravityScale != 0)
                            issues.Warning(GameplayIssueCodes.TopDownGravity,
                                $"TopDownController2D on '{o.Name}': the Rigidbody2D has gravityScale {Num(rb.GravityScale)}, so the character slides down the screen.", RbPath(scene, i, rb, "gravityScale"),
                                "Set the Rigidbody2D's \"gravityScale\" to 0 (top-down games have no gravity).");
                        if (!hasAnimPlayer && (!td.IdleClip.IsEmpty || !td.WalkClip.IsEmpty))
                            ClipsWarning(issues, o, "TopDownController2D", path);
                        break;

                    case Navigation.PathWalker:
                        if (rb is { BodyType: BodyType2D.Dynamic } && rb.GravityScale != 0)
                            issues.Warning(GameplayIssueCodes.WalkerGravity,
                                $"PathWalker on '{o.Name}': the Rigidbody2D has gravityScale {Num(rb.GravityScale)}, so it only walks left and right, without looking for a way.", RbPath(scene, i, rb, "gravityScale"),
                                "Set the Rigidbody2D's \"gravityScale\" to 0. Finding a way works in 2D games seen from above.");
                        else if (rb is { BodyType: BodyType2D.Static })
                            issues.Warning(GameplayIssueCodes.WalkerBodyStatic,
                                $"PathWalker on '{o.Name}' can't move it, because its Rigidbody2D is Static.", RbPath(scene, i, rb, "bodyType"),
                                "Set the Rigidbody2D's \"bodyType\" to \"Dynamic\".");
                        break;

                    case CameraFollow2D cf:
                        if (!hasCamera)
                            issues.Warning(GameplayIssueCodes.CameraFollowNotOnCamera,
                                $"CameraFollow2D on '{o.Name}' is not on a camera object, so following changes nothing on screen.", path,
                                "Move the CameraFollow2D component to the object that has the Camera component.");
                        if (cf.Target.IsEmpty)
                            issues.Warning(GameplayIssueCodes.CameraFollowNoTarget,
                                $"CameraFollow2D on '{o.Name}' has no target, so the camera never moves.", path + ".target",
                                "Set \"target\" to the id of the object to follow (e.g. the player).");
                        else if (scene.Find(cf.Target.Id) is not null && scene.IsSelfOrAncestor(o.Id, cf.Target.Id!))
                            issues.Warning(GameplayIssueCodes.CameraFollowTargetIsSelfOrChild,
                                $"CameraFollow2D on '{o.Name}' follows '{scene.Find(cf.Target.Id)!.Name}', which is the camera itself or one of its children; the camera would chase itself.", path + ".target",
                                "Target an object that is not the camera or parented under it (e.g. make the player a root object).");
                        if (cf.UseBounds && (cf.BoundsMin.X > cf.BoundsMax.X || cf.BoundsMin.Y > cf.BoundsMax.Y))
                            issues.Warning(GameplayIssueCodes.CameraFollowInvalidBounds,
                                $"CameraFollow2D on '{o.Name}': boundsMin {Fmt(cf.BoundsMin)} is not below/left of boundsMax {Fmt(cf.BoundsMax)}.", path + ".boundsMin",
                                "Use the level's bottom-left corner for \"boundsMin\" and its top-right corner for \"boundsMax\".");
                        break;

                    case Parallax2D px:
                        GameObject? cam = null;
                        if (!px.Camera.IsEmpty)
                        {
                            cam = scene.Find(px.Camera.Id);
                            if (cam is not null && cam.GetComponent<Camera>() is null)
                                issues.Warning(GameplayIssueCodes.ParallaxCameraInvalid,
                                    $"Parallax2D on '{o.Name}': 'camera' points to '{cam.Name}', which has no Camera component.", path + ".camera",
                                    "Set \"camera\" to the id of a camera object, or null to use the main camera.");
                        }
                        else
                        {
                            sceneHasCamera ??= HasAnyCamera(scene);
                            if (sceneHasCamera == false)
                                issues.Warning(GameplayIssueCodes.ParallaxCameraInvalid,
                                    $"Parallax2D on '{o.Name}' uses the main camera, but the scene has no Camera.", path + ".camera",
                                    "Add an object with a Camera component.");
                            else cam = CameraMath.FindMainCamera(scene)?.GameObject;
                        }
                        if (cam is not null && cam != o && scene.IsSelfOrAncestor(cam.Id, o.Id))
                            issues.Warning(GameplayIssueCodes.ParallaxUnderCamera,
                                $"Parallax2D on '{o.Name}' is a child of its camera '{cam.Name}', so the camera's motion is applied twice.", Serialization.JsonPaths.Object(scene, i) + ".parent",
                                "Make the layer a root object (\"parent\": null); Parallax2D already moves it with the camera.");
                        break;

                    case MovingPlatform2D mp:
                        if (rb is not null && rb.BodyType != BodyType2D.Kinematic)
                            issues.Warning(GameplayIssueCodes.MovingPlatformBodyNotKinematic,
                                $"MovingPlatform2D on '{o.Name}': its Rigidbody2D is {rb.BodyType}, so physics fights the platform's movement.", RbPath(scene, i, rb, "bodyType"),
                                "Set the Rigidbody2D's \"bodyType\" to \"Kinematic\".");
                        if (mp.PathLength <= 1e-6f || !(mp.Speed > 0))
                            issues.Warning(GameplayIssueCodes.MovingPlatformNoMovement,
                                $"MovingPlatform2D on '{o.Name}' never moves (travel {Fmt(mp.Travel)}, speed {Num(mp.Speed)}).", path + (mp.PathLength <= 1e-6f ? ".travel" : ".speed"),
                                "Set \"travel\" to a non-zero offset such as [4, 0] and \"speed\" above 0.");
                        break;
                }
            }

            if (movers > 1)
                issues.Warning(GameplayIssueCodes.ConflictingMovers,
                    $"'{o.Name}' has {movers} movement components (PlatformerController2D, TopDownController2D, MovingPlatform2D, CharacterController3D, PathWalker); they overwrite each other's velocity.", Serialization.JsonPaths.Object(scene, i) + ".components",
                    "Keep only one movement component per object.");
        }
    }

    private static void ClipsWarning(IssueList issues, GameObject o, string component, string path) =>
        issues.Warning(GameplayIssueCodes.ClipsWithoutAnimationPlayer,
            $"{component} on '{o.Name}' has animation clips set, but the object has no animation player, so the clips never play.", path,
            "Add a SpriteAnimator component to the same object (it needs a SpriteRenderer too).");

    private static string RbPath(Scene scene, int objectIndex, Rigidbody2D rb, string property)
    {
        var comps = scene.Objects[objectIndex].Components;
        for (int j = 0; j < comps.Count; j++)
            if (ReferenceEquals(comps[j], rb)) return $"{Serialization.JsonPaths.Component(scene, objectIndex, j)}.{property}";
        return Serialization.JsonPaths.Object(scene, objectIndex) + ".components";
    }

    private static bool HasAnyCamera(Scene scene)
    {
        foreach (var o in scene.Objects)
            if (o.GetComponent<Camera>() is not null) return true;
        return false;
    }

    private static string Fmt(Vector2 v) => FormattableString.Invariant($"[{v.X}, {v.Y}]");

    private static string Num(float f) => f.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
