using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics3D;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>The marble template: a ball that really rolls, down ramps, past gates and a turnstile, over a jump and ice to the goal.</summary>
public static partial class ProjectTemplates
{
    private static ProjectTemplate MarbleRun { get; } = new("marble", "3D Marble Run", "Roll a marble down ramps, past moving gates and over the ice to the goal.",
        "Roll with WASD or the arrow keys and jump with Space. Get past the gates and the turnstile, take the purple pad over the gap and reach the green goal. "
        + "Collect up to 6 stars on the way. After a fall you go on from the last blue plate. Press R to start again.",
        Marbles, new Dictionary<string, string>
        {
            ["Marble"] = MarbleScript, ["Star3D"] = Star3DScript, ["Gate"] = GateScript, ["Turnstile"] = TurnstileScript, ["JumpPad"] = JumpPadScript, ["Finish"] = FinishScript,
        })
    {
        Materials =
        [
            new() { Id = "mat-track", Name = "Track", BaseColor = Color.Parse("#6F8296"), Roughness = 0.9f },
            new() { Id = "mat-rail", Name = "Rail", BaseColor = Color.Parse("#344456"), Roughness = 0.6f },
            new() { Id = "mat-marble", Name = "Marble", BaseColor = Teal, Metallic = 0.2f, Roughness = 0.2f },
            new() { Id = "mat-dot", Name = "Dot", BaseColor = Color.Parse("#EDF2F5"), Roughness = 0.3f },
            new() { Id = "mat-star", Name = "Star", BaseColor = Amber, Roughness = 0.3f, Emissive = Color.Parse("#6B4A14") },
            new() { Id = "mat-gate", Name = "Gate", BaseColor = Red, Roughness = 0.4f },
            new() { Id = "mat-pad", Name = "Pad", BaseColor = Purple, Roughness = 0.4f, Emissive = Color.Parse("#4A3A78") },
            new() { Id = "mat-ice", Name = "Ice", BaseColor = Color.Parse("#BFE6F2"), Roughness = 0.08f },
            new() { Id = "mat-wood", Name = "Wood", BaseColor = Color.Parse("#B98A56"), Roughness = 0.9f },
            new() { Id = "mat-plate", Name = "Plate", BaseColor = Color.Parse("#4C8DFF"), Roughness = 0.4f, Emissive = Color.Parse("#16305E") },
            new() { Id = "mat-finish", Name = "Finish", BaseColor = Color.Parse("#FFFFFF"), Roughness = 0.4f },
        ],
    };

    /// <summary>A piece of track whose top goes from one height to another, with a rail on both sides when asked for.</summary>
    private static GameObject Track(Scene scene, string name, float fromY, float fromZ, float toY, float toZ, float width, bool rails, string material = "mat-track", float friction = 0.8f)
    {
        const float Thick = 0.5f, RailWidth = 0.3f, RailHeight = 0.7f;
        float down = fromY - toY, along = fromZ - toZ, length = MathF.Sqrt(down * down + along * along);
        var turn = new Vector3(-MathF.Atan2(down, along) * 180 / MathF.PI, 0, 0);
        var up = new Vector3(0, along, -down) / length;
        var middle = new Vector3(0, (fromY + toY) / 2, (fromZ + toZ) / 2);

        GameObject Piece(string piece, Vector3 place, Vector3 size, string look, float grip)
        {
            var o = Solid(scene, piece, place, size, look);
            o.Transform!.Rotation = turn;
            o.AddComponent(new BoxCollider3D { Friction = grip });
            return o;
        }

        var track = Piece(name, middle - up * (Thick / 2), new Vector3(width, Thick, length), material, friction);
        if (rails)
            foreach (var (side, x) in new[] { ("Left", -1), ("Right", 1) })
                Piece($"{name} {side} Rail", middle + up * ((RailHeight - Thick) / 2) + new Vector3(x * (width + RailWidth) / 2, 0, 0), new Vector3(RailWidth, RailHeight + Thick, length), "mat-rail", 0.1f);
        return track;
    }

