using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics3D;
using Tessera.SceneManagement;
using static Tessera.VisualScripting.BlockCategories;
using Camera = Tessera.EntityComponentSystem.Camera;

namespace Tessera.VisualScripting;

/// <summary>Blocks for the camera the game is seen through (the first active primary one), usable from any object.</summary>
internal static class BuiltInCameraBlocks
{
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Vec(string name, string d = "0, 0") => new(name, BlockType.Vector, BlockValue.Text(d));

    private static Camera? Find(BlockContext c)
    {
        var camera = CameraMath.FindMainCamera(c.Scene);
        if (camera is null) c.WarnOnce("camera", "There is no camera in the scene.");
        return camera;
    }

    /// <summary>How big the picture was when a block first changed it, so 100 % is always the same.</summary>
    private sealed class StartSizes : SceneManagement.ISceneService { public readonly Dictionary<string, float> ById = new(StringComparer.Ordinal); }

    private static float StartSize(BlockContext c, Camera camera)
    {
        float now = camera.Projection == CameraProjection.Perspective ? camera.FieldOfView : camera.OrthographicSize;
        if (c.Game is not { } game) return now;
        if (game.Get<StartSizes>() is not { } sizes) game.Register(sizes = new StartSizes());
        return sizes.ById.TryGetValue(camera.Id, out var size) ? size : sizes.ById[camera.Id] = now;
    }

    /// <summary>The camera must show depth for this block.</summary>
    private static Camera? Find3D(BlockContext c)
    {
        if (Find(c) is not { } camera) return null;
        if (camera.Projection == CameraProjection.Perspective) return camera;
        c.WarnOnce("camera-3d", "This block needs a camera with Projection \"Perspective\".");
        return null;
    }

    private static float Zoomed(float degrees, double times) => (float)(Math.Atan(Math.Tan(degrees * Math.PI / 360) / times) * 360 / Math.PI);

