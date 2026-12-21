using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Runs block scripts headless: a scene, real input/physics services and a SceneRunner.</summary>
internal sealed class BlockHarness
{
    public const float Dt = 1f / 60f;
    public readonly Scene Scene = new("Test");
    public readonly InputState Keys = new();
    public readonly GameServices Services;
    public readonly VisualScriptLibrary Library = new();
    private SceneRunner? _runner;

    public BlockHarness()
    {
        Services = new GameServices(new ActionInput(Keys, InputMap.CreateDefault()));
        Services.Register(Library);
    }

    public static BlockScriptDocument Parse(string json)
    {
        var issues = new IssueList();
        var doc = BlockScriptDocument.Deserialize(json, issues);
        Assert.True(doc is not null && !issues.HasErrors, string.Join("\n", issues.Items));
        return doc!;
    }

    /// <summary>Creates an object running the script (id must be unique).</summary>
    public (GameObject Obj, VisualScript Script) Spawn(string name, string json, Vector2 pos = default)
    {
        var doc = Parse(json);
        if (Library.Get(doc.Id) is null) Library.Add(doc);
        var compiled = Library.GetCompiled(doc.Id)!;
        Assert.False(compiled.HasErrors, string.Join("\n", compiled.Issues));
        var o = Scene.CreateObject(name);
        o.Transform!.Position = new Vector3(pos, 0);
        var vs = o.AddComponent(new VisualScript { Script = new Core.AssetRef(doc.Id) });
        return (o, vs);
    }

    public void WithPhysics() => Services.Physics2D = new PhysicsWorld2D(Scene, new Vector2(0, -20));

    public void Frames(int n, Action<int>? before = null)
    {
        _runner ??= new SceneRunner(Scene, Services);
        for (int i = 0; i < n; i++)
        {
            before?.Invoke(i);
            _runner.Update(Dt);
            Keys.NextFrame();
        }
    }

    public static string Script(string body, string variables = "[]", string functions = "[]", string id = "s", string evt = "{ \"block\": \"events.whenGameStarts\" }") => $$"""
        { "formatVersion": 1, "id": "{{id}}", "name": "Test Script", "variables": {{variables}}, "functions": {{functions}},
          "scripts": [ { "id": "main", "event": {{evt}}, "body": {{body}} } ] }
        """;
}

