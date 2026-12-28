using System.Numerics;
using Tessera.Animation;
using Tessera.Core;
using Tessera.Input;
using Tessera.Physics2D;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>
/// The built-in block catalog. Each block's implementation calls the same engine APIs that C# components use, so a block
/// script and an equivalent C# script behave identically.
/// </summary>
internal static class BuiltInBlocks
{
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Txt(string name, string d = "") => new(name, BlockType.Text, BlockValue.Text(d));
    private static BlockInput Bool(string name, bool d = false) => new(name, BlockType.Boolean, BlockValue.Boolean(d));
    private static BlockInput Obj(string name, string d = "") => new(name, BlockType.Object, BlockValue.Text(d));
    private static BlockInput Any(string name, string d = "") => new(name, BlockType.Any, BlockValue.Text(d));
    private static BlockInput Var(string name) => new(name, BlockType.Text, BlockValue.Text(""), InputKind.Variable);
    private static BlockInput KeyIn(string name, string d = "Space") => new(name, BlockType.Text, BlockValue.Text(d), InputKind.Dropdown, InputNames.KeyChoices);

    private static BlockValue N(double d) => BlockValue.Number(d);
    private static BlockValue B(bool b) => BlockValue.Boolean(b);
    private static BlockInput Clip(string start = "player-run") => new("clip", BlockType.Text, BlockValue.Text(start), Suggest: BlockSuggestion.AnimationClip);

    /// <summary>The 3D body of an object that has no 2D body.</summary>
    private static Physics3D.Rigidbody3D? Only3D(BlockContext c) => c.Body is null ? c.Body3D : null;

    public static IEnumerable<BlockDefinition> All()
    {
        // ---- Events (hats) ------------------------------------------------------------------------------------------
        yield return new("events.whenGameStarts", Events, BlockShape.Hat, "when game starts")
        { Event = HatEvent.GameStarts, Code = "void OnGameStart()", Description = "Runs once when the scene starts. In a game with several scenes that is every time the game comes to this scene." };
        yield return new("events.whenKeyPressed", Events, BlockShape.Hat, "when {key} key pressed")
        { Event = HatEvent.KeyPressed, Inputs = [KeyIn("key")], Code = "void OnKeyPressed_{key}()", Description = "Runs each time the key is pressed." };
        yield return new("events.whenActionPressed", Events, BlockShape.Hat, "when action {action} pressed")
        { Event = HatEvent.ActionPressed, Inputs = [Txt("action", "Jump")], Code = "void OnAction_{action}()", Description = "Runs each time an input action from Settings/input.json is pressed." };
        yield return new("events.whenCollision", Events, BlockShape.Hat, "when I bump into {tag}")
        { Event = HatEvent.Collision, Inputs = [Txt("tag")], Code = "void OnCollision_{tag}()", Description = "Runs when this object's solid collider starts touching an object with this tag (empty = any)." };
        yield return new("events.whenTriggerEnter", Events, BlockShape.Hat, "when I touch {tag}")
        { Event = HatEvent.TriggerEnter, Inputs = [Txt("tag")], Code = "void OnTouch_{tag}()", Description = "Runs when this object starts overlapping a trigger (or a trigger on this object starts overlapping something) with this tag (empty = any)." };
        yield return new("events.whenMessage", Events, BlockShape.Hat, "when I receive {message}")
        { Event = HatEvent.MessageReceived, Inputs = [Txt("message", "message1")], Code = "void OnMessage_{message}()", Description = "Runs when any script broadcasts this message. A running copy restarts." };
        yield return new("events.whenCreatedAsCopy", Events, BlockShape.Hat, "when I start as a copy")
        { Event = HatEvent.CreatedAsCopy, Code = "void OnCopyCreated()", Description = "Runs in copies made with \"spawn a copy of\"." };
        yield return new("events.broadcast", Events, BlockShape.Stack, "broadcast {message}")
        { Inputs = [Txt("message", "message1")], Code = "Broadcast({message});", Description = "Sends a message to every script in the scene.",
          Execute = (c, a) => c.Broadcast(a[0].AsText()) };
        yield return new("events.broadcastValue", Events, BlockShape.Stack, "broadcast {message} with {value}")
        { Inputs = [Txt("message", "message1"), Any("value", "10")], Code = "Broadcast({message}, {value});",
          Description = "Sends a message with a value to every script in the scene. They read it with \"message value\".", Execute = (c, a) => c.Broadcast(a[0].AsText(), a[1]) };
        yield return new("events.send", Events, BlockShape.Stack, "send {message} with {value} to {object}")
        { Inputs = [Txt("message", "hurt"), Any("value", "10"), Obj("object", "Player")], Code = "Find({object}).Send({message}, {value});",
          Description = "Sends a message with a value to one object only. If it gets several before its next turn, its \"when I receive\" script runs for every one.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[2]) is not { } o) return;
              var components = o.Components;
              for (int i = 0; i < components.Count; i++) if (components[i] is VisualScript s) s.OnMessage(a[0].AsText(), a[1], c.Self);
          } };
        yield return new("events.messageValue", Events, BlockShape.Reporter, "message value")
        { ReturnType = BlockType.Any, Code = "Message.Value", Description = "The value that came with the message that started this script.", Evaluate = (c, _) => c.MessageValue };
        yield return new("events.messageSender", Events, BlockShape.Reporter, "message sender")
        { ReturnType = BlockType.Object, Code = "Message.Sender", Description = "The object that sent the message that started this script.", Evaluate = (c, _) => BlockValue.Object(c.MessageSender) };
        yield return new("events.otherName", Events, BlockShape.Reporter, "touched object's name")
        { ReturnType = BlockType.Text, Code = "Other?.Name", Description = "Name of the object that started this script by a collision or touch.",
          Evaluate = (c, _) => BlockValue.Text(c.EventOther?.Name ?? "") };
        yield return new("events.otherTag", Events, BlockShape.Reporter, "touched object's tag")
        { ReturnType = BlockType.Text, Code = "Other?.Tag", Evaluate = (c, _) => BlockValue.Text(c.EventOther?.Tag ?? "") };