    private static Scene Marbles()
    {
        var scene = new Scene("Main") { Dimension = SceneDimension.ThreeD };
        var camera = Outdoors(scene, new Vector3(0, 7.5f, 11), "#22384D");

        Track(scene, "Start", 0, 5, 0, -6, 6, rails: true);
        Track(scene, "Ramp", 0, -6, -3, -18, 6, rails: true);
        Track(scene, "Gate Road", -3, -18, -3, -36, 8, rails: true);
        Track(scene, "Round", -3, -36, -3, -49, 12, rails: false);
        Track(scene, "Landing", -1, -55, -1, -71, 8, rails: true);
        Track(scene, "Ice", -1, -71, -1, -85, 3, rails: false, "mat-ice", friction: 0);
        Track(scene, "Last Ramp", -1, -85, -5, -99, 5, rails: true);
        Track(scene, "Finish", -5, -99, -5, -111, 8, rails: true);
        Solid(scene, "Start Wall", new Vector3(0, 0.1f, 5.15f), new Vector3(6.6f, 1.2f, 0.3f), "mat-rail").AddComponent(new BoxCollider3D());
        Solid(scene, "Finish Wall", new Vector3(0, -4.9f, -111.15f), new Vector3(8.6f, 1.2f, 0.3f), "mat-rail").AddComponent(new BoxCollider3D());

        var marble = Solid(scene, "Marble", new Vector3(0, 0.6f, 2), Vector3.One, "mat-marble", PrimitiveShape.Sphere);
        marble.Tag = "Player";
        marble.AddComponent(new Rigidbody3D { CanRotate = true, LinearDamping = 0.6f });
        marble.AddComponent(new SphereCollider3D { Friction = 0.8f, Bounciness = 0.2f });
        marble.AddComponent(new VisualScript { Script = new AssetRef("marble") });
        // Dots on the marble show that it rolls.
        foreach (var (name, side) in new[] { ("Top", Vector3.UnitY), ("Bottom", -Vector3.UnitY), ("Left", -Vector3.UnitX), ("Right", Vector3.UnitX), ("Front", -Vector3.UnitZ), ("Back", Vector3.UnitZ) })
        {
            var dot = scene.CreateObject($"{name} Dot", marble.Id);
            dot.Transform!.Position = side * 0.4f;
            dot.Transform.Scale = new Vector3(0.27f);
            dot.AddComponent(new MeshRenderer { Shape = PrimitiveShape.Sphere, Material = new AssetRef("mat-dot") });
        }
        camera.AddComponent(new CameraFollow3D { Target = new EntityRef(marble.Id), Offset = new Vector3(0, 7, 9) });

        foreach (var (name, x, z) in new[] { ("Gate 1", -1.7f, -24f), ("Gate 2", 1.7f, -31f) })
            Moving(name, new Vector3(x, -2.35f, z), new Vector3(4.4f, 1.2f, 0.5f), "gate");
        Moving("Turnstile", new Vector3(0, -2.45f, -42), new Vector3(8, 1, 0.5f), "turnstile");
        void Moving(string name, Vector3 place, Vector3 size, string script)
        {
            var o = Solid(scene, name, place, size, "mat-gate");
            o.AddComponent(new Rigidbody3D { BodyType = BodyType3D.Kinematic });
            o.AddComponent(new BoxCollider3D { Friction = 0.1f });
            o.AddComponent(new VisualScript { Script = new AssetRef(script) });
        }

        // A pyramid of crates. They are light, so that one that falls on the marble doesn't hold it.
        for (int row = 0, made = 0; row < 4; row++)
            for (int i = 0; i < 4 - row; i++)
            {
                var crate = Solid(scene, $"Crate {++made}", new Vector3((i - (3 - row) / 2f) * 1.05f, -0.5f + row, -63), Vector3.One, "mat-wood");
                crate.AddComponent(new Rigidbody3D { CanRotate = true, Mass = 0.08f });
                crate.AddComponent(new BoxCollider3D { Friction = 0.3f });
            }

        Vector3[] stars = [new(1.8f, 0.7f, -3), new(-1.8f, -1.3f, -12), new(-2.6f, -2.3f, -27.5f), new(5, -2.3f, -42), new(0, -0.3f, -66), new(0, -0.3f, -78)];
        for (int i = 0; i < stars.Length; i++)
        {
            var star = Touch(scene, $"Star {i + 1}", "Star", stars[i], new Vector3(0.6f), "mat-star", "star-3d");
            star.Transform!.Rotation = new Vector3(35, 0, 45);
        }
        // Flat plates with a touch zone that is higher than they are, so that a marble that jumps over them counts too.
        foreach (var (name, y, z) in new[] { ("Checkpoint 1", -3f, -20f), ("Checkpoint 2", -1f, -58f), ("Checkpoint 3", -1f, -69.5f), ("Checkpoint 4", -5f, -100.5f) })
            Touch(scene, name, "Checkpoint", new Vector3(0, y + 0.02f, z), new Vector3(6, 0.06f, 1.2f), "mat-plate").GetComponent<BoxCollider3D>()!.Size = new Vector3(1.3f, 100, 1);
        Touch(scene, "Jump Pad", "Pad", new Vector3(0, -2.97f, -47.6f), new Vector3(5, 0.08f, 2), "mat-pad", "jump-pad").GetComponent<BoxCollider3D>()!.Size = new Vector3(1, 12, 1);
        var goal = Touch(scene, "Goal", "Goal", new Vector3(0, -4.9f, -107), new Vector3(4, 0.2f, 4), "mat-finish", "finish", PrimitiveShape.Cylinder);
        goal.GetComponent<BoxCollider3D>()!.Size = new Vector3(0.8f, 12, 0.8f);
        goal.GetComponent<MeshRenderer>()!.Color = Green;

        Counter(scene, "Star Counter", "Stars: {stars} / 6    Time: {time}");
        Message(scene);
        var message = scene.Objects[^1].GetComponent<TextRenderer>()!;
        (message.Size, message.MaxWidth) = (0.8f, 14);

        // Groups keep the Hierarchy short. They stand at 0, 0, 0, so nothing moves.
        foreach (var (group, parts) in new (string, Func<GameObject, bool>)[]
                 {
                     ("Track", o => o.GetComponent<MeshRenderer>()?.Material.Id is "mat-track" or "mat-rail" or "mat-ice"),
                     ("Stars", o => o.Tag == "Star"), ("Crates", o => o.Name.StartsWith("Crate ", StringComparison.Ordinal)), ("Plates", o => o.Tag == "Checkpoint"),
                 })
        {
            var members = scene.Objects.Where(parts).ToList();
            var parent = scene.CreateObject(group);
            foreach (var o in members) scene.SetParent(o.Id, parent.Id);
        }
        return scene;
    }

