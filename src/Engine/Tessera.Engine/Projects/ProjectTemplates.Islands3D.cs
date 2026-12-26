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

/// <summary>The 3D template: floating islands with gems, a lift and a guard that rolls from side to side.</summary>
public static partial class ProjectTemplates
{
    private static ProjectTemplate Islands3D { get; } = new("3d", "3D Islands", "Jump across floating islands, ride the lift and collect every gem.",
        "Move with WASD or the arrow keys and jump with Space. Collect all 5 gems, then touch the goal on the high island. The red ball and falling off bring you back to the start.",
        Islands, new Dictionary<string, string>
        {
            ["Hero"] = HeroScript, ["Gem3D"] = Gem3DScript, ["Roller"] = RollerScript, ["Lift"] = LiftScript, ["HighGoal"] = HighGoalScript,
        })
    {
        Materials =
        [
            new() { Id = "mat-grass", Name = "Grass", BaseColor = Color.Parse("#5E9A4B"), Roughness = 1 },
            new() { Id = "mat-hero", Name = "Hero", BaseColor = Teal, Roughness = 0.4f },
            new() { Id = "mat-gem", Name = "Gem", BaseColor = Purple, Roughness = 0.2f, Emissive = Color.Parse("#4A3A78") },
            new() { Id = "mat-lift", Name = "Lift", BaseColor = Color.Parse("#F2BE62"), Metallic = 0.3f, Roughness = 0.35f },
            new() { Id = "mat-danger", Name = "Danger", BaseColor = Red, Roughness = 0.3f },
            new() { Id = "mat-goal", Name = "Goal", BaseColor = Color.Parse("#B8C4CE"), Metallic = 0.6f, Roughness = 0.35f },
        ],
    };

    private static GameObject Solid(Scene scene, string name, Vector3 position, Vector3 scale, string material, PrimitiveShape shape = PrimitiveShape.Cube)
    {
        var o = scene.CreateObject(name);
        o.Transform!.Position = position;
        o.Transform.Scale = scale;
        o.AddComponent(new MeshRenderer { Shape = shape, Material = new AssetRef(material) });
        return o;
    }

    private static void Island(Scene scene, string name, float top, float z, float width, float depth) =>
        Solid(scene, name, new Vector3(0, top - 0.5f, z), new Vector3(width, 1, depth), "mat-grass").AddComponent(new BoxCollider3D());

    /// <summary>A camera that looks down a little, the sun and the light of the sky.</summary>
    private static GameObject Outdoors(Scene scene, Vector3 cameraAt, string background)
    {
        var camera = scene.CreateObject("Main Camera");
        camera.Transform!.Position = cameraAt;
        camera.Transform.Rotation = new Vector3(-30, 0, 0);
        camera.AddComponent(new Camera { Projection = CameraProjection.Perspective, FieldOfView = 55, BackgroundColor = Color.Parse(background) });

        var sun = scene.CreateObject("Sun");
        sun.Transform!.Position = new Vector3(0, 12, 0);
        sun.Transform.Rotation = new Vector3(-55, -30, 0);
        sun.AddComponent(new Light { LightType = LightType.Directional, Color = Color.Parse("#FFF3E0") });
        scene.CreateObject("Sky Light").AddComponent(new Light { LightType = LightType.Ambient, Intensity = 0.5f, CastShadows = false });
        return camera;
    }

    private static Scene Islands()
    {
        var scene = new Scene("Main") { Dimension = SceneDimension.ThreeD };
        var camera = Outdoors(scene, new Vector3(0, 6, 13), "#2B4A66");

        Island(scene, "Start Island", 0, 0, 12, 12);
        Island(scene, "Middle Island", 0, -13, 10, 10);
        Island(scene, "High Island", 4, -26.5f, 8, 8);

        var lift = Solid(scene, "Lift", new Vector3(0, -0.2f, -20.2f), new Vector3(3, 0.4f, 3), "mat-lift");
        lift.AddComponent(new Rigidbody3D { BodyType = BodyType3D.Kinematic });
        lift.AddComponent(new BoxCollider3D());
        lift.AddComponent(new VisualScript { Script = new AssetRef("lift") });

        var player = Solid(scene, "Player", new Vector3(0, 0.8f, 4), new Vector3(0.8f), "mat-hero", PrimitiveShape.Capsule);
        player.Tag = "Player";
        player.AddComponent(new Rigidbody3D());
        player.AddComponent(new CapsuleCollider3D { Friction = 0 });
        player.AddComponent(new CharacterController3D { JumpSpeed = 9 });
        player.AddComponent(new VisualScript { Script = new AssetRef("hero") });
        camera.AddComponent(new CameraFollow3D { Target = new EntityRef(player.Id), Offset = new Vector3(0, 5.5f, 9) });

        GameObject Touch(string name, string tag, Vector3 position, float size, string material, PrimitiveShape shape, string script)
        {
            var o = Solid(scene, name, position, new Vector3(size), material, shape);
            o.Tag = tag;
            if (shape == PrimitiveShape.Sphere) o.AddComponent(new SphereCollider3D { IsTrigger = true });
            else o.AddComponent(new BoxCollider3D { IsTrigger = true });
            o.AddComponent(new VisualScript { Script = new AssetRef(script) });
            return o;
        }

        Vector3[] gems = [new(-4, 0.9f, 1), new(4, 0.9f, -3), new(-3.5f, 0.9f, -10), new(3.5f, 0.9f, -16), new(-2.5f, 4.9f, -25)];
        for (int i = 0; i < gems.Length; i++)
        {
            var gem = Touch($"Gem {i + 1}", "Gem", gems[i], 0.55f, "mat-gem", PrimitiveShape.Cube, "gem-3d");
            gem.Transform!.Rotation = new Vector3(35, 0, 45);
        }
        Touch("Roller", "Roller", new Vector3(-4, 0.75f, -13), 1.5f, "mat-danger", PrimitiveShape.Sphere, "roller");
        Touch("Goal", "Goal", new Vector3(2, 4.8f, -28), 1.6f, "mat-goal", PrimitiveShape.Cylinder, "high-goal");
        Counter(scene, "Gem Counter", "Gems: {gems} / 5");
        Message(scene);
        return scene;
    }