        // ---- Logic (control flow + boolean operators) ----------------------------------------------------------------
        yield return new("logic.if", Logic, BlockShape.CBlock, "if {condition} then")
        { Control = BlockControl.If, Inputs = [Bool("condition")], Branches = ["then"], Description = "Runs the inner blocks when the condition is true." };
        yield return new("logic.ifElse", Logic, BlockShape.CBlock, "if {condition} then / else")
        { Control = BlockControl.IfElse, Inputs = [Bool("condition")], Branches = ["then", "else"] };
        yield return new("logic.repeat", Logic, BlockShape.CBlock, "repeat {times}")
        { Control = BlockControl.Repeat, Inputs = [Num("times", 10)], Branches = ["body"], Description = "Runs the inner blocks a number of times. The game draws a frame after every turn, so movement can be seen. A loop that only calculates does its turns at once." };
        yield return new("logic.repeatUntil", Logic, BlockShape.CBlock, "repeat until {condition}")
        { Control = BlockControl.RepeatUntil, Inputs = [Bool("condition")], Branches = ["body"] };
        yield return new("logic.forever", Logic, BlockShape.CBlock, "forever")
        { Control = BlockControl.Forever, Branches = ["body"], Description = "Repeats the inner blocks once per frame until the script stops." };
        yield return new("logic.wait", Logic, BlockShape.Stack, "wait {seconds} seconds")
        { Control = BlockControl.Wait, Inputs = [Num("seconds", 1)], Description = "Pauses this script; the game keeps running." };
        yield return new("logic.waitUntil", Logic, BlockShape.Stack, "wait until {condition}")
        { Control = BlockControl.WaitUntil, Inputs = [Bool("condition")] };
        yield return new("logic.stop", Logic, BlockShape.Cap, "stop this script")
        { Control = BlockControl.Stop };
        yield return new("logic.and", Logic, BlockShape.Boolean, "{a} and {b}")
        { Inputs = [Bool("a"), Bool("b")], ReturnType = BlockType.Boolean, Code = "({a} && {b})", Evaluate = (_, a) => B(a[0].AsBool() && a[1].AsBool()) };
        yield return new("logic.or", Logic, BlockShape.Boolean, "{a} or {b}")
        { Inputs = [Bool("a"), Bool("b")], ReturnType = BlockType.Boolean, Code = "({a} || {b})", Evaluate = (_, a) => B(a[0].AsBool() || a[1].AsBool()) };
        yield return new("logic.not", Logic, BlockShape.Boolean, "not {value}")
        { Inputs = [Bool("value")], ReturnType = BlockType.Boolean, Code = "!{value}", Evaluate = (_, a) => B(!a[0].AsBool()) };
        yield return new("logic.lessThan", Logic, BlockShape.Boolean, "{a} < {b}")
        { Inputs = [Num("a"), Num("b", 50)], ReturnType = BlockType.Boolean, Code = "({a} < {b})", Evaluate = (_, a) => B(a[0].AsNumber() < a[1].AsNumber()) };
        yield return new("logic.greaterThan", Logic, BlockShape.Boolean, "{a} > {b}")
        { Inputs = [Num("a"), Num("b", 50)], ReturnType = BlockType.Boolean, Code = "({a} > {b})", Evaluate = (_, a) => B(a[0].AsNumber() > a[1].AsNumber()) };
        yield return new("logic.equals", Logic, BlockShape.Boolean, "{a} = {b}")
        { Inputs = [Any("a"), Any("b", "50")], ReturnType = BlockType.Boolean, Code = "Equal({a}, {b})", Description = "Numbers compare as numbers; text compares ignoring case.",
          Evaluate = (_, a) => B(BlockValue.LooseEquals(a[0], a[1])) };

        // ---- Mathematics --------------------------------------------------------------------------------------------
        foreach (var (id, sym, f) in new (string, string, Func<double, double, double>)[]
                 {
                     ("add", "+", (x, y) => x + y), ("subtract", "-", (x, y) => x - y), ("multiply", "*", (x, y) => x * y),
                     ("divide", "/", (x, y) => y == 0 ? 0 : x / y), ("modulo", "%", (x, y) => y == 0 ? 0 : x - y * Math.Floor(x / y)),
                     ("power", "^", Math.Pow),
                 })
        {
            yield return new($"math.{id}", Mathematics, BlockShape.Reporter, "{a} " + sym + " {b}")
            {
                Inputs = [Num("a"), Num("b")], ReturnType = BlockType.Number,
                Code = id switch { "power" => "Math.Pow({a}, {b})", "modulo" => "Mod({a}, {b})", "divide" => "Div({a}, {b})", _ => "({a} " + sym + " {b})" },
                Description = id switch { "divide" => "Division; dividing by 0 gives 0.", "modulo" => "Remainder, always with the sign of the divisor (like Scratch).", _ => "" },
                Evaluate = (_, a) => N(f(a[0].AsNumber(), a[1].AsNumber())),
            };
        }
        yield return new("math.random", Mathematics, BlockShape.Reporter, "pick random {from} to {to}")
        { Inputs = [Num("from", 1), Num("to", 10)], ReturnType = BlockType.Number, Code = "Random({from}, {to})",
          Description = "Whole numbers when both ends are whole, otherwise a decimal.", Evaluate = (c, a) => N(c.RandomBetween(a[0].AsNumber(), a[1].AsNumber())) };
        foreach (var (id, label, f, code) in new (string, string, Func<double, double>, string)[]
                 {
                     ("abs", "absolute value of {value}", Math.Abs, "Math.Abs({value})"),
                     ("round", "round {value}", v => Math.Round(v, MidpointRounding.AwayFromZero), "Math.Round({value})"),
                     ("floor", "floor of {value}", Math.Floor, "Math.Floor({value})"),
                     ("ceiling", "ceiling of {value}", Math.Ceiling, "Math.Ceiling({value})"),
                     ("sqrt", "square root of {value}", v => v < 0 ? 0 : Math.Sqrt(v), "Math.Sqrt({value})"),
                     ("sin", "sin of {value} degrees", v => Math.Sin(v * Math.PI / 180), "Sin({value})"),
                     ("cos", "cos of {value} degrees", v => Math.Cos(v * Math.PI / 180), "Cos({value})"),
                 })
        {
            yield return new($"math.{id}", Mathematics, BlockShape.Reporter, label)
            { Inputs = [Num("value")], ReturnType = BlockType.Number, Code = code, Evaluate = (_, a) => N(f(a[0].AsNumber())) };
        }
        yield return new("math.clamp", Mathematics, BlockShape.Reporter, "clamp {value} between {min} and {max}")
        { Inputs = [Num("value"), Num("min"), Num("max", 1)], ReturnType = BlockType.Number, Code = "Math.Clamp({value}, {min}, {max})",
          Evaluate = (_, a) => { double lo = a[1].AsNumber(), hi = a[2].AsNumber(); if (lo > hi) (lo, hi) = (hi, lo); return N(Math.Clamp(a[0].AsNumber(), lo, hi)); } };
        yield return new("math.min", Mathematics, BlockShape.Reporter, "min of {a} and {b}")
        { Inputs = [Num("a"), Num("b")], ReturnType = BlockType.Number, Code = "Math.Min({a}, {b})", Evaluate = (_, a) => N(Math.Min(a[0].AsNumber(), a[1].AsNumber())) };
        yield return new("math.max", Mathematics, BlockShape.Reporter, "max of {a} and {b}")
        { Inputs = [Num("a"), Num("b")], ReturnType = BlockType.Number, Code = "Math.Max({a}, {b})", Evaluate = (_, a) => N(Math.Max(a[0].AsNumber(), a[1].AsNumber())) };
        yield return new("math.join", Mathematics, BlockShape.Reporter, "join {a} {b}")
        { Inputs = [Any("a", "hello "), Any("b", "world")], ReturnType = BlockType.Text, Code = "Join({a}, {b})",
          Evaluate = (_, a) => BlockValue.Text(a[0].AsText() + a[1].AsText()) };
        yield return new("math.letter", Mathematics, BlockShape.Reporter, "letter {index} of {text}")
        { Inputs = [Num("index", 1), Any("text", "apple")], ReturnType = BlockType.Text, Code = "Letter({text}, {index})", Description = "One letter of a text. The first one is 1. Empty when there is none.",
          Evaluate = (_, a) => a[1].AsText() is var t && a[0].AsNumber() is >= 1 and var i && i < t.Length + 1 ? BlockValue.Text(t[(int)i - 1].ToString()) : BlockValue.EmptyText };
        yield return new("math.contains", Mathematics, BlockShape.Boolean, "{text} contains {part} ?")
        { Inputs = [Any("text", "apple"), Any("part", "a")], ReturnType = BlockType.Boolean, Code = "{text}.Contains({part})", Description = "True when the second text is somewhere in the first one. Upper and lower case are the same.",
          Evaluate = (_, a) => B(a[0].AsText().Contains(a[1].AsText(), StringComparison.OrdinalIgnoreCase)) };
        yield return new("math.setSeed", Mathematics, BlockShape.Stack, "start random numbers at {seed}")
        { Inputs = [Any("seed", "1")], Code = "Random.Seed({seed});", Description = "From now on all random numbers of the game come in the same order each time the same number or word is used here, e.g. to build the same level again.",
          Execute = (c, a) => SharedVariables.For(c.Game).Random = new Random(BlockContext.StableSeed(a[0].AsText())) };
        yield return new("math.length", Mathematics, BlockShape.Reporter, "length of {text}")
        { Inputs = [Any("text", "apple")], ReturnType = BlockType.Number, Code = "Text({text}).Length", Evaluate = (_, a) => N(a[0].AsText().Length) };