    private static void StopFollowing(GameObject camera)
    {
        if (camera.GetComponent<CameraFollow2D>() is { } flat) flat.Target = EntityRef.None;
        if (camera.GetComponent<CameraFollow3D>() is { } deep) deep.Target = EntityRef.None;
        if (camera.GetComponent<FirstPersonCamera>() is { } eyes) eyes.LookThrough(null);
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("camera.shake", BlockCategories.Camera, BlockShape.Stack, "shake the camera by {strength} for {seconds} seconds")
        { Inputs = [Num("strength", 0.3), Num("seconds", 0.3)], Code = "Camera.Shake({strength}, {seconds});", Description = "Shakes the picture, getting weaker until the time is over. 0.1 is a light bump, 1 is an earthquake.",
          Execute = (c, a) => Find(c)?.Shake((float)a[0].AsNumber(), (float)a[1].AsNumber()) };
        yield return new("camera.setZoom", BlockCategories.Camera, BlockShape.Stack, "set camera zoom to {percent} %")
        { Inputs = [Num("percent", 100)], Code = "Camera.Zoom = {percent} / 100;", Description = "100 is the view of the scene, 200 is twice as close, 50 shows twice as much.",
          Execute = (c, a) =>
          {
              if (Find(c) is not { } cam) return;
              var times = Math.Clamp(a[0].AsNumber(), 1, 10_000) / 100;
              if (cam.Projection == CameraProjection.Perspective) cam.FieldOfView = Math.Clamp(Zoomed(StartSize(c, cam), times), 1, 179);
              else cam.OrthographicSize = StartSize(c, cam) / (float)times;
          } };
        yield return new("camera.zoom", BlockCategories.Camera, BlockShape.Reporter, "camera zoom %")
        { ReturnType = BlockType.Number, Code = "Camera.Zoom * 100", Description = "100 is the view of the scene.",
          Evaluate = (c, _) => BlockValue.Number(Find(c) is not { } cam ? 100
              : cam.Projection == CameraProjection.Perspective ? Math.Round(Math.Tan(StartSize(c, cam) * Math.PI / 360) / Math.Tan(cam.FieldOfView * Math.PI / 360) * 100, 2)
              : Math.Round(StartSize(c, cam) * 100 / MathF.Max(cam.OrthographicSize, 0.01f), 3)) };
        yield return new("camera.follow", BlockCategories.Camera, BlockShape.Stack, "make the camera follow {object}")
        { Inputs = [new BlockInput("object", BlockType.Object, BlockValue.Text("Player"))], Code = "CameraFollow.Target = Find({object});", Description = "The camera moves along with this object from now on. In 3D it keeps its distance and the way it looks.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner || c.Resolve(a[0]) is not { } target) return;
              if (c.Is3D && owner.GetComponent<CameraFollow2D>() is null)
              {
                  StopFollowing(owner);
                  var distance = Vector3.Distance(c.Scene.GetWorldMatrix(owner).Translation, c.Scene.GetWorldMatrix(target).Translation);
                  var offset = Space3D.Direction(c.Scene, owner, Vector3.UnitZ) * MathF.Max(1, distance); // the object comes to the middle of the picture
                  (owner.GetComponent<CameraFollow3D>() ?? owner.AddComponent(new CameraFollow3D { Offset = offset, LookAtTarget = false })).Target = new EntityRef(target.Id);
                  return;
              }
              (owner.GetComponent<CameraFollow2D>() ?? owner.AddComponent(new CameraFollow2D())).Target = new EntityRef(target.Id);
          } };
        yield return new("camera.goTo", BlockCategories.Camera, BlockShape.Stack, "move the camera to {position}")
        { Inputs = [Vec("position")], Code = "Camera.GoTo({position});", Description = "Puts the middle of the picture at this place. The camera stops following an object.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner) return;
              StopFollowing(owner);
              var at = BuiltInVectorBlocks.In(c, a[0]);
              if (!c.Is3D) at.Z = c.Scene.GetWorldMatrix(owner).M43;
              Space3D.MoveTo(c.Scene, owner, at);
          } };
        yield return new("camera.followFrom", BlockCategories.Camera, BlockShape.Stack, "make the camera follow {object} from {offset}")
        { Inputs = [new BlockInput("object", BlockType.Object, BlockValue.Text("Player")), Vec("offset", "0, 5, 9")], Code = "CameraFollow3D.Follow(Find({object}), {offset});",
          Description = "For 3D: the camera stays this far from the object and looks at it. 0, 5, 9 is five above and nine behind.",
          Execute = (c, a) =>
          {
              if (Find3D(c)?.GameObject is not { } owner || c.Resolve(a[0]) is not { } target) return;
              StopFollowing(owner);
              var follow = owner.GetComponent<CameraFollow3D>() ?? owner.AddComponent(new CameraFollow3D());
              (follow.Target, follow.Offset, follow.LookAtTarget) = (new EntityRef(target.Id), BuiltInVectorBlocks.In(c, a[1]), true);
          } };
        yield return new("camera.firstPerson", BlockCategories.Camera, BlockShape.Stack, "look through the eyes of {object} at height {height}")
        { Inputs = [new BlockInput("object", BlockType.Object, BlockValue.Text("Player")), Num("height", 1.6)], Code = "FirstPersonCamera.LookThrough(Find({object}), {height});",
          Description = "For 3D: a first-person game. The mouse or the right stick looks around, and the object turns along and isn't drawn. The height is counted from its feet. Escape lets go of the mouse, a click takes it again.",
          Execute = (c, a) =>
          {
              if (Find3D(c)?.GameObject is not { } owner || c.Resolve(a[0]) is not { } target) return;
              StopFollowing(owner);
              var eyes = owner.GetComponent<FirstPersonCamera>() ?? owner.AddComponent(new FirstPersonCamera());
              if (double.IsFinite(a[1].AsNumber())) eyes.EyeHeight = (float)a[1].AsNumber();
              eyes.LookThrough(target);
          } };
        yield return new("camera.lookAt", BlockCategories.Camera, BlockShape.Stack, "make the camera look at {target}")
        { Inputs = [Vec("target", "0, 0, 0")], Code = "Camera.LookAt({target});", Description = "For 3D: turns the camera to a place or an object, once. Use it every frame to keep looking.",
          Execute = (c, a) =>
          {
              if (Find3D(c)?.GameObject is not { Transform: { } t } owner) return;
              if (owner.GetComponent<CameraFollow3D>() is { } follow) follow.LookAtTarget = false;
              if (Space3D.LookRotation(c.Scene, owner, BuiltInVectorBlocks.In(c, a[0]) - c.Scene.GetWorldMatrix(owner).Translation) is { } r) t.Rotation = r;
          } };
        yield return new("camera.setRotation", BlockCategories.Camera, BlockShape.Stack, "set camera rotation to {rotation}")
        { Inputs = [Vec("rotation", "-20, 0, 0")], Code = "Camera.Rotation = {rotation};", Description = "Degrees around x (up and down), y (left and right) and z (tilt).",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { Transform: { } t } owner) return;
              if (owner.GetComponent<CameraFollow3D>() is { } follow) follow.LookAtTarget = false;
              t.Rotation = BuiltInVectorBlocks.In(c, a[0]);
          } };
        yield return new("camera.rotation", BlockCategories.Camera, BlockShape.Reporter, "camera rotation")
        { ReturnType = BlockType.Vector, Code = "Camera.Rotation", Description = "Degrees around x (up and down), y (left and right) and z (tilt).",
          Evaluate = (c, _) => BlockValue.Vector(Find(c)?.GameObject?.Transform?.Rotation ?? Vector3.Zero) };
        yield return new("camera.setFieldOfView", BlockCategories.Camera, BlockShape.Stack, "set field of view to {degrees} degrees")
        { Inputs = [Num("degrees", 60)], Code = "Camera.FieldOfView = {degrees};", Description = "For 3D: how wide the camera sees. 60 is normal, 30 looks like a telescope, 100 is very wide.",
          Execute = (c, a) => { if (Find3D(c) is { } cam) cam.FieldOfView = (float)Math.Clamp(a[0].AsNumber(), 1, 179); } };
        yield return new("camera.fieldOfView", BlockCategories.Camera, BlockShape.Reporter, "field of view")
        { ReturnType = BlockType.Number, Code = "Camera.FieldOfView", Description = "For 3D: how wide the camera sees, in degrees.", Evaluate = (c, _) => BlockValue.Number(Find3D(c)?.FieldOfView ?? 0) };
        yield return new("camera.current", BlockCategories.Camera, BlockShape.Reporter, "the camera")
        { ReturnType = BlockType.Object, Code = "Camera.Main", Description = "The camera the game is seen through, as an object. Use it with blocks that take an object.", Evaluate = (c, _) => BlockValue.Object(Find(c)?.GameObject) };
        yield return new("camera.use", BlockCategories.Camera, BlockShape.Stack, "look through camera {object}")
        { Inputs = [new BlockInput("object", BlockType.Object, BlockValue.Text("Second Camera"))], Code = "Camera.Main = Find({object});", Description = "Shows the game through another camera of the scene, and switches it on if needed.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } o) return;
              if (o.GetComponent<Camera>() is not { } wanted) { c.WarnOnce("not-a-camera:" + o.Id, $"'{o.Name}' has no Camera, so the game can't be seen through it."); return; }
              foreach (var other in c.Scene.Objects) if (other.GetComponent<Camera>() is { } cam) cam.Primary = cam == wanted;
              o.Active = true;
          } };
        yield return new("camera.setLimits", BlockCategories.Camera, BlockShape.Stack, "keep the camera between {from} and {to}")
        { Inputs = [Vec("from", "-20, -10"), Vec("to", "20, 10")], Code = "CameraFollow.SetBounds({from}, {to});", Description = "A camera that follows an object never shows anything outside of these two corners.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner) return;
              if (c.Is3D) { c.WarnOnce("camera-limits", "Camera limits only work in 2D scenes."); return; }
              if (owner.GetComponent<CameraFollow2D>() is not { } follow) { c.WarnOnce("camera-limits", "The camera doesn't follow anything yet. Use \"make the camera follow\" first."); return; }
              var (p, q) = (BuiltInVectorBlocks.In(c, a[0]), BuiltInVectorBlocks.In(c, a[1]));
              (follow.BoundsMin, follow.BoundsMax, follow.UseBounds) = (new(MathF.Min(p.X, q.X), MathF.Min(p.Y, q.Y)), new(MathF.Max(p.X, q.X), MathF.Max(p.Y, q.Y)), true);
          } };
        yield return new("camera.position", BlockCategories.Camera, BlockShape.Reporter, "camera position")
        { ReturnType = BlockType.Vector, Code = "Camera.Position", Description = "The middle of the picture in 2D, or where the camera stands in 3D, as a vector.",
          Evaluate = (c, _) => Find(c)?.GameObject is { } o && c.Scene.GetWorldMatrix(o).Translation is var p ? BlockValue.Vector(c.Is3D ? p : p with { Z = 0 }) : BlockValue.Vector(0, 0) };
        yield return new("camera.size", BlockCategories.Camera, BlockShape.Reporter, "{side} of the camera view")
        { Inputs = [new BlockInput("side", BlockType.Text, BlockValue.Text("width"), InputKind.Dropdown, ["width", "height"])], ReturnType = BlockType.Number, Code = "Camera.{side}",
          Description = "How much of the world is in view in 2D. Use it to add things just outside the picture.",
          Evaluate = (c, a) =>
          {
              if (Find(c) is { Projection: CameraProjection.Perspective }) { c.WarnOnce("camera-size", "A 3D camera sees more the farther away it is, so its view has no size. Use \"field of view\"."); return BlockValue.Zero; }
              var height = (Find(c)?.OrthographicSize ?? 5) * 2;
              var screen = c.Game?.ScreenSize ?? new Vector2(16, 9);
              return BlockValue.Number(Math.Round(a[0].AsText().Equals("height", StringComparison.OrdinalIgnoreCase) || screen.Y <= 0 ? height : height * screen.X / screen.Y, 4));
          } };
    }
}
