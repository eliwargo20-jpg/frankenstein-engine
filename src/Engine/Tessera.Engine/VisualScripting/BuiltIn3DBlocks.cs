using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.SceneManagement;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>
/// The rest of what a 3D game needs: rotation, size and directions as vectors, for this and other objects, pushing and asking 3D bodies,
/// rays, and adding objects at a place in 3D. Simple movement is in <see cref="BuiltInBlocksExtra"/>, the camera in <see cref="BuiltInCameraBlocks"/>.
/// </summary>
internal static class BuiltIn3DBlocks
{
    private const string Me = "me";
    private const string RotationHelp = "Degrees around x (up and down), y (left and right) and z (tilt).";

    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Vec(string name, string d = "0, 0, 0") => new(name, BlockType.Vector, BlockValue.Text(d));
    private static BlockInput Obj(string d = Me, string name = "object") => new(name, BlockType.Object, BlockValue.Text(d));
    private static BlockInput Pick(string name, params string[] options) => new(name, BlockType.Text, BlockValue.Text(options[0]), InputKind.Dropdown, options);
    private static BlockValue V(Vector3 v) => BlockValue.Vector(v);
    private static float F(BlockValue v) => (float)v.AsNumber();
    private static Vector3 In(BlockContext c, BlockValue v) => BuiltInVectorBlocks.In(c, v);
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static Rigidbody3D? BodyOf(BlockContext c, BlockValue v)
    {
        if (c.Resolve(v) is not { } o) return null;
        if (o.GetComponent<Rigidbody3D>() is { } body) return body;
        c.WarnOnce("body3d:" + o.Id, $"'{o.Name}' has no Rigidbody3D, so 3D physics blocks can't use it. Add a Rigidbody3D and a 3D collider.");
        return null;
    }

    /// <summary>The colliders of an object: friction and bounciness are theirs, also of floors and walls without a body.</summary>
    private static List<Collider3D> CollidersOf(BlockContext c, BlockValue v)
    {
        if (c.Resolve(v) is not { } o) return [];
        var found = o.Components.OfType<Collider3D>().ToList();
        if (found.Count == 0) c.WarnOnce("collider3d:" + o.Id, $"'{o.Name}' has no 3D collider, so it has no friction or bounciness. Add a Box, Sphere or Capsule Collider 3D.");
        return found;
    }

    /// <summary>Says once why something will not turn.</summary>
    private static bool CanTurn(BlockContext c, Rigidbody3D body)
    {
        if (c.Game?.Physics3D is PhysicsWorld3D) c.WarnOnce("turning", "3D things can't turn by themselves in this project. Turn on \"3D physics\" in the project settings.");
        else if (body is { BodyType: BodyType3D.Dynamic, CanRotate: false })
            c.WarnOnce("turning:" + body.GameObject!.Id, $"'{body.GameObject.Name}' may not turn yet. Use \"let bumps turn\" first, or turn on \"Can Rotate\" in its Rigidbody3D.");
        else return true;
        return false;
    }

    private static readonly string[] BodyValues = ["mass", "gravity", "slowing down", "turning drag", "friction", "bounciness"];