        // ---- Variables ----------------------------------------------------------------------------------------------
        yield return new("variables.set", Variables, BlockShape.Stack, "set {variable} to {value}")
        { Control = BlockControl.SetVariable, Inputs = [Var("variable"), Any("value", "0")] };
        yield return new("variables.change", Variables, BlockShape.Stack, "change {variable} by {amount}")
        { Control = BlockControl.ChangeVariable, Inputs = [Var("variable"), Num("amount", 1)], Description = "Adds a number to the variable." };
        yield return new("variables.get", Variables, BlockShape.Reporter, "{variable}")
        { Control = BlockControl.GetVariable, Inputs = [Var("variable")], ReturnType = BlockType.Any };

        // ---- Movement -----------------------------------------------------------------------------------------------
        yield return new("movement.moveBy", Movement, BlockShape.Stack, "move by x {dx} y {dy}")
        { Inputs = [Num("dx", 1), Num("dy")], Code = "MoveBy({dx}, {dy});", Execute = (c, a) => c.MoveBy((float)a[0].AsNumber(), (float)a[1].AsNumber()) };
        yield return new("movement.goTo", Movement, BlockShape.Stack, "go to x {x} y {y}")
        { Inputs = [Num("x"), Num("y")], Code = "SetPosition({x}, {y});", Execute = (c, a) => c.SetPosition((float)a[0].AsNumber(), (float)a[1].AsNumber()) };
        yield return new("movement.goToObject", Movement, BlockShape.Stack, "go to {object}")
        { Inputs = [Obj("object", "Player")], Code = "SetPosition(Find({object}).Position);", Description = "Teleports to another object's position.",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o) { var p = c.WorldPositionOf(o); c.SetPosition(p.X, p.Y); } } };
        yield return new("movement.setX", Movement, BlockShape.Stack, "set x to {x}")
        { Inputs = [Num("x")], Code = "X = {x};", Execute = (c, a) => c.SetPosition((float)a[0].AsNumber(), c.Position.Y) };
        yield return new("movement.setY", Movement, BlockShape.Stack, "set y to {y}")
        { Inputs = [Num("y")], Code = "Y = {y};", Execute = (c, a) => c.SetPosition(c.Position.X, (float)a[0].AsNumber()) };
        yield return new("movement.changeX", Movement, BlockShape.Stack, "change x by {dx}")
        { Inputs = [Num("dx", 1)], Code = "X += {dx};", Execute = (c, a) => c.MoveBy((float)a[0].AsNumber(), 0) };
        yield return new("movement.changeY", Movement, BlockShape.Stack, "change y by {dy}")
        { Inputs = [Num("dy", 1)], Code = "Y += {dy};", Execute = (c, a) => c.MoveBy(0, (float)a[0].AsNumber()) };
        yield return new("movement.moveToward", Movement, BlockShape.Stack, "move toward {object} by {distance}")
        { Inputs = [Obj("object", "Player"), Num("distance", 0.1)], Code = "MoveToward(Find({object}), {distance});", Description = "Moves straight toward another object without overshooting.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } o) return;
              var to = c.WorldPositionOf(o) - c.Position;
              var dist = (float)a[1].AsNumber();
              var len = to.Length();
              if (len < 1e-6f) return;
              var step = len <= dist ? to : to / len * dist;
              c.MoveBy(step.X, step.Y);
          } };
        yield return new("movement.jump", Movement, BlockShape.Stack, "jump with speed {speed}")
        { Inputs = [Num("speed", 12)], Code = "Body.Velocity = new Vector2(Body.Velocity.X, {speed});", Description = "Sets the upward velocity of this object's Rigidbody2D.",
          Execute = (c, a) => { if (c.RequireBody() is { } rb) rb.Velocity = new Vector2(rb.Velocity.X, (float)a[0].AsNumber()); } };
        yield return new("movement.dash", Movement, BlockShape.Stack, "dash with speed {speed}")
        { Inputs = [Num("speed", 15)], Code = "Body.Velocity = new Vector2(Facing * {speed}, Body.Velocity.Y);", Description = "Sets horizontal velocity in the direction the sprite faces (flipped = left).",
          Execute = (c, a) => { if (c.RequireBody() is { } rb) rb.Velocity = new Vector2(c.Facing * (float)a[0].AsNumber(), rb.Velocity.Y); } };
        yield return new("movement.x", Movement, BlockShape.Reporter, "x position") { ReturnType = BlockType.Number, Code = "X", Evaluate = (c, _) => N(c.Position.X) };
        yield return new("movement.y", Movement, BlockShape.Reporter, "y position") { ReturnType = BlockType.Number, Code = "Y", Evaluate = (c, _) => N(c.Position.Y) };
        yield return new("movement.distanceTo", Movement, BlockShape.Reporter, "distance to {object}")
        { Inputs = [Obj("object", "Player")], ReturnType = BlockType.Number, Code = "DistanceTo(Find({object}))",
          Evaluate = (c, a) => c.Resolve(a[0]) is { } o ? N(Vector2.Distance(c.Position, c.WorldPositionOf(o))) : N(0) };

        // ---- Transform ----------------------------------------------------------------------------------------------
        yield return new("transform.setRotation", Transform, BlockShape.Stack, "set rotation to {degrees}")
        { Inputs = [Num("degrees")], Code = "Rotation = {degrees};", Execute = (c, a) => { if (c.Transform is { } t) t.Rotation = t.Rotation with { Z = (float)a[0].AsNumber() }; } };
        yield return new("transform.rotateBy", Transform, BlockShape.Stack, "rotate by {degrees} degrees")
        { Inputs = [Num("degrees", 15)], Code = "Rotation += {degrees};", Execute = (c, a) => { if (c.Transform is { } t) t.Rotation = t.Rotation with { Z = t.Rotation.Z + (float)a[0].AsNumber() }; } };
        yield return new("transform.setScale", Transform, BlockShape.Stack, "set scale to {scale}")
        { Inputs = [Num("scale", 1)], Code = "Scale = {scale};", Execute = (c, a) => { if (c.Transform is { } t) { var s = (float)a[0].AsNumber(); t.Scale = new Vector3(s, s, t.Scale.Z); } } };
        yield return new("transform.changeScale", Transform, BlockShape.Stack, "change scale by {amount}")
        { Inputs = [Num("amount", 0.1)], Code = "Scale += {amount};", Execute = (c, a) => { if (c.Transform is { } t) { var d = (float)a[0].AsNumber(); t.Scale = new Vector3(t.Scale.X + d, t.Scale.Y + d, t.Scale.Z); } } };
        yield return new("transform.rotation", Transform, BlockShape.Reporter, "rotation") { ReturnType = BlockType.Number, Code = "Rotation", Evaluate = (c, _) => N(c.Transform?.Rotation.Z ?? 0) };
        yield return new("transform.scale", Transform, BlockShape.Reporter, "scale") { ReturnType = BlockType.Number, Code = "Scale", Evaluate = (c, _) => N(c.Transform?.Scale.X ?? 1) };

        // ---- Physics ------------------------------------------------------------------------------------------------
        yield return new("physics.setVelocity", Physics, BlockShape.Stack, "set velocity to x {x} y {y}")
        { Inputs = [Num("x"), Num("y")], Code = "Body.Velocity = new Vector2({x}, {y});", Description = "A 3D object keeps its speed in z.",
          Execute = (c, a) =>
          {
              var v = new Vector2((float)a[0].AsNumber(), (float)a[1].AsNumber());
              if (Only3D(c) is { } solid) solid.Velocity = new Vector3(v, solid.Velocity.Z); else if (c.RequireBody() is { } rb) rb.Velocity = v;
          } };
        yield return new("physics.setVelocityTo", Physics, BlockShape.Stack, "set velocity to {velocity}")
        { Inputs = [new BlockInput("velocity", BlockType.Vector, BlockValue.Text("0, 0"))], Code = "Body.Velocity = {velocity};", Description = "Like \"set velocity to x y\", with a vector: a direction times a speed.",
          Execute = (c, a) =>
          {
              var v = a[0].AsVector();
              if (Only3D(c) is { } solid) solid.Velocity = v; else if (c.RequireBody() is { } rb) rb.Velocity = new Vector2(v.X, v.Y);
          } };
        yield return new("physics.applyImpulse", Physics, BlockShape.Stack, "push with impulse x {x} y {y}")
        { Inputs = [Num("x"), Num("y", 5)], Code = "Body.AddImpulse(new Vector2({x}, {y}));", Execute = (c, a) =>
          {
              var push = new Vector2((float)a[0].AsNumber(), (float)a[1].AsNumber());
              if (Only3D(c) is { } solid) solid.AddImpulse(new Vector3(push, 0)); else c.RequireBody()?.AddImpulse(push);
          } };
        yield return new("physics.applyForce", Physics, BlockShape.Stack, "apply force x {x} y {y}")
        { Inputs = [Num("x"), Num("y")], Code = "Body.AddForce(new Vector2({x}, {y}));", Description = "A push for one frame. Use it every frame, for example in \"forever\"; it is as strong on every computer.",
          Execute = (c, a) =>
          {
              var push = new Vector2((float)a[0].AsNumber(), (float)a[1].AsNumber()) * c.ForceShare;
              if (Only3D(c) is { } solid) solid.AddForce(new Vector3(push, 0)); else c.RequireBody()?.AddForce(push);
          } };
        yield return new("physics.setGravity", Physics, BlockShape.Stack, "set gravity scale to {scale}")
        { Inputs = [Num("scale", 1)], Code = "Body.GravityScale = {scale};", Execute = (c, a) => { if (Only3D(c) is { } solid) solid.GravityScale = (float)a[0].AsNumber(); else if (c.RequireBody() is { } rb) rb.GravityScale = (float)a[0].AsNumber(); } };
        yield return new("physics.velocityX", Physics, BlockShape.Reporter, "x velocity") { ReturnType = BlockType.Number, Code = "Body.Velocity.X", Evaluate = (c, _) => N(c.Body?.Velocity.X ?? c.Body3D?.Velocity.X ?? 0) };
        yield return new("physics.velocityY", Physics, BlockShape.Reporter, "y velocity") { ReturnType = BlockType.Number, Code = "Body.Velocity.Y", Evaluate = (c, _) => N(c.Body?.Velocity.Y ?? c.Body3D?.Velocity.Y ?? 0) };
        yield return new("physics.isGrounded", Physics, BlockShape.Boolean, "on the ground?")
        { ReturnType = BlockType.Boolean, Code = "Body.IsGrounded", Evaluate = (c, _) => B(c.Body?.IsGrounded == true || c.Body3D?.IsGrounded == true) };
        yield return new("physics.isTouching", Physics, BlockShape.Boolean, "touching {tag}?")
        { Inputs = [Txt("tag")], ReturnType = BlockType.Boolean, Code = "IsTouching({tag})", Description = "True while this object touches an object with this tag (empty = anything).",
          Evaluate = (c, a) => B(c.IsTouching(a[0].AsText())) };
        yield return new("physics.raycast", Physics, BlockShape.Reporter, "distance to wall in direction x {x} y {y} up to {max}")
        { Inputs = [Num("x", 1), Num("y"), Num("max", 10)], ReturnType = BlockType.Number, Code = "Raycast({x}, {y}, {max})", Description = "Casts a ray from this object; returns the distance to the first solid collider, or the maximum.",
          Evaluate = (c, a) =>
          {
              var max = (float)a[2].AsNumber();
              var dir = new Vector2((float)a[0].AsNumber(), (float)a[1].AsNumber());
              if (c.Is3D && c.Game?.Physics3D is { } solid && dir.LengthSquared() >= 1e-12f && max > 0)
                  return N(solid.Raycast(BuiltInBlocksExtra.Position3(c), new Vector3(dir, 0), max, ignore: c.Self)?.Distance ?? max);
              if (c.Game?.Physics2D is not { } w || dir.LengthSquared() < 1e-12f || !(max > 0)) return N(Math.Max(0, max));
              var hit = w.Raycast(c.Position, Vector2.Normalize(dir), max, -1, c.Self);
              return N(hit?.Distance ?? max);
          } };


        // One-way platforms
        yield return new("physics.dropThrough", Physics, BlockShape.Stack, "drop through platforms")
        { Code = "Body.DropThroughPlatforms();", Description = "Falls through the one-way platform this object is standing on (e.g. when down is pressed). It lands on the next thing below.",
          Execute = (c, _) => c.RequireBody()?.DropThroughPlatforms() };
        yield return new("physics.setOneWay", Physics, BlockShape.Stack, "one-way platform {on}")
        { Inputs = [Bool("on", true)], Code = "SetOneWay({on});", Description = "On: things can jump up through this object from below and stand on its top. Off: it is solid from every side.",
          Execute = (c, a) =>
          {
              bool on = a[0].AsBool();
              bool any = false;
              foreach (var col in c.Self.GetComponents<Collider2D>()) { col.OneWay = on; any = true; }
              if (!any) c.WarnOnce("one-way", $"'{c.Self.Name}' has no collider, so 'one-way platform' does nothing.");
          } };

        // Turning
        yield return new("physics.setCanRotate", Physics, BlockShape.Stack, "can turn {on}")
        { Inputs = [Bool("on", true)], Code = "Body.CanRotate = {on};", Description = "On: bumps and pushes turn this object, so it can tip over and roll. Off: it stays at its angle.",
          Execute = (c, a) => { if (c.RequireBody() is { } rb) rb.CanRotate = a[0].AsBool(); } };
        yield return new("physics.setTurnSpeed", Physics, BlockShape.Stack, "set turn speed to {speed}")
        { Inputs = [Num("speed", 90)], Code = "Body.AngularVelocity = {speed};", Description = "Degrees per second, counter-clockwise (negative = clockwise). Dynamic bodies need 'can turn' on.",
          Execute = (c, a) => { if (c.RequireBody() is { } rb) rb.AngularVelocity = (float)a[0].AsNumber(); } };
        yield return new("physics.twist", Physics, BlockShape.Stack, "twist with force {torque}")
        { Inputs = [Num("torque", 10)], Code = "Body.AddTorque({torque});", Description = "A twisting push for one frame; use it every frame (counter-clockwise; negative = clockwise). Needs 'can turn' on.",
          Execute = (c, a) => c.RequireBody()?.AddTorque((float)a[0].AsNumber() * c.ForceShare) };
        yield return new("physics.turnSpeed", Physics, BlockShape.Reporter, "turn speed")
        { ReturnType = BlockType.Number, Code = "Body.AngularVelocity", Evaluate = (c, _) => N(c.Body?.AngularVelocity ?? 0) };

        // Joints
        yield return new("physics.addHinge", Physics, BlockShape.Stack, "pin with a hinge to {object}")
        { Inputs = [Obj("object")], Code = "AddHinge(Find({object}));", Description = "Pins this object at its middle so it swings around that point, joined to another object (empty = to the world). Turns on 'can turn'.",
          Execute = (c, a) => { var t = c.Resolve(a[0]); if (c.AddJoint<HingeJoint2D>(t) is not null && c.Body is { } rb) rb.CanRotate = true; } };
        yield return new("physics.addRope", Physics, BlockShape.Stack, "tie with a rope to {object} length {length}")
        { Inputs = [Obj("object", "Player"), Num("length")], Code = "AddRope(Find({object}), {length});", Description = "A rope from this object's middle to another object's middle: it can go slack but never longer. Length 0 = the distance now.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } t) { c.WarnOnce("rope-target", "A rope needs an object to tie to."); return; }
              if (c.AddJoint<DistanceJoint2D>(t) is { } j) { j.Rope = true; j.Length = (float)Math.Max(0, a[1].AsNumber()); }
          } };
        yield return new("physics.glueTo", Physics, BlockShape.Stack, "glue to {object}")
        { Inputs = [Obj("object")], Code = "AddFixedJoint(Find({object}));", Description = "Glues this object to another (empty = to the world) so they move and turn as one.",
          Execute = (c, a) => c.AddJoint<FixedJoint2D>(c.Resolve(a[0])) };
        yield return new("physics.removeJoints", Physics, BlockShape.Stack, "remove joints")
        { Code = "RemoveJoints();", Description = "Lets go of every hinge, rope and glue on this object.", Execute = (c, _) => c.RemoveJoints() };
        yield return new("physics.setMotor", Physics, BlockShape.Stack, "set motor speed to {speed}")
        { Inputs = [Num("speed", 90)], Code = "SetMotorSpeed({speed});", Description = "Turns on the motor of this object's hinges (degrees per second) and sliders (units per second). 0 holds it still.",
          Execute = (c, a) =>
          {
              float speed = (float)a[0].AsNumber();
              bool any = false;
              foreach (var j in c.Self.GetComponents<Joint2D>())
              {
                  if (j is HingeJoint2D h) { h.UseMotor = true; h.MotorSpeed = speed; any = true; }
                  else if (j is SliderJoint2D sl) { sl.UseMotor = true; sl.MotorSpeed = speed; any = true; }
              }
              if (!any) c.WarnOnce("motor", $"'{c.Self.Name}' has no hinge or slider, so 'set motor speed' does nothing.");
          } };
        yield return new("physics.jointBroken", Physics, BlockShape.Boolean, "joint broken?")
        { ReturnType = BlockType.Boolean, Code = "JointBroken", Description = "True when a joint on this object snapped because it was pulled harder than its break force.",
          Evaluate = (c, _) => B(c.Self.GetComponents<Joint2D>().Any(j => j.IsBroken)) };
        yield return new("physics.hingeAngle", Physics, BlockShape.Reporter, "hinge angle")
        { ReturnType = BlockType.Number, Code = "Hinge.CurrentAngle", Description = "How far this object's hinge has swung from where it started, in degrees.",
          Evaluate = (c, _) => N(c.Self.GetComponent<HingeJoint2D>()?.CurrentAngle ?? 0) };

        // Contacts: where and which way the hit came, in scripts started by a collision or touch
        yield return new("physics.hitDirectionX", Physics, BlockShape.Reporter, "hit direction x")
        { ReturnType = BlockType.Number, Code = "Contact.Normal.X", Description = "In a script started by a hit: which way the hit pushed this object (x part, -1..1). 0 elsewhere.",
          Evaluate = (c, _) => N(c.EventContact?.Normal.X ?? 0) };
        yield return new("physics.hitDirectionY", Physics, BlockShape.Reporter, "hit direction y")
        { ReturnType = BlockType.Number, Code = "Contact.Normal.Y", Description = "In a script started by a hit: which way the hit pushed this object (y part; 1 = landed on top of it). 0 elsewhere.",
          Evaluate = (c, _) => N(c.EventContact?.Normal.Y ?? 0) };
        yield return new("physics.hitPointX", Physics, BlockShape.Reporter, "hit point x")
        { ReturnType = BlockType.Number, Code = "Contact.Point.X", Description = "In a script started by a hit: where it happened (x). This object's x elsewhere.",
          Evaluate = (c, _) => N(c.EventContact?.Point.X ?? c.Position.X) };
        yield return new("physics.hitPointY", Physics, BlockShape.Reporter, "hit point y")
        { ReturnType = BlockType.Number, Code = "Contact.Point.Y", Description = "In a script started by a hit: where it happened (y). This object's y elsewhere.",
          Evaluate = (c, _) => N(c.EventContact?.Point.Y ?? c.Position.Y) };
        yield return new("physics.hitSpeed", Physics, BlockShape.Reporter, "hit speed")
        { ReturnType = BlockType.Number, Code = "Contact.RelativeVelocity.Length()", Description = "In a script started by a hit: how fast the two objects met. 0 elsewhere.",
          Evaluate = (c, _) => N(c.EventContact?.RelativeVelocity.Length() ?? 0) };

        // ---- Input --------------------------------------------------------------------------------------------------
        yield return new("input.keyHeld", BlockCategories.Input, BlockShape.Boolean, "key {key} held?")
        { Inputs = [KeyIn("key")], ReturnType = BlockType.Boolean, Code = "Input.IsKeyDown(Key.{key})",
          Evaluate = (c, a) => B(InputNames.TryParseKey(a[0].AsText(), out var k) && c.Input.IsKeyDown(k)) };
        yield return new("input.actionHeld", BlockCategories.Input, BlockShape.Boolean, "action {action} held?")
        { Inputs = [Txt("action", "Jump")], ReturnType = BlockType.Boolean, Code = "Input.IsActionDown({action})", Evaluate = (c, a) => B(c.Input.IsActionDown(a[0].AsText())) };
        yield return new("input.actionPressed", BlockCategories.Input, BlockShape.Boolean, "action {action} just pressed?")
        { Inputs = [Txt("action", "Jump")], ReturnType = BlockType.Boolean, Code = "Input.WasActionPressed({action})", Evaluate = (c, a) => B(c.Input.WasActionPressed(a[0].AsText())) };
        yield return new("input.axis", BlockCategories.Input, BlockShape.Reporter, "axis {axis}")
        { Inputs = [Txt("axis", "MoveX")], ReturnType = BlockType.Number, Code = "Input.GetAxis({axis})", Description = "-1..1 from Settings/input.json (keyboard or gamepad).",
          Evaluate = (c, a) => N(c.Input.GetAxis(a[0].AsText())) };
        yield return new("input.movementDirection", BlockCategories.Input, BlockShape.Reporter, "movement direction {axis}")
        { Inputs = [new BlockInput("axis", BlockType.Text, BlockValue.Text("x"), InputKind.Dropdown, ["x", "y"])], ReturnType = BlockType.Number,
          Code = "Input.GetAxis(\"Move\" + {axis})", Description = "MoveX or MoveY axis, -1..1.",
          Evaluate = (c, a) => N(c.Input.GetAxis(a[0].AsText().Equals("y", StringComparison.OrdinalIgnoreCase) ? "MoveY" : "MoveX")) };
        yield return new("input.mouseDown", BlockCategories.Input, BlockShape.Boolean, "mouse down?")
        { ReturnType = BlockType.Boolean, Code = "Input.IsMouseDown(MouseButton.Left)", Evaluate = (c, _) => B(c.Input.IsMouseDown(MouseButton.Left)) };
        yield return new("input.mouseX", BlockCategories.Input, BlockShape.Reporter, "mouse x") { ReturnType = BlockType.Number, Code = "MouseWorld.X", Evaluate = (c, _) => N(c.MouseWorld.X) };
        yield return new("input.mouseY", BlockCategories.Input, BlockShape.Reporter, "mouse y") { ReturnType = BlockType.Number, Code = "MouseWorld.Y", Evaluate = (c, _) => N(c.MouseWorld.Y) };

        // ---- 2D graphics --------------------------------------------------------------------------------------------
        yield return new("graphics.show", Graphics2D, BlockShape.Stack, "show") { Code = "Show();", Description = "Shows this object's sprite, 3D shape, text or screen element.", Execute = (c, _) => { if (c.Sprite is { } s) s.Visible = true; if (c.Mesh is { } m) m.Visible = true; if (c.Text is { } t) t.Visible = true; if (c.Self.GetComponent<UI.UiElement>() is { } u) u.Visible = true; } };
        yield return new("graphics.hide", Graphics2D, BlockShape.Stack, "hide") { Code = "Hide();", Description = "Hides this object's sprite, 3D shape, text or screen element.", Execute = (c, _) => { if (c.Sprite is { } s) s.Visible = false; if (c.Mesh is { } m) m.Visible = false; if (c.Text is { } t) t.Visible = false; if (c.Self.GetComponent<UI.UiElement>() is { } u) u.Visible = false; } };
        yield return new("graphics.setColor", Graphics2D, BlockShape.Stack, "set color to {color}")
        { Inputs = [Txt("color", "#FFFFFF")], Code = "Sprite.Color = Color.Parse({color});", Description = "\"#RRGGBB\" or \"#RRGGBBAA\". A 3D shape is tinted: its material's color is mixed with this one.",
          Execute = (c, a) => { if (c.Sprite is null && c.Mesh is null) return; if (Color.TryParse(a[0].AsText(), out var col)) { if (c.Sprite is { } s) s.Color = col; if (c.Mesh is { } m) m.Color = col; } else c.WarnOnce("color:" + a[0].AsText(), $"\"{a[0].AsText()}\" is not a color; use \"#RRGGBB\"."); } };
        yield return new("graphics.setOpacity", Graphics2D, BlockShape.Stack, "set opacity to {percent} %")
        { Inputs = [Num("percent", 100)], Code = "Sprite.Color = Sprite.Color with { A = {percent} / 100f };", Description = "0 is invisible, 50 is like colored glass, 100 is solid. Works for a picture and for a 3D shape.",
          Execute = (c, a) =>
          {
              float solid = (float)Math.Clamp(a[0].AsNumber() / 100, 0, 1);
              if (float.IsNaN(solid)) return;
              if (c.Sprite is { } s) s.Color = s.Color with { A = solid };
              if (c.Mesh is { } m) m.Color = m.Color with { A = solid };
          } };
        yield return new("graphics.setSize", Graphics2D, BlockShape.Stack, "make the picture {width} wide and {height} high")
        { Inputs = [Num("width", 1), Num("height", 1)], Code = "Sprite.Size = new Vector2({width}, {height});", Description = "Stretches this object's picture, in units, e.g. for a laser or a rope. \"Set scale\" keeps the shape instead.",
          Execute = (c, a) => { if (c.Sprite is { } s) s.Size = new Vector2((float)Math.Clamp(a[0].AsNumber(), 0, 1e5), (float)Math.Clamp(a[1].AsNumber(), 0, 1e5)); } };
        yield return new("graphics.setFrame", Graphics2D, BlockShape.Stack, "switch to frame {frame}")
        { Inputs = [Num("frame")], Code = "Sprite.Frame = {frame};", Execute = (c, a) => { if (c.Sprite is { } s) s.Frame = Math.Max(-1, (int)a[0].AsNumber()); } };
        yield return new("graphics.nextFrame", Graphics2D, BlockShape.Stack, "change frame by {amount}")
        { Inputs = [Num("amount", 1)], Code = "Sprite.Frame += {amount};", Execute = (c, a) => { if (c.Sprite is { } s) s.Frame = Math.Max(0, s.Frame + (int)a[0].AsNumber()); } };
        yield return new("graphics.faceLeft", Graphics2D, BlockShape.Stack, "face {direction}")
        { Inputs = [new BlockInput("direction", BlockType.Text, BlockValue.Text("left"), InputKind.Dropdown, ["left", "right"])], Code = "Sprite.FlipX = {direction} == \"left\";",
          Execute = (c, a) => { if (c.Sprite is { } s) s.FlipX = a[0].AsText().Equals("left", StringComparison.OrdinalIgnoreCase); } };
        yield return new("graphics.setLayer", Graphics2D, BlockShape.Stack, "set draw order to {order}")
        { Inputs = [Num("order")], Code = "Sprite.Order = {order};", Execute = (c, a) => { if (c.Sprite is { } s) s.Order = (int)a[0].AsNumber(); } };
        yield return new("graphics.frame", Graphics2D, BlockShape.Reporter, "frame") { ReturnType = BlockType.Number, Code = "Sprite.Frame", Evaluate = (c, _) => N(c.Sprite?.Frame ?? -1) };

        // ---- Animation ----------------------------------------------------------------------------------------------
        yield return new("animation.whenEvent", BlockCategories.Animation, BlockShape.Hat, "when animation reaches {event}")
        { Event = HatEvent.AnimationEvent, Inputs = [new("event", BlockType.Text, BlockValue.Text("step"), Suggest: BlockSuggestion.AnimationEvent)], Code = "void OnAnimationEvent_{event}()",
          Description = "Runs when this object's animation shows a frame with this event, such as a footstep. Add events to frames in the Animation workspace. A running copy restarts." };
        yield return new("animation.whenFinished", BlockCategories.Animation, BlockShape.Hat, "when animation {clip} is over")
        { Event = HatEvent.AnimationFinished, Inputs = [Clip("")], Code = "void OnAnimationFinished_{clip}()",
          Description = "Runs when this object's animation ends. Animations that repeat never end, unless they were played once. Leave it empty for any animation." };
        yield return new("animation.play", BlockCategories.Animation, BlockShape.Stack, "play animation {clip}")
        { Inputs = [Clip()], Code = "Animator.Play({clip});", Description = "Plays an animation on this object: one from the Animation workspace, or one of its 3D model. It goes on if it is already playing. Needs a SpriteAnimator, or a ModelAnimator for a 3D model. Animations of 3D models repeat.",
          Execute = (c, a) => c.Animator?.Play(a[0].AsText()) };
        yield return new("animation.restart", BlockCategories.Animation, BlockShape.Stack, "play animation {clip} from the start")
        { Inputs = [Clip()], Code = "Animator.Play({clip}, restart: true);", Execute = (c, a) => c.Animator?.Play(a[0].AsText(), restart: true) };
        yield return new("animation.playOnce", BlockCategories.Animation, BlockShape.Stack, "play animation {clip} once")
        { Inputs = [Clip()], Code = "Animator.Play({clip}, restart: true, once: true);",
          Description = "Plays an animation from the start and stops at its end, also when it normally repeats. The script goes on at once. \"When animation is over\" runs at the end.",
          Execute = (c, a) => c.Animator?.Play(a[0].AsText(), restart: true, once: true) };
        yield return new("animation.playUntilDone", BlockCategories.Animation, BlockShape.Stack, "play animation {clip} until done")
        { Inputs = [Clip()], Code = "yield return Animator.PlayUntilDone({clip});",
          Description = "Plays an animation from the start and waits until it was shown once. An animation that repeats goes on playing afterwards. One of a 3D model stops in its last pose.",
          Execute = (c, a) => { if (c.Animator is { } an) an.Play(a[0].AsText(), restart: true, once: an is ModelAnimator); },
          WaitWhile = (c, a) => c.Animator is { IsPlaying: true, Rounds: 0 } an && an.IsCurrent(a[0].AsText()) };
        yield return new("animation.stop", BlockCategories.Animation, BlockShape.Stack, "stop animation") { Code = "Animator.Stop();", Execute = (c, _) => c.Animator?.Stop() };
        yield return new("animation.setSpeed", BlockCategories.Animation, BlockShape.Stack, "set animation speed to {speed}")
        { Inputs = [Num("speed", 1)], Code = "Animator.Speed = {speed};", Execute = (c, a) => { if (c.Animator is { } an) an.Speed = (float)Math.Max(0, a[0].AsNumber()); } };
        yield return new("animation.setBlend", BlockCategories.Animation, BlockShape.Stack, "change 3D animations smoothly in {seconds} seconds")
        { Inputs = [Num("seconds", 0.2)], Code = "ModelAnimator.BlendSeconds = {seconds};",
          Description = "How long one animation of a 3D model takes to change into the next, such as from standing to walking. 0 changes at once.",
          Execute = (c, a) =>
          {
              if (c.Self.GetComponent<ModelAnimator>() is { } an) an.BlendSeconds = (float)Math.Clamp(a[0].AsNumber(), 0, 10);
              else c.WarnOnce("blend", $"'{c.Self.Name}' has no ModelAnimator, so its animations can't change smoothly.");
          } };
        yield return new("animation.progress", BlockCategories.Animation, BlockShape.Reporter, "animation progress in %")
        { ReturnType = BlockType.Number, Code = "(Animator.Progress * 100)", Description = "How much of the animation was shown, from 0 to 100. For example, a sword can hit when more than half of its swing is over.",
          Evaluate = (c, _) => N((c.Animator?.Progress ?? 0) * 100) };
        yield return new("animation.isPlaying", BlockCategories.Animation, BlockShape.Boolean, "animation playing?")
        { ReturnType = BlockType.Boolean, Code = "Animator.IsPlaying", Evaluate = (c, _) => B(c.Animator?.IsPlaying == true) };
        yield return new("animation.frame", BlockCategories.Animation, BlockShape.Reporter, "animation frame number")
        { ReturnType = BlockType.Number, Code = "(Animator.CurrentStep + 1)", Description = "Which frame of the animation is shown now. The first one is 1, and 0 means no animation.",
          Evaluate = (c, _) => BlockValue.Number(c.Self.GetComponent<SpriteAnimator>() is { } an ? an.CurrentStep + 1 : 0) };
        yield return new("animation.current", BlockCategories.Animation, BlockShape.Reporter, "current animation")
        { ReturnType = BlockType.Text, Code = "Animator.CurrentClipId", Evaluate = (c, _) => BlockValue.Text(c.Animator?.CurrentClipId ?? "") };

        // ---- Scene management ---------------------------------------------------------------------------------------
        yield return new("scene.spawnCopy", Scene, BlockShape.Stack, "spawn a copy of {object} at x {x} y {y}")
        { Inputs = [Obj("object", "Bullet"), Num("x"), Num("y")], Code = "Spawn(Find({object}), {x}, {y});", Description = "Copies the object (with its children). Copies run \"when I start as a copy\".",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o) c.SpawnCopy(o, new Vector2((float)a[1].AsNumber(), (float)a[2].AsNumber())); } };
        yield return new("scene.spawnPrefab", Scene, BlockShape.Stack, "add prefab {prefab} at x {x} y {y}")
        { Inputs = [new("prefab", BlockType.Text, BlockValue.Text("Enemy")), Num("x"), Num("y")], Code = "Prefab.Spawn(Scene, {prefab}, {x}, {y});",
          Description = "Adds a new copy of a prefab from your project at this place. Write the prefab's name. Its block scripts start like at the start of the game.",
          Execute = (c, a) => c.SpawnPrefab(a[0].AsText(), new Vector3((float)a[1].AsNumber(), (float)a[2].AsNumber(), float.NaN)) };
        yield return new("scene.destroySelf", Scene, BlockShape.Cap, "delete this object") { Code = "Destroy(Self);", Execute = (c, _) => c.DestroySelf() };
        yield return new("scene.setActive", Scene, BlockShape.Stack, "set {object} active {active}")
        { Inputs = [Obj("object", "Door"), Bool("active", true)], Code = "Find({object}).Active = {active};", Description = "Shows/enables or hides/disables another object (and its children).",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o) o.Active = a[1].AsBool(); } };
        yield return new("scene.setTimeScale", Scene, BlockShape.Stack, "set game speed to {scale}")
        { Inputs = [Num("scale", 1)], Code = "Time.TimeScale = {scale};", Description = "1 = normal, 0 = paused, 0.5 = slow motion.",
          Execute = (c, a) => { if (c.Game is { } g) g.Time.TimeScale = (float)Math.Clamp(a[0].AsNumber(), 0, 64); } };
        yield return new("scene.timeScale", Scene, BlockShape.Reporter, "game speed")
        { ReturnType = BlockType.Number, Code = "Time.TimeScale", Description = "1 = normal, 0 = paused.", Evaluate = (c, _) => N(c.Game?.Time.TimeScale ?? 1) };
        yield return new("scene.frameTime", Scene, BlockShape.Reporter, "seconds since last frame")
        { ReturnType = BlockType.Number, Code = "Time.DeltaTime", Description = "A small number, about 0.017. Multiply a speed by it, so that things move equally fast on every computer. It is 0 while the game is paused.",
          Evaluate = (c, _) => N(c.Game?.Time.DeltaTime ?? 0) };
        yield return new("scene.timer", Scene, BlockShape.Reporter, "timer") { ReturnType = BlockType.Number, Code = "Time.Time", Description = "Seconds since the scene started.", Evaluate = (c, _) => N(c.Game?.Time.Time ?? 0) };
        yield return new("scene.myName", Scene, BlockShape.Reporter, "my name") { ReturnType = BlockType.Text, Code = "Self.Name", Evaluate = (c, _) => BlockValue.Text(c.Self.Name) };
        yield return new("scene.objectExists", Scene, BlockShape.Boolean, "{object} exists?")
        { Inputs = [Obj("object", "Enemy")], ReturnType = BlockType.Boolean, Code = "Find({object}) != null", Description = "Yes when the object is in the scene and switched on.", Evaluate = (c, a) => B(c.Resolve(a[0]) is { Active: true }) };

        // ---- Functions ----------------------------------------------------------------------------------------------
        yield return new("functions.call", Functions, BlockShape.Stack, "{function}")
        { Control = BlockControl.CallFunction, Description = "Runs a custom block defined in this script's \"functions\". As a value, its result." };
        yield return new("functions.return", Functions, BlockShape.Cap, "return {value}")
        { Control = BlockControl.Return, Inputs = [Any("value", "0")], Description = "Ends the custom block and gives its result." };
        yield return new("functions.parameter", Functions, BlockShape.Reporter, "{parameter}")
        { Control = BlockControl.GetParameter, ReturnType = BlockType.Any };

        // ---- Debug --------------------------------------------------------------------------------------------------
        yield return new("debug.log", Debug, BlockShape.Stack, "print {text}")
        { Inputs = [Any("text", "Hello!")], Code = "Log({text});", Description = "Writes to the console (editor Console tab / CLI output).",
          Execute = (c, a) => Debugging.Log.Info("script", $"{c.Self.Name}: {a[0].AsText()}") };
    }
}
