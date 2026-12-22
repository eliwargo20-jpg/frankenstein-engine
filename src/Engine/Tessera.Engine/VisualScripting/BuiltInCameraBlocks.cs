using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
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
        if (c.Game is not { } game) return camera.OrthographicSize;
        if (game.Get<StartSizes>() is not { } sizes) game.Register(sizes = new StartSizes());
        return sizes.ById.TryGetValue(camera.Id, out var size) ? size : sizes.ById[camera.Id] = camera.OrthographicSize;
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("camera.shake", BlockCategories.Camera, BlockShape.Stack, "shake the camera by {strength} for {seconds} seconds")
        { Inputs = [Num("strength", 0.3), Num("seconds", 0.3)], Code = "Camera.Shake({strength}, {seconds});", Description = "Shakes the picture, getting weaker until the time is over. 0.1 is a light bump, 1 is an earthquake.",
          Execute = (c, a) => Find(c)?.Shake((float)a[0].AsNumber(), (float)a[1].AsNumber()) };
        yield return new("camera.setZoom", BlockCategories.Camera, BlockShape.Stack, "set camera zoom to {percent} %")
        { Inputs = [Num("percent", 100)], Code = "Camera.Zoom = {percent} / 100;", Description = "100 is the view of the scene, 200 is twice as close, 50 shows twice as much. For cameras of 2D games.",
          Execute = (c, a) => { if (Find(c) is { } cam) cam.OrthographicSize = StartSize(c, cam) * 100 / (float)Math.Clamp(a[0].AsNumber(), 1, 10_000); } };
        yield return new("camera.zoom", BlockCategories.Camera, BlockShape.Reporter, "camera zoom %")
        { ReturnType = BlockType.Number, Code = "Camera.Zoom * 100", Description = "100 is the view of the scene.",
          Evaluate = (c, _) => BlockValue.Number(Find(c) is { } cam ? Math.Round(StartSize(c, cam) * 100 / MathF.Max(cam.OrthographicSize, 0.01f), 3) : 100) };
        yield return new("camera.follow", BlockCategories.Camera, BlockShape.Stack, "make the camera follow {object}")
        { Inputs = [new BlockInput("object", BlockType.Object, BlockValue.Text("Player"))], Code = "CameraFollow.Target = Find({object});", Description = "The camera moves along with this object from now on.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner || c.Resolve(a[0]) is not { } target) return;
              (owner.GetComponent<CameraFollow2D>() ?? owner.AddComponent(new CameraFollow2D())).Target = new EntityRef(target.Id);
          } };
        yield return new("camera.goTo", BlockCategories.Camera, BlockShape.Stack, "move the camera to {position}")
        { Inputs = [Vec("position")], Code = "Camera.GoTo({position});", Description = "Puts the middle of the picture at this place. The camera stops following an object.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner) return;
              if (owner.GetComponent<CameraFollow2D>() is { } follow) follow.Target = EntityRef.None;
              var at = BuiltInVectorBlocks.In(c, a[0]);
              var now = c.WorldPositionOf(owner);
              if (owner.Transform is { } t) t.Position += new Vector3(at.X - now.X, at.Y - now.Y, 0);
          } };
        yield return new("camera.setLimits", BlockCategories.Camera, BlockShape.Stack, "keep the camera between {from} and {to}")
        { Inputs = [Vec("from", "-20, -10"), Vec("to", "20, 10")], Code = "CameraFollow.SetBounds({from}, {to});", Description = "A camera that follows an object never shows anything outside of these two corners.",
          Execute = (c, a) =>
          {
              if (Find(c)?.GameObject is not { } owner) return;
              if (owner.GetComponent<CameraFollow2D>() is not { } follow) { c.WarnOnce("camera-limits", "The camera doesn't follow anything yet. Use \"make the camera follow\" first."); return; }
              var (p, q) = (BuiltInVectorBlocks.In(c, a[0]), BuiltInVectorBlocks.In(c, a[1]));
              (follow.BoundsMin, follow.BoundsMax, follow.UseBounds) = (new(MathF.Min(p.X, q.X), MathF.Min(p.Y, q.Y)), new(MathF.Max(p.X, q.X), MathF.Max(p.Y, q.Y)), true);
          } };
        yield return new("camera.position", BlockCategories.Camera, BlockShape.Reporter, "camera position")
        { ReturnType = BlockType.Vector, Code = "Camera.Position", Description = "The middle of the picture, as a vector.",
          Evaluate = (c, _) => Find(c)?.GameObject is { } o && c.WorldPositionOf(o) is var p ? BlockValue.Vector(p.X, p.Y) : BlockValue.Vector(0, 0) };
        yield return new("camera.size", BlockCategories.Camera, BlockShape.Reporter, "{side} of the camera view")
        { Inputs = [new BlockInput("side", BlockType.Text, BlockValue.Text("width"), InputKind.Dropdown, ["width", "height"])], ReturnType = BlockType.Number, Code = "Camera.{side}",
          Description = "How much of the world is in view. Use it to add things just outside the picture.",
          Evaluate = (c, a) =>
          {
              var height = (Find(c)?.OrthographicSize ?? 5) * 2;
              var screen = c.Game?.ScreenSize ?? new Vector2(16, 9);
              return BlockValue.Number(Math.Round(a[0].AsText().Equals("height", StringComparison.OrdinalIgnoreCase) || screen.Y <= 0 ? height : height * screen.X / screen.Y, 4));
          } };
    }
}