public class VisualScriptingExecutionTests
{
    [Fact]
    public void Variables_Math_IfElse()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "health", "value": 100 } },
              { "block": "variables.change", "inputs": { "variable": "health", "amount": { "block": "math.multiply", "inputs": { "a": -2, "b": 5 } } } },
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "var": "health" }, "b": 95 } } },
                "branches": { "then": [ { "block": "variables.set", "inputs": { "variable": "state", "value": "hurt" } } ],
                              "else": [ { "block": "variables.set", "inputs": { "variable": "state", "value": "fine" } } ] } } ]
            """, """[ { "name": "health", "default": 0 }, { "name": "state", "default": "" } ]"""));
        h.Frames(1);
        Assert.Equal(90, vs.GetVariable("health").AsNumber());
        Assert.Equal("hurt", vs.GetVariable("state").AsText()); // 90 < 95
    }

    [Fact]
    public void Repeat_TakesOneFramePerRepeat_ForeverRunsEveryFrame()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", """
            { "formatVersion": 1, "id": "loops", "variables": [ { "name": "r", "default": 0 }, { "name": "f", "default": 0 } ],
              "scripts": [
                { "id": "a", "event": { "block": "events.whenGameStarts" }, "body": [ { "block": "logic.repeat", "inputs": { "times": 5 }, "branches": { "body": [ { "block": "variables.change", "inputs": { "variable": "r" } } ] } } ] },
                { "id": "b", "event": { "block": "events.whenGameStarts" }, "body": [ { "block": "logic.forever", "branches": { "body": [ { "block": "variables.change", "inputs": { "variable": "f" } } ] } } ] } ] }
            """);
        h.Frames(3);
        Assert.Equal(3, vs.GetVariable("r").AsNumber());
        Assert.Equal(3, vs.GetVariable("f").AsNumber());
        h.Frames(10);
        Assert.Equal(5, vs.GetVariable("r").AsNumber());
        Assert.Equal(13, vs.GetVariable("f").AsNumber());
    }

    [Fact]
    public void Wait_PausesForGameTime()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "step", "value": 1 } },
              { "block": "logic.wait", "inputs": { "seconds": 0.5 } },
              { "block": "variables.set", "inputs": { "variable": "step", "value": 2 } } ]
            """, """[ { "name": "step" } ]"""));
        h.Frames(20);
        Assert.Equal(1, vs.GetVariable("step").AsNumber());
        h.Frames(15);
        Assert.Equal(2, vs.GetVariable("step").AsNumber());
    }

    [Fact]
    public void CustomBlocks_WithParameters_ReturnValues_AndRecursion()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "result", "value": { "block": "functions.call", "function": "factorial", "inputs": { "n": 5 } } } },
              { "block": "functions.call", "function": "Deal Damage", "inputs": { "amount": 7 } } ]
            """, """[ { "name": "result" }, { "name": "health", "default": 50 } ]""", """
            [ { "name": "factorial", "params": [ { "name": "n", "type": "number" } ], "returns": "number",
                "body": [ { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "param": "n" }, "b": 2 } } },
                            "branches": { "then": [ { "block": "functions.return", "inputs": { "value": 1 } } ] } },
                          { "block": "functions.return", "inputs": { "value": { "block": "math.multiply", "inputs": { "a": { "param": "n" },
                              "b": { "block": "functions.call", "function": "factorial", "inputs": { "n": { "block": "math.subtract", "inputs": { "a": { "param": "n" }, "b": 1 } } } } } } } } ] },
              { "name": "Deal Damage", "params": [ { "name": "amount", "type": "number" } ],
                "body": [ { "block": "variables.change", "inputs": { "variable": "health", "amount": { "block": "math.multiply", "inputs": { "a": { "param": "amount" }, "b": -1 } } } } ] } ]
            """));
        h.Frames(2);
        Assert.Equal(120, vs.GetVariable("result").AsNumber());
        Assert.Equal(43, vs.GetVariable("health").AsNumber());
    }

    [Fact]
    public void RunawayInstantLoop_IsStoppedWithAnError_GameKeepsRunning()
    {
        var h = new BlockHarness();
        var errors = new List<string>();
        var thread = Environment.CurrentManagedThreadId;
        void Sink(Debugging.LogEntry e) { if (e.Level == Debugging.LogLevel.Error && Environment.CurrentManagedThreadId == thread) lock (errors) errors.Add(e.Message); }
        Debugging.Log.Logged += Sink;
        try
        {
            var (_, vs) = h.Spawn("A", BlockHarness.Script("""
                [ { "block": "functions.call", "function": "spin" }, { "block": "variables.set", "inputs": { "variable": "after", "value": 1 } } ]
                """, """[ { "name": "after" } ]""", """
                [ { "name": "spin", "instant": true, "body": [ { "block": "logic.repeat", "inputs": { "times": 1e9 } } ] } ]
                """));
            h.Frames(2);
            Assert.Equal(0, vs.GetVariable("after").AsNumber());
            Assert.Contains(errors, e => e.Contains("without waiting"));
        }
        finally { Debugging.Log.Logged -= Sink; }
    }

    [Fact]
    public void Stop_EndsOnlyThisScript()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "x", "value": 1 } }, { "block": "logic.stop" } ]
            """, """[ { "name": "x" } ]"""));
        h.Frames(2);
        Assert.Equal(1, vs.GetVariable("x").AsNumber());
        Assert.Equal(0, vs.RunningCount);
    }

    [Fact]
    public void Movement_And_Transform_Blocks_MoveTheObject()
    {
        var h = new BlockHarness();
        var (obj, _) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "movement.goTo", "inputs": { "x": 2, "y": 3 } },
              { "block": "movement.moveBy", "inputs": { "dx": 1, "dy": -1 } },
              { "block": "transform.rotateBy", "inputs": { "degrees": 30 } },
              { "block": "transform.setScale", "inputs": { "scale": 2 } } ]
            """));
        h.Frames(1);
        Assert.Equal(new Vector3(3, 2, 0), obj.Transform!.Position);
        Assert.Equal(30, obj.Transform.Rotation.Z, 3);
        Assert.Equal(2, obj.Transform.Scale.X);
    }

    [Fact]
    public void KeyPressedHat_FiresOnEachPress()
    {
        var h = new BlockHarness();
        var (_, vs) = h.Spawn("A", BlockHarness.Script("""[ { "block": "variables.change", "inputs": { "variable": "jumps" } } ]""",
            """[ { "name": "jumps" } ]""", evt: """{ "block": "events.whenKeyPressed", "inputs": { "key": "space" } }"""));
        h.Frames(10, i => { if (i is 2 or 6) h.Keys.SetKey(Key.Space, true); if (i is 3 or 7) h.Keys.SetKey(Key.Space, false); });
        Assert.Equal(2, vs.GetVariable("jumps").AsNumber());
    }

    [Fact]
    public void BroadcastAndReceive_WorksAcrossObjects()
    {
        var h = new BlockHarness();
        h.Spawn("Sender", BlockHarness.Script("""[ { "block": "events.broadcast", "inputs": { "message": "door open" } } ]""", id: "sender"));
        var (door, _) = h.Spawn("Door", BlockHarness.Script("""[ { "block": "scene.setActive", "inputs": { "object": "Door", "active": false } } ]""",
            id: "door", evt: """{ "block": "events.whenMessage", "inputs": { "message": "Door Open" } }"""));
        h.Frames(3);
        Assert.False(door.Active);
    }

    [Fact]
    public void CollisionHat_FiltersByTag_AndTouchingIsTracked()
    {
        var h = new BlockHarness();
        h.WithPhysics();
        var (ball, vs) = h.Spawn("Ball", """
            { "formatVersion": 1, "id": "ball", "variables": [ { "name": "hits" }, { "name": "touching" } ],
              "scripts": [
                { "id": "a", "event": { "block": "events.whenCollision", "inputs": { "tag": "Floor" } }, "body": [ { "block": "variables.change", "inputs": { "variable": "hits" } } ] },
                { "id": "b", "event": { "block": "events.whenGameStarts" }, "body": [ { "block": "logic.forever", "branches": { "body": [
                    { "block": "variables.set", "inputs": { "variable": "touching", "value": { "block": "physics.isTouching", "inputs": { "tag": "Floor" } } } } ] } } ] } ] }
            """, new Vector2(0, 2));
        ball.AddComponent(new Rigidbody2D());
        ball.AddComponent(new BoxCollider2D());
        var floor = h.Scene.CreateObject("Floor");
        floor.Tag = "Floor";
        floor.AddComponent(new BoxCollider2D { Size = new Vector2(10, 1) });
        h.Frames(90);
        Assert.Equal(1, vs.GetVariable("hits").AsNumber());
        Assert.True(vs.GetVariable("touching").AsBool());
    }

    [Fact]
    public void CollisionScript_KnowsWhichWayAndWhereItWasHit()
    {
        var h = new BlockHarness();
        h.WithPhysics();
        var (ball, vs) = h.Spawn("Ball", """
            { "formatVersion": 1, "id": "ball", "variables": [ { "name": "dy" }, { "name": "py" }, { "name": "speed" } ],
              "scripts": [
                { "id": "a", "event": { "block": "events.whenCollision", "inputs": { "tag": "Floor" } }, "body": [
                  { "block": "variables.set", "inputs": { "variable": "dy", "value": { "block": "physics.hitDirectionY" } } },
                  { "block": "variables.set", "inputs": { "variable": "py", "value": { "block": "physics.hitPointY" } } },
                  { "block": "variables.set", "inputs": { "variable": "speed", "value": { "block": "physics.hitSpeed" } } } ] } ] }
            """, new Vector2(0, 2));
        ball.AddComponent(new Rigidbody2D());
        ball.AddComponent(new BoxCollider2D());
        var floor = h.Scene.CreateObject("Floor");
        floor.Tag = "Floor";
        floor.AddComponent(new BoxCollider2D { Size = new Vector2(10, 1) });
        h.Frames(90);
        Assert.Equal(1, vs.GetVariable("dy").AsNumber(), 3);       // pushed straight up: it landed on top
        Assert.InRange(vs.GetVariable("py").AsNumber(), 0.4, 0.6); // on the floor's top surface
        Assert.True(vs.GetVariable("speed").AsNumber() > 1);
    }

    [Fact]
    public void JointBlocks_PinAndLetGo()
    {
        var h = new BlockHarness();
        h.WithPhysics();
        var (bar, vs) = h.Spawn("Bar", BlockHarness.Script("""
            [ { "block": "physics.addHinge", "inputs": { "object": "" } },
              { "block": "physics.setMotor", "inputs": { "speed": 90 } } ]
            """, id: "bar"), new Vector2(0, 5));
        bar.AddComponent(new Rigidbody2D { GravityScale = 0 });
        bar.AddComponent(new BoxCollider2D { Size = new Vector2(2, 0.2f) });
        h.Frames(61);
        var hinge = bar.GetComponent<HingeJoint2D>();
        Assert.NotNull(hinge);
        Assert.True(bar.GetComponent<Rigidbody2D>()!.CanRotate);
        Assert.InRange(bar.Transform!.Rotation.Z, 80f, 95f); // the motor turned it a quarter turn in a second
        Assert.Equal(0f, bar.Transform.Position.Y - 5, 2);
    }

    [Fact]
    public void OneWayBlocks_MakeAPlatformAndDropThroughIt()
    {
        var h = new BlockHarness();
        h.WithPhysics();
        var (ground, _) = h.Spawn("Ground", BlockHarness.Script("[]", id: "ground"), new Vector2(0, 0));
        ground.AddComponent(new BoxCollider2D { Size = new Vector2(20, 1) });
        var (shelf, _) = h.Spawn("Shelf", BlockHarness.Script("""[ { "block": "physics.setOneWay", "inputs": { "on": true } } ]""", id: "shelf"), new Vector2(0, 3));
        shelf.AddComponent(new BoxCollider2D { Size = new Vector2(6, 0.4f) });
        var (player, _) = h.Spawn("Player", BlockHarness.Script("""
            [ { "block": "logic.wait", "inputs": { "seconds": 3 } },
              { "block": "physics.dropThrough" } ]
            """, id: "player"), new Vector2(0, 1));
        player.AddComponent(new Rigidbody2D());
        player.AddComponent(new BoxCollider2D { Size = Vector2.One });
        h.Frames(10);
        Assert.True(shelf.GetComponent<BoxCollider2D>()!.OneWay);
        player.GetComponent<Rigidbody2D>()!.Velocity = new Vector2(0, 14); // jump up through the shelf
        h.Frames(120);
        Assert.Equal(3.7f, player.Transform!.Position.Y, 1);  // standing on it
        h.Frames(120);
        Assert.Equal(1.0f, player.Transform.Position.Y, 1);    // dropped back down to the ground
    }

    [Fact]
    public void SpawnCopy_RunsCopyHat_NotGameStart()
    {
        var h = new BlockHarness();
        h.Spawn("Spawner", BlockHarness.Script("""[ { "block": "scene.spawnCopy", "inputs": { "object": "Bullet", "x": 5, "y": 1 } } ]""", id: "spawner"));
        var bulletJson = """
            { "formatVersion": 1, "id": "bullet", "variables": [ { "name": "copy" } ],
              "scripts": [ { "id": "c", "event": { "block": "events.whenCreatedAsCopy" }, "body": [ { "block": "movement.changeX", "inputs": { "dx": 1 } } ] } ] }
            """;
        var (bullet, _) = h.Spawn("Bullet", bulletJson);
        h.Frames(3);
        var copies = h.Scene.Objects.Where(o => o.Name.StartsWith("Bullet") && o != bullet).ToList();
        Assert.Single(copies);
        Assert.Equal(6, copies[0].Transform!.Position.X, 3); // placed at x=5, then its copy script moved it by 1
        Assert.Equal(0, bullet.Transform!.Position.X);        // the original never runs the copy hat
    }

    [Fact]
    public void RuntimeError_StopsTheScript_WithItsBlockPath()
    {
        var h = new BlockHarness();
        var errors = new List<string>();
        var thread = Environment.CurrentManagedThreadId;
        void Sink(Debugging.LogEntry e) { if (e.Level == Debugging.LogLevel.Error && Environment.CurrentManagedThreadId == thread) lock (errors) errors.Add(e.Message); }
        Debugging.Log.Logged += Sink;
        try
        {
            h.Spawn("A", BlockHarness.Script("""[ { "block": "functions.call", "function": "boom", "inputs": {} } ]""",
                functions: """[ { "name": "boom", "instant": true, "body": [ { "block": "functions.call", "function": "boom" } ] } ]"""));
            h.Frames(1);
            Assert.Contains(errors, e => e.Contains("levels deep"));
        }
        finally { Debugging.Log.Logged -= Sink; }
    }
}

public class VisualScriptingValidationTests
{
    private static IReadOnlyList<ValidationIssue> Compile(string json)
    {
        var issues = new IssueList();
        var doc = BlockScriptDocument.Deserialize(json, issues);
        if (doc is null) return issues.Items;
        BlockCompiler.Compile(doc, issues);
        return issues.Items;
    }

    [Fact]
    public void UnknownBlock_SuggestsTheClosestId()
    {
        var issues = Compile(BlockHarness.Script("""[ { "block": "movement.moveby" } ]"""));
        var i = Assertions.HasIssue(issues, VisualScriptIssueCodes.UnknownBlock);
        Assert.Contains("movement.moveBy", i.Hint);
        Assert.Equal("scripts[0].body[0].block", i.JsonPath);
    }

    [Fact]
    public void WrongShapes_AreReported()
    {
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "math.add" } ]""")), VisualScriptIssueCodes.WrongShape);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "variables.set", "inputs": { "variable": "x", "value": { "block": "logic.wait" } } } ]""", """[ { "name": "x" } ]""")), VisualScriptIssueCodes.WrongShape);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "events.whenGameStarts" } ]""")), VisualScriptIssueCodes.WrongShape);
        Assertions.HasIssue(Compile(BlockHarness.Script("[]", evt: """{ "block": "movement.moveBy" }""")), VisualScriptIssueCodes.WrongShape);
    }

    [Fact]
    public void TypeMismatches_AreReported_WithPaths()
    {
        var issues = Compile(BlockHarness.Script("""[ { "block": "logic.if", "inputs": { "condition": 5 } }, { "block": "movement.moveBy", "inputs": { "dx": "fast" } } ]"""));
        Assert.Contains(issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.JsonPath == "scripts[0].body[0].inputs.condition");
        Assert.Contains(issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.JsonPath == "scripts[0].body[1].inputs.dx");

        var nested = Compile(BlockHarness.Script("""[ { "block": "logic.if", "inputs": { "condition": { "block": "math.add" } } } ]"""));
        Assert.Equal(IssueSeverity.Error, Assertions.HasIssue(nested, VisualScriptIssueCodes.TypeMismatch).Severity);
    }

    [Fact]
    public void UnknownVariable_FunctionAndParameter_AreReported()
    {
        var v = Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "variables.set", "inputs": { "variable": "helth", "value": 1 } } ]""", """[ { "name": "health" } ]""")), VisualScriptIssueCodes.UnknownVariable);
        Assert.Contains("health", v.Hint);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "functions.call", "function": "nope" } ]""")), VisualScriptIssueCodes.UnknownFunction);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "functions.call", "function": "f", "inputs": { "x": 1 } } ]""", functions: """[ { "name": "f" } ]""")), VisualScriptIssueCodes.UnknownParameter);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "debug.log", "inputs": { "text": { "param": "x" } } } ]""")), VisualScriptIssueCodes.OutsideFunction);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "functions.return", "inputs": { "value": 1 } } ]""")), VisualScriptIssueCodes.OutsideFunction);
    }

    [Fact]
    public void WaitInsideInstantOrValueFunction_IsAnError()
    {
        var issues = Compile(BlockHarness.Script("[]", functions: """
            [ { "name": "f", "returns": "number", "body": [ { "block": "logic.wait" }, { "block": "functions.return", "inputs": { "value": 1 } } ] },
              { "name": "g", "instant": true, "body": [ { "block": "logic.forever" } ] } ]
            """));
        Assert.Equal(2, issues.Count(i => i.Code == VisualScriptIssueCodes.WaitInInstant));
    }

    [Fact]
    public void Dropdown_Options_Duplicates_Unreachable_AndHatLiterals()
    {
        var key = Assertions.HasIssue(Compile(BlockHarness.Script("[]", evt: """{ "block": "events.whenKeyPressed", "inputs": { "key": "Spcae" } }""")), VisualScriptIssueCodes.InvalidOption);
        Assert.Contains("Space", key.Hint);
        Assertions.HasIssue(Compile(BlockHarness.Script("[]", """[ { "name": "x" }, { "name": "X" } ]""")), VisualScriptIssueCodes.DuplicateName);
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "logic.stop" }, { "block": "debug.log" } ]""")), VisualScriptIssueCodes.Unreachable).Severity);
        Assertions.HasIssue(Compile(BlockHarness.Script("[]", evt: """{ "block": "events.whenMessage", "inputs": { "message": { "block": "math.join" } } }""")), VisualScriptIssueCodes.HatInputNotLiteral);
        Assertions.HasIssue(Compile(BlockHarness.Script("""[ { "block": "graphics.faceLeft", "inputs": { "direction": "up" } } ]""")), VisualScriptIssueCodes.InvalidOption);
    }

    [Fact]
    public void StructuralErrors_HavePaths_AndLimitsHold()
    {
        var issues = new IssueList();
        // A stack without an event hat is a loose stack (the editor keeps blocks lying around): it loads, never runs, and is a warning.
        var loose = BlockScriptDocument.Deserialize("""{ "formatVersion": 1, "id": "x", "scripts": [ { "id": "a", "body": [ { "block": "debug.log" } ] } ] }""", issues);
        Assert.NotNull(loose);
        Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
        var compiled = BlockCompiler.Compile(loose!, new IssueList());
        Assert.Contains(compiled.Issues, i => i.Code == VisualScriptIssueCodes.MissingEvent && i.Severity == IssueSeverity.Warning);
        Assert.False(compiled.HasErrors);
        Assert.Empty(compiled.Stacks);

        // Absurd nesting is cut off instead of overflowing the stack.
        var deep = new System.Text.StringBuilder();
        for (int i = 0; i < 80; i++) deep.Append("""{ "block": "logic.if", "branches": { "then": [ """);
        deep.Append("""{ "block": "debug.log" }""");
        for (int i = 0; i < 80; i++) deep.Append(" ] } }");
        issues = new IssueList();
        BlockScriptDocument.Deserialize(BlockHarness.Script($"[ {deep} ]"), issues); // must not throw or overflow
        Assert.Contains(issues.Items, i => i.Code is VisualScriptIssueCodes.TooLarge or IssueCodes.InvalidJson);
    }

    [Fact]
    public void Document_RoundTrips_Deterministically()
    {
        var json = BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "x", "value": { "block": "math.add", "inputs": { "a": { "var": "x" }, "b": 1.5 } } } },
              { "block": "logic.if", "inputs": { "condition": true }, "branches": { "then": [ { "block": "debug.log", "inputs": { "text": "hi" } } ] }, "comment": "note" } ]
            """, """[ { "name": "x", "scope": "scene", "default": 2 } ]""", """[ { "name": "f", "params": [ { "name": "p", "type": "number" } ], "returns": "number", "body": [ { "block": "functions.return", "inputs": { "value": { "param": "p" } } } ] } ]""");
        var doc = BlockHarness.Parse(json);
        var text = doc.Serialize();
        var again = BlockHarness.Parse(text).Serialize();
        Assert.Equal(text, again);
        Assert.Contains("{ \"var\": \"x\" }".Replace(" ", ""), text.Replace(" ", "").Replace("\n", ""));
    }
}

public class VisualScriptingIntegrationTests
{
    [Fact]
    public void BuiltInCatalog_IsComplete_AndConsistent()
    {
        var all = BlockLibrary.Default.All;
        Assert.True(all.Count >= 80, $"only {all.Count} blocks");
        foreach (var cat in new[] { BlockCategories.Events, BlockCategories.Logic, BlockCategories.Movement, BlockCategories.Transform, BlockCategories.Variables,
                     BlockCategories.Mathematics, BlockCategories.Physics, BlockCategories.Input, BlockCategories.Graphics2D, BlockCategories.Animation,
                     BlockCategories.Scene, BlockCategories.Functions })
            Assert.Contains(all, b => b.Category == cat);
        foreach (var b in all)
        {
            foreach (var input in b.Inputs) Assert.Contains("{" + input.Name + "}", b.Label);
            if (b.Control == BlockControl.None && b.Event == HatEvent.None) Assert.False(string.IsNullOrEmpty(b.Code), $"{b.Id} has no code template");
        }
        Assert.Throws<InvalidOperationException>(() => BlockLibrary.Default.Register(all[0]));
    }

    [Fact]
    public void CodeView_ShowsReadableCSharp()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "Health", "value": 100 } },
              { "block": "variables.set", "inputs": { "variable": "Mana", "value": 50 } },
              { "block": "functions.call", "function": "Update Health UI" } ]
            """, """[ { "name": "Health", "default": 0 }, { "name": "Mana", "default": 0 } ]""", """[ { "name": "Update Health UI", "instant": true } ]"""));
        var code = BlockCodeGenerator.Generate(doc);
        Assert.Contains("void OnGameStart()", code);
        Assert.Contains("health = 100;", code);
        Assert.Contains("mana = 50;", code);
        Assert.Contains("UpdateHealthUI();", code);

        var waiting = BlockCodeGenerator.Generate(BlockHarness.Parse(BlockHarness.Script("""[ { "block": "logic.forever", "branches": { "body": [ { "block": "movement.changeX", "inputs": { "dx": 0.1 } } ] } } ]""")));
        Assert.Contains("IEnumerator OnGameStart()", waiting);
        Assert.Contains("while (true)", waiting);
        Assert.Contains("X += 0.1;", waiting);
        Assert.Contains("yield return null;", waiting);
    }

    [Fact]
    public void ProjectWithScripts_Validates_AndReportsScriptErrorsWithFile()
    {
        using var tmp = new TempDir();
        var p = ProjectCreator.Create(tmp.Path, "Game");
        tmp.File("Game/VisualScripts/Player.blocks.json", BlockHarness.Script("""[ { "block": "movement.changeX", "inputs": { "dx": 1 } } ]""", id: "player-script"));
        var scene = p.LoadScene(p.Settings.StartupScene!, new IssueList())!;
        scene.FindByName("Player")!.AddComponent(new VisualScript { Script = new Core.AssetRef("player-script") });
        p.SaveScene(scene);
        var report = ProjectValidator.Validate(p.RootPath);
        Assert.True(report.IsValid, string.Join("\n", report.Issues));

        tmp.File("Game/VisualScripts/Broken.blocks.json", BlockHarness.Script("""[ { "block": "movement.teleport" } ]""", id: "broken"));
        var bad = Assertions.HasIssue(ProjectValidator.Validate(p.RootPath).Issues, VisualScriptIssueCodes.UnknownBlock);
        Assert.Equal("VisualScripts/Broken.blocks.json", bad.File);

        scene.FindByName("Player")!.AddComponent(new VisualScript { Script = new Core.AssetRef("missing-script") });
        p.SaveScene(scene);
        Assertions.HasIssue(ProjectValidator.Validate(p.RootPath).Issues, IssueCodes.MissingAsset);
    }
}