    private static readonly Dictionary<string, Vector3> Sides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["forward"] = -Vector3.UnitZ, ["back"] = Vector3.UnitZ, ["right"] = Vector3.UnitX, ["left"] = -Vector3.UnitX, ["up"] = Vector3.UnitY, ["down"] = -Vector3.UnitY,
    };

    public static IEnumerable<BlockDefinition> All() => [.. Transforms(), .. Bodies(), .. Rays(), .. Hits(), .. Spawning(), .. Inputs()];

    private static IEnumerable<BlockDefinition> Transforms()
    {
        yield return new("motion3d.put", Motion3D, BlockShape.Stack, "put {object} at {position}")
        { Inputs = [Obj(), Vec("position")], Code = "Find({object}).Position = {position};", Description = "Moves an object to a place in the world. Write \"me\" for this object.",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { Scene: { } s } o) Space3D.MoveTo(s, o, In(c, a[1])); } };
        yield return new("motion3d.rotationOf", Motion3D, BlockShape.Reporter, "3D rotation of {object}")
        { Inputs = [Obj()], ReturnType = BlockType.Vector, Code = "Find({object}).Rotation", Description = RotationHelp + " For something inside another object, it is the rotation inside that object.",
          Evaluate = (c, a) => V(c.Resolve(a[0])?.Transform?.Rotation ?? Vector3.Zero) };
        yield return new("motion3d.setRotationOf", Motion3D, BlockShape.Stack, "set 3D rotation of {object} to {rotation}")
        { Inputs = [Obj(), Vec("rotation", "0, 90, 0")], Code = "Find({object}).Rotation = {rotation};", Description = RotationHelp,
          Execute = (c, a) => { if (c.Resolve(a[0])?.Transform is { } t && In(c, a[1]) is var r && Finite(r)) t.Rotation = r; } };
        yield return new("motion3d.scaleOf", Motion3D, BlockShape.Reporter, "3D size of {object}")
        { Inputs = [Obj()], ReturnType = BlockType.Vector, Code = "Find({object}).Scale", Description = "How many times bigger than normal it is, in x, y and z.",
          Evaluate = (c, a) => V(c.Resolve(a[0])?.Transform?.Scale ?? Vector3.One) };
        yield return new("motion3d.setScaleOf", Motion3D, BlockShape.Stack, "set 3D size of {object} to {scale}")
        { Inputs = [Obj(), Vec("scale", "1, 1, 1")], Code = "Find({object}).Scale = {scale};", Description = "1, 1, 1 is the normal size. Its colliders grow with it.",
          Execute = (c, a) => { if (c.Resolve(a[0])?.Transform is { } t && In(c, a[1]) is var s && Finite(s)) t.Scale = s; } };
        yield return new("motion3d.lookAt", Motion3D, BlockShape.Stack, "make {object} look at {target}")
        { Inputs = [Obj(), Vec("target", "0, 0, 0")], Code = "Find({object}).LookAt({target});",
          Description = "Turns an object, also up and down, until its forward side (-Z) points at a place or at another object. \"face\" only turns left and right.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is { Scene: { } s, Transform: { } t } o && Space3D.LookRotation(s, o, In(c, a[1]) - s.GetWorldMatrix(o).Translation) is { } r) t.Rotation = r;
          } };
        yield return new("motion3d.direction", Motion3D, BlockShape.Reporter, "{side} direction of {object}")
        { Inputs = [Pick("side", [.. Sides.Keys]), Obj()], ReturnType = BlockType.Vector, Code = "Find({object}).{side}",
          Description = "Which way a side of the object points in the world, as a vector of length 1. Multiply it by a speed.",
          Evaluate = (c, a) => V(Sides.TryGetValue(a[0].AsText(), out var side) && c.Resolve(a[1]) is { Scene: { } s } o ? Space3D.Direction(s, o, side) : Vector3.Zero) };
    }

    private static IEnumerable<BlockDefinition> Bodies()
    {
        yield return new("motion3d.walk", Motion3D, BlockShape.Stack, "walk toward {direction} with speed {speed}")
        { Inputs = [Vec("direction", "0, 0, -1"), Num("speed", 5)], Code = "Body3D.Walk({direction}, {speed});",
          Description = "Moves the body over the ground and stops at walls. Falling and jumping go on. Use it every frame; a direction of 0, 0, 0 stands still.",
          Execute = (c, a) =>
          {
              if (BodyOf(c, BlockValue.Object(c.Self)) is not { } body) return;
              var d = In(c, a[0]) with { Y = 0 };
              if (d.LengthSquared() > 1) d = Vector3.Normalize(d);
              d *= F(a[1]);
              if (Finite(d)) body.Walk(d);
          } };
        yield return new("motion3d.walkDirection", Motion3D, BlockShape.Reporter, "walking direction from the keys")
        { ReturnType = BlockType.Vector, Code = "WalkDirection(MoveX, MoveY)",
          Description = "Where WASD, the arrows or the stick point, seen from the camera: up walks away from it. 0, 0, 0 when nothing is held.",
          Evaluate = (c, _) => V(Space3D.WalkDirection(c.Scene, new Vector2(c.Input.GetAxis("MoveX"), c.Input.GetAxis("MoveY")))) };
        yield return new("motion3d.velocityOf", Motion3D, BlockShape.Reporter, "3D velocity of {object}")
        { Inputs = [Obj()], ReturnType = BlockType.Vector, Code = "Find({object}).Body3D.Velocity", Description = "How far the body moves in one second. \"length of\" it is its speed.",
          Evaluate = (c, a) => V(BodyOf(c, a[0])?.Velocity ?? Vector3.Zero) };
        yield return new("motion3d.setVelocityOf", Motion3D, BlockShape.Stack, "set 3D velocity of {object} to {velocity}")
        { Inputs = [Obj(), Vec("velocity", "0, 5, 0")], Code = "Find({object}).Body3D.Velocity = {velocity};", Description = "A direction times a speed.",
          Execute = (c, a) => { if (BodyOf(c, a[0]) is { } b && In(c, a[1]) is var v && Finite(v)) b.Velocity = v; } };
        yield return new("motion3d.pushObject", Motion3D, BlockShape.Stack, "push {object} with impulse {impulse}")
        { Inputs = [Obj("Ball"), Vec("impulse", "0, 5, 0")], Code = "Find({object}).Body3D.AddImpulse({impulse});", Description = "One hit. Heavy bodies get less speed from it.",
          Execute = (c, a) => { if (BodyOf(c, a[0]) is { } b && In(c, a[1]) is var v && Finite(v)) b.AddImpulse(v); } };
        yield return new("motion3d.force", Motion3D, BlockShape.Stack, "apply force {force} to {object}")
        { Inputs = [Vec("force", "0, 0, -10"), Obj()], Code = "Find({object}).Body3D.AddForce({force});", Description = "Pushes for one frame. Use it every frame, for example in \"forever\" for wind or a rocket; it is as strong on every computer.",
          Execute = (c, a) => { if (BodyOf(c, a[1]) is { } b && In(c, a[0]) is var v && Finite(v)) b.AddForce(v * c.ForceShare); } };
        yield return new("motion3d.bodyValue", Motion3D, BlockShape.Reporter, "{property} of 3D body {object}")
        { Inputs = [Pick("property", BodyValues), Obj()], ReturnType = BlockType.Number, Code = "Find({object}).Body3D.{property}",
          Description = "Friction and bounciness also work for floors and walls without a body.",
          Evaluate = (c, a) => BlockValue.Number(a[0].AsText().ToLowerInvariant() switch
          {
              "friction" => CollidersOf(c, a[1]).FirstOrDefault()?.Friction ?? 0,
              "bounciness" => CollidersOf(c, a[1]).FirstOrDefault()?.Bounciness ?? 0,
              "gravity" => BodyOf(c, a[1])?.GravityScale ?? 0,
              "slowing down" => BodyOf(c, a[1])?.LinearDamping ?? 0,
              "turning drag" => BodyOf(c, a[1])?.AngularDamping ?? 0,
              _ => BodyOf(c, a[1])?.Mass ?? 0,
          }) };
        yield return new("motion3d.setBodyValue", Motion3D, BlockShape.Stack, "set {property} of 3D body {object} to {value}")
        { Inputs = [Pick("property", BodyValues), Obj(), Num("value", 1)], Code = "Find({object}).Body3D.{property} = {value};",
          Description = "Mass in kilograms. Gravity: 1 is normal, 0 floats. Slowing down: the part of its speed that is lost in a second; turning drag does the same to its turning. Friction: 0 is ice, 1 is rubber. Bounciness: 0 to 1. Those two also work for floors and walls without a body.",
          Execute = (c, a) =>
          {
              if (!float.IsFinite(F(a[2]))) return;
              var property = a[0].AsText().ToLowerInvariant();
              if (property is "friction" or "bounciness")
              {
                  foreach (var part in CollidersOf(c, a[1]))
                      if (property == "friction") part.Friction = Math.Clamp(F(a[2]), 0, 1);
                      else part.Bounciness = Math.Clamp(F(a[2]), 0, 1);
                  return;
              }
              if (BodyOf(c, a[1]) is not { } b) return;
              switch (property)
              {
                  case "turning drag": b.AngularDamping = MathF.Max(0, F(a[2])); break;
                  case "gravity": b.GravityScale = F(a[2]); break;
                  case "slowing down": b.LinearDamping = MathF.Max(0, F(a[2])); break;
                  default: b.Mass = MathF.Max(0.0001f, F(a[2])); break;
              }
          } };
        yield return new("motion3d.spinOf", Motion3D, BlockShape.Reporter, "turning speed of {object}")
        { Inputs = [Obj()], ReturnType = BlockType.Vector, Code = "Find({object}).Body3D.AngularVelocity", Description = "How many degrees it turns in one second, around x, y and z.",
          Evaluate = (c, a) => V(BodyOf(c, a[0])?.AngularVelocity ?? Vector3.Zero) };
        yield return new("motion3d.setSpinOf", Motion3D, BlockShape.Stack, "set turning speed of {object} to {degrees}")
        { Inputs = [Obj(), Vec("degrees", "0, 90, 0")], Code = "Find({object}).Body3D.AngularVelocity = {degrees};",
          Description = "Degrees in one second around x, y and z. 0, 90, 0 is a quarter turn like a carousel. It pushes what is in its way. Good for turning gates when gravity and hits don't move them.",
          Execute = (c, a) => { if (BodyOf(c, a[0]) is { } b && In(c, a[1]) is var v && Finite(v) && (CanTurn(c, b) || v == Vector3.Zero)) b.AngularVelocity = v; } };
        yield return new("motion3d.setCanRotate", Motion3D, BlockShape.Stack, "let bumps turn {object} {on}")
        { Inputs = [Obj(), new("on", BlockType.Boolean, BlockValue.Boolean(true))], Code = "Find({object}).Body3D.CanRotate = {on};",
          Description = "On: it tips over and rolls, like a crate or a ball. Off: it stays as it is turned now, like a player.",
          Execute = (c, a) => { if (BodyOf(c, a[0]) is { } b) { b.CanRotate = a[1].AsBool(); if (b.CanRotate) CanTurn(c, b); else if (b.BodyType == BodyType3D.Dynamic) b.AngularVelocity = Vector3.Zero; } } };
        yield return new("motion3d.setPushed", Motion3D, BlockShape.Stack, "let gravity and hits move {object} {on}")
        { Inputs = [Obj(), new("on", BlockType.Boolean, BlockValue.Boolean(true))], Code = "Find({object}).Body3D.BodyType = {on} ? Dynamic : Kinematic;",
          Description = "When off, only its velocity and blocks move it, and it pushes others away. Good for lifts and moving floors.",
          Execute = (c, a) => { if (BodyOf(c, a[0]) is { } b) b.BodyType = a[1].AsBool() ? BodyType3D.Dynamic : BodyType3D.Kinematic; } };
    }

    private static IEnumerable<BlockDefinition> Rays()
    {
        const string After = " Of the last ray this script cast.";
        yield return new("motion3d.castRay", Motion3D, BlockShape.Stack, "cast a ray from {from} toward {direction} up to {max}")
        { Inputs = [Vec("from"), Vec("direction", "0, 0, -1"), Num("max", 20)], Code = "ray = Physics3D.Raycast({from}, {direction}, {max});",
          Description = "Looks along a straight line for the first solid 3D collider. This object is left out. Then ask \"did the ray hit?\" and the other ray blocks.",
          Execute = (c, a) => c.CastRay(In(c, a[0]), In(c, a[1]), F(a[2]), c.Self) };
        yield return new("motion3d.castMouseRay", Motion3D, BlockShape.Stack, "cast a ray through the mouse up to {max}")
        { Inputs = [Num("max", 100)], Code = "ray = Physics3D.Raycast(Camera.MouseRay, {max});", Description = "Finds what the player points at in 3D.",
          Execute = (c, a) =>
          {
              if (c.Game?.ScreenRay(c.Scene, c.Input.MousePosition) is { } ray) c.CastRay(ray.From, ray.Direction, F(a[0]), c.Self);
              else c.CastRay(Vector3.Zero, Vector3.Zero, 0, c.Self);
          } };
        yield return new("motion3d.rayHit", Motion3D, BlockShape.Boolean, "did the ray hit?")
        { ReturnType = BlockType.Boolean, Code = "ray.Hit", Description = "True when there was something in the way." + After, Evaluate = (c, _) => BlockValue.Boolean(c.Ray.Hit is not null) };
        yield return new("motion3d.rayObject", Motion3D, BlockShape.Reporter, "object the ray hit")
        { ReturnType = BlockType.Object, Code = "ray.Object", Description = "Nothing when it hit nothing." + After, Evaluate = (c, _) => BlockValue.Object(c.Ray.Hit is { Object: { Scene: not null } o } ? o : null) };
        yield return new("motion3d.rayPoint", Motion3D, BlockShape.Reporter, "place the ray hit")
        { ReturnType = BlockType.Vector, Code = "ray.Point", Description = "In the world. 0, 0, 0 when it hit nothing, so ask \"did the ray hit?\" first." + After, Evaluate = (c, _) => V(c.Ray.Hit?.Point ?? Vector3.Zero) };
        yield return new("motion3d.raySide", Motion3D, BlockShape.Reporter, "side the ray hit")
        { ReturnType = BlockType.Vector, Code = "ray.Normal", Description = "Points straight away from the surface: 0, 1, 0 is a floor." + After, Evaluate = (c, _) => V(c.Ray.Hit?.Normal ?? Vector3.Zero) };
        yield return new("motion3d.rayDistance", Motion3D, BlockShape.Reporter, "length of the ray")
        { ReturnType = BlockType.Number, Code = "ray.Distance", Description = "How far it went until it hit something, or its full length." + After, Evaluate = (c, _) => BlockValue.Number(c.Ray.Distance) };
    }

    private static IEnumerable<BlockDefinition> Hits()
    {
        yield return new("physics.hitDirection", Physics, BlockShape.Reporter, "hit direction")
        { ReturnType = BlockType.Vector, Code = "Contact.Normal", Description = "In a script started by a hit or touch, in 2D or 3D: which way it pushed this object, as a vector of length 1. 0, 1, 0 = landed on top. 0, 0, 0 elsewhere.",
          Evaluate = (c, _) => V(c.EventContact?.Normal ?? Vector3.Zero) };
        yield return new("physics.hitPoint", Physics, BlockShape.Reporter, "hit point")
        { ReturnType = BlockType.Vector, Code = "Contact.Point", Description = "In a script started by a hit or touch, in 2D or 3D: where it happened. This object's place elsewhere.",
          Evaluate = (c, _) => V(c.EventContact?.Point ?? BuiltInBlocksExtra.Position3(c)) };
    }

    private static IEnumerable<BlockDefinition> Spawning()
    {
        yield return new("scene.spawnCopyAt", BlockCategories.Scene, BlockShape.Stack, "spawn a copy of {object} at {position}")
        { Inputs = [Obj("Bullet"), Vec("position")], Code = "Spawn(Find({object}), {position});", Description = "Like \"spawn a copy\" with x and y, at a place in 3D. Copies run \"when I start as a copy\".",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o && In(c, a[1]) is var at && Finite(at)) c.SpawnCopy(o, at); } };
        yield return new("scene.spawnPrefabAt", BlockCategories.Scene, BlockShape.Stack, "add prefab {prefab} at {position}")
        { Inputs = [new("prefab", BlockType.Text, BlockValue.Text("Enemy")), Vec("position")], Code = "Prefab.Spawn(Scene, {prefab}, {position});", Description = "Like \"add prefab\" with x and y, at a place in 3D.",
          Execute = (c, a) => { if (In(c, a[1]) is var at && Finite(at)) c.SpawnPrefab(a[0].AsText(), at); } };
        yield return new("objects.isActive", Objects, BlockShape.Boolean, "is {object} switched on?")
        { Inputs = [Obj("Door")], ReturnType = BlockType.Boolean, Code = "Find({object}).ActiveInHierarchy", Description = "False when it, or something it is in, is switched off, and when there is no such object.",
          Evaluate = (c, a) => BlockValue.Boolean(c.Resolve(a[0]) is { Scene: { } s } o && s.IsActiveInHierarchy(o)) };
    }

    private static IEnumerable<BlockDefinition> Inputs()
    {
        static MouseButton Mouse(BlockValue v) => v.AsText().ToLowerInvariant() switch { "right" => MouseButton.Right, "middle" => MouseButton.Middle, _ => MouseButton.Left };
        yield return new("input.keyPressed", BlockCategories.Input, BlockShape.Boolean, "key {key} just pressed?")
        { Inputs = [new BlockInput("key", BlockType.Text, BlockValue.Text("Space"), InputKind.Dropdown, InputNames.KeyChoices)], ReturnType = BlockType.Boolean, Code = "Input.WasKeyPressed(Key.{key})",
          Description = "True only in the frame in which the key goes down.",
          Evaluate = (c, a) => BlockValue.Boolean(InputNames.TryParseKey(a[0].AsText(), out var k) && c.Input.WasKeyPressed(k)) };
        yield return new("input.mouseButtonHeld", BlockCategories.Input, BlockShape.Boolean, "{button} mouse button held?")
        { Inputs = [Pick("button", "left", "right", "middle")], ReturnType = BlockType.Boolean, Code = "Input.IsMouseDown(MouseButton.{button})", Evaluate = (c, a) => BlockValue.Boolean(c.Input.IsMouseDown(Mouse(a[0]))) };
        yield return new("input.mouseButtonPressed", BlockCategories.Input, BlockShape.Boolean, "{button} mouse button just pressed?")
        { Inputs = [Pick("button", "left", "right", "middle")], ReturnType = BlockType.Boolean, Code = "Input.WasMousePressed(MouseButton.{button})", Evaluate = (c, a) => BlockValue.Boolean(c.Input.WasMousePressed(Mouse(a[0]))) };
        yield return new("input.mouseWheel", BlockCategories.Input, BlockShape.Reporter, "mouse wheel")
        { ReturnType = BlockType.Number, Code = "Input.MouseScroll", Description = "How far the wheel turned in this frame. Up is more than 0.", Evaluate = (c, _) => BlockValue.Number(c.Input.MouseScroll) };
        yield return new("input.mouseOnScreen", BlockCategories.Input, BlockShape.Reporter, "mouse on the screen")
        { ReturnType = BlockType.Vector, Code = "MouseOnScreen", Description = "From -1, -1 (lower left corner) to 1, 1 (upper right corner). 0, 0 is the middle. Works in 2D and 3D.",
          Evaluate = (c, _) => c.Game?.ScreenSize is { X: > 0, Y: > 0 } size && c.Input.MousePosition is var m ? BlockValue.Vector(m.X / size.X * 2 - 1, 1 - m.Y / size.Y * 2) : BlockValue.Vector(0, 0) };
        yield return new("input.lockMouse", BlockCategories.Input, BlockShape.Stack, "{what} the mouse pointer")
        { Inputs = [Pick("what", "lock", "free")], Code = "Input.LockMouse({what});",
          Description = "Lock hides the pointer and holds it in the middle of the window, so the player can look around without end. Escape always frees it, and a click into the game locks it again. Free it when a menu opens.",
          Execute = (c, a) => (c.Input as IMouseLook)?.LockMouse(!a[0].AsText().Equals("free", StringComparison.OrdinalIgnoreCase)) };
        yield return new("input.mouseLocked", BlockCategories.Input, BlockShape.Boolean, "mouse pointer locked?")
        { ReturnType = BlockType.Boolean, Code = "Input.IsMouseLocked", Description = "False after the player pressed Escape, until the next click into the game.", Evaluate = (c, _) => BlockValue.Boolean(c.Input is IMouseLook { IsMouseLocked: true }) };
        yield return new("input.mouseMove", BlockCategories.Input, BlockShape.Reporter, "mouse movement {direction}")
        { Inputs = [Pick("direction", "right", "up")], ReturnType = BlockType.Number, Code = "Input.MouseMove.{direction}", Description = "How far the mouse moved in this frame, in pixels. Less than 0 is to the left or down. Works while the pointer is locked too.",
          Evaluate = (c, a) => BlockValue.Number(c.Input is not IMouseLook m ? 0 : a[0].AsText().Equals("up", StringComparison.OrdinalIgnoreCase) ? 0 - m.MouseMove.Y : m.MouseMove.X) };
        yield return new("input.gamepadHeld", BlockCategories.Input, BlockShape.Boolean, "gamepad button {button} held?")
        { Inputs = [Pick("button", Enum.GetNames<GamepadButton>())], ReturnType = BlockType.Boolean, Code = "Input.IsGamepadButtonDown(GamepadButton.{button})", Description = "Names as on an Xbox gamepad. Only the first gamepad counts.",
          Evaluate = (c, a) => BlockValue.Boolean(Enum.TryParse<GamepadButton>(a[0].AsText(), true, out var b) && c.Input.IsGamepadButtonDown(b)) };
        yield return new("input.gamepadStick", BlockCategories.Input, BlockShape.Reporter, "gamepad {axis}")
        { Inputs = [Pick("axis", Enum.GetNames<GamepadAxis>())], ReturnType = BlockType.Number, Code = "Input.GetGamepadAxis(GamepadAxis.{axis})", Description = "Sticks go from -1 to 1 (up and right are more than 0), triggers from 0 to 1.",
          Evaluate = (c, a) => BlockValue.Number(Enum.TryParse<GamepadAxis>(a[0].AsText(), true, out var x) ? c.Input.GetGamepadAxis(x) : 0) };
    }
}