    private static GameObject Touch(Scene scene, string name, string tag, Vector3 position, Vector3 size, string material, string? script = null, PrimitiveShape shape = PrimitiveShape.Cube)
    {
        var o = Solid(scene, name, position, size, material, shape);
        o.Tag = tag;
        o.AddComponent(new BoxCollider3D { IsTrigger = true });
        if (script is not null) o.AddComponent(new VisualScript { Script = new AssetRef(script) });
        return o;
    }

    private const string MarbleScript = """
        {
          "formatVersion": 1, "id": "marble", "name": "Marble", "description": "Rolls where the keys point, jumps, and goes back to the last blue plate after a fall.",
          "variables": [
            { "name": "start", "default": 0 }, { "name": "time", "scope": "scene", "default": 0 }, { "name": "finished", "scope": "scene", "default": false } ],
          "functions": [
            { "name": "back to the plate", "params": [], "position": [560, 40], "body": [
              { "block": "motion3d.setVelocityOf", "inputs": { "object": "me", "velocity": "0, 0, 0" } },
              { "block": "motion3d.setSpinOf", "inputs": { "object": "me", "degrees": "0, 0, 0" } },
              { "block": "motion3d.put", "inputs": { "object": "me", "position": { "var": "start" } } } ] } ],
          "scripts": [
            { "id": "roll", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "variables.set", "inputs": { "variable": "start", "value": { "block": "vectors.myPosition" } } },
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.force", "inputs": { "object": "me",
                  "force": { "block": "vectors.scale", "inputs": { "vector": { "block": "motion3d.walkDirection" }, "amount": 12 } } } },
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.y" },
                    "b": { "block": "math.subtract", "inputs": { "a": { "block": "vectors.part", "inputs": { "part": "y", "vector": { "var": "start" } } }, "b": 8 } } } } },
                  "branches": { "then": [ { "block": "functions.call", "function": "back to the plate" } ] } } ] } } ] },
            { "id": "jump", "position": [40, 400], "event": { "block": "events.whenActionPressed", "inputs": { "action": "Jump" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "motion3d.isGrounded" } },
                "branches": { "then": [ { "block": "motion3d.jump", "inputs": { "speed": 7 } } ] } } ] },
            { "id": "plate", "position": [40, 560], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Checkpoint" } }, "body": [
              { "block": "variables.set", "inputs": { "variable": "start", "value": { "block": "vectors.add", "inputs": {
                "a": { "block": "vectors.positionOf", "inputs": { "object": { "block": "objects.touched" } } }, "b": "0, 0.8, 0" } } } } ] },
            { "id": "clock", "position": [560, 260], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.repeatUntil", "inputs": { "condition": { "var": "finished" } }, "branches": { "body": [
                { "block": "logic.wait", "inputs": { "seconds": 0.1 } },
                { "block": "variables.set", "inputs": { "variable": "time", "value": { "block": "math.divide", "inputs": {
                  "a": { "block": "math.round", "inputs": { "value": { "block": "math.multiply", "inputs": { "a": { "block": "scene.timer" }, "b": 10 } } } }, "b": 10 } } } } ] } } ] },
            { "id": "again", "position": [560, 520], "event": { "block": "events.whenKeyPressed", "inputs": { "key": "R" } }, "body": [ { "block": "scene.restart" } ] }
          ]
        }
        """;