    private const string HeroScript = """
        {
          "formatVersion": 1, "id": "hero", "name": "Hero", "description": "Goes back to the start after a fall or when the red ball hits.",
          "functions": [
            { "name": "back to start", "params": [], "position": [460, 40], "body": [
              { "block": "motion3d.setVelocity", "inputs": { "x": 0, "y": 0, "z": 0 } },
              { "block": "motion3d.goTo", "inputs": { "x": 0, "y": 1, "z": 4 } } ] } ],
          "scripts": [
            { "id": "fall", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.y" }, "b": -8 } } },
                  "branches": { "then": [ { "block": "functions.call", "function": "back to start" } ] } } ] } } ] },
            { "id": "hit", "position": [40, 260], "event": { "block": "events.whenMessage", "inputs": { "message": "hit" } }, "body": [
              { "block": "functions.call", "function": "back to start" } ] }
          ]
        }
        """;

    private const string Gem3DScript = """
        {
          "formatVersion": 1, "id": "gem-3d", "name": "Gem 3D", "description": "Turns, and counts when the player collects it.",
          "variables": [ { "name": "gems", "scope": "scene", "default": 0 }, { "name": "taken", "default": false } ],
          "scripts": [
            { "id": "turn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.turnBy", "inputs": { "x": 0, "y": 360, "z": 0, "seconds": 3, "easing": "evenly", "then": "and wait" } } ] } } ] },
            { "id": "collect", "position": [40, 220], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "taken" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "taken", "value": true } },
                  { "block": "variables.change", "inputs": { "variable": "gems", "amount": 1 } },
                  { "block": "transform.scaleTo", "inputs": { "scale": 0, "seconds": 0.3, "easing": "speeding up", "then": "and wait" } },
                  { "block": "scene.destroySelf" } ] } } ] }
          ]
        }
        """;

    private const string RollerScript = """
        {
          "formatVersion": 1, "id": "roller", "name": "Roller", "description": "Rolls from side to side and sends the player back to the start.",
          "scripts": [
            { "id": "roll", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.glideTo", "inputs": { "x": 4, "y": 0.75, "z": -13, "seconds": 2.5, "easing": "smoothly", "then": "and wait" } },
                { "block": "motion3d.glideTo", "inputs": { "x": -4, "y": 0.75, "z": -13, "seconds": 2.5, "easing": "smoothly", "then": "and wait" } } ] } } ] },
            { "id": "touch", "position": [40, 260], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "events.broadcast", "inputs": { "message": "hit" } } ] }
          ]
        }
        """;

    private const string LiftScript = """
        {
          "formatVersion": 1, "id": "lift", "name": "Lift", "description": "Goes up and down all the time, with a break at each end.",
          "scripts": [
            { "id": "ride", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.wait", "inputs": { "seconds": 1.5 } },
                { "block": "motion3d.setVelocity", "inputs": { "x": 0, "y": 2, "z": 0 } },
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "block": "motion3d.y" }, "b": 3.8 } } } },
                { "block": "motion3d.setVelocity", "inputs": { "x": 0, "y": 0, "z": 0 } },
                { "block": "logic.wait", "inputs": { "seconds": 1.5 } },
                { "block": "motion3d.setVelocity", "inputs": { "x": 0, "y": -2, "z": 0 } },
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.y" }, "b": -0.2 } } } },
                { "block": "motion3d.setVelocity", "inputs": { "x": 0, "y": 0, "z": 0 } } ] } } ] }
          ]
        }
        """;

    private const string HighGoalScript = """
        {
          "formatVersion": 1, "id": "high-goal", "name": "High Goal", "description": "Turns green and wins the game once every gem is collected.",
          "variables": [ { "name": "gems", "scope": "scene", "default": 0 } ],
          "scripts": [
            { "id": "win", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "var": "gems" }, "b": 4 } } },
                "branches": {
                  "then": [
                    { "block": "text.setOf", "inputs": { "object": "Message", "text": "You win!" } },
                    { "block": "graphics.colorTo", "inputs": { "color": "#A5D66B", "seconds": 0.5, "easing": "evenly", "then": "and go on" } } ],
                  "else": [
                    { "block": "text.setOf", "inputs": { "object": "Message", "text": "Collect all 5 gems first." } },
                    { "block": "logic.wait", "inputs": { "seconds": 2 } },
                    { "block": "text.setOf", "inputs": { "object": "Message", "text": "" } } ] } } ] }
          ]
        }
        """;
}