    private const string Star3DScript = """
        {
          "formatVersion": 1, "id": "star-3d", "name": "Star 3D", "description": "Turns, and counts when the marble collects it.",
          "variables": [ { "name": "stars", "scope": "scene", "default": 0 }, { "name": "taken", "default": false } ],
          "scripts": [
            { "id": "turn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.turnBy", "inputs": { "x": 0, "y": 360, "z": 0, "seconds": 3, "easing": "evenly", "then": "and wait" } } ] } } ] },
            { "id": "collect", "position": [40, 220], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "taken" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "taken", "value": true } },
                  { "block": "variables.change", "inputs": { "variable": "stars", "amount": 1 } },
                  { "block": "transform.scaleTo", "inputs": { "scale": 0, "seconds": 0.3, "easing": "speeding up", "then": "and wait" } },
                  { "block": "scene.destroySelf" } ] } } ] }
          ]
        }
        """;

    private const string GateScript = """
        {
          "formatVersion": 1, "id": "gate", "name": "Gate", "description": "Slides from side to side and pushes away what is in its way.",
          "scripts": [
            { "id": "slide", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.setVelocity", "inputs": { "x": 2.5, "y": 0, "z": 0 } },
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "block": "motion3d.x" }, "b": 1.7 } } } },
                { "block": "motion3d.setVelocity", "inputs": { "x": -2.5, "y": 0, "z": 0 } },
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.x" }, "b": -1.7 } } } } ] } } ] }
          ]
        }
        """;

    private const string TurnstileScript = """
        {
          "formatVersion": 1, "id": "turnstile", "name": "Turnstile", "description": "Turns around all the time and sweeps the marble along.",
          "scripts": [
            { "id": "turn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "motion3d.setSpinOf", "inputs": { "object": "me", "degrees": "0, 50, 0" } } ] }
          ]
        }
        """;

    private const string JumpPadScript = """
        {
          "formatVersion": 1, "id": "jump-pad", "name": "Jump Pad", "description": "Throws the marble over the gap.",
          "scripts": [
            { "id": "throw", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "motion3d.setVelocityOf", "inputs": { "object": { "block": "objects.touched" }, "velocity": "0, 13, -13" } } ] }
          ]
        }
        """;

    private const string FinishScript = """
        {
          "formatVersion": 1, "id": "finish", "name": "Finish", "description": "Ends the game when the marble arrives.",
          "variables": [ { "name": "finished", "scope": "scene", "default": false } ],
          "scripts": [
            { "id": "win", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "finished" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "finished", "value": true } },
                  { "block": "motion3d.setBodyValue", "inputs": { "property": "slowing down", "object": { "block": "objects.touched" }, "value": 5 } },
                  { "block": "text.setOf", "inputs": { "object": "Message", "text": "You made it! Press R to play again." } },
                  { "block": "graphics.colorTo", "inputs": { "color": "#FFC93C", "seconds": 0.5, "easing": "evenly", "then": "and go on" } } ] } } ] }
          ]
        }
        """;
}
