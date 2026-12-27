using System.Numerics;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics3D;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>The first-person template: a house to walk through, hills, windows, and a see-through ghost that finds its way to the player.</summary>
public static partial class ProjectTemplates
{
    private static ProjectTemplate GhostHouse { get; } = new("first-person", "3D Ghost House", "Look out of your own eyes, search a house and its hills for crystals, and keep away from a ghost.",
        "Look around with the mouse, walk with WASD or the arrow keys and jump with Space. Escape lets go of the mouse, and a click takes it again. Find all 4 crystals: two in the back rooms of the house, one on each hill. "
        + "The ghost follows you through the doors. If it touches you, you go back to the start. Press R to start again.",
        House, new Dictionary<string, string>
        {
            ["Visitor"] = VisitorScript, ["Ghost"] = GhostScript, ["Crystal"] = CrystalScript, ["MouseHint"] = MouseHintScript,
        })
    {
        Materials =
        [
            new() { Id = "mat-glass", Name = "Glass", BaseColor = Color.Parse("#9FD8E8") with { A = 0.28f }, Roughness = 0.1f },
            new() { Id = "mat-crystal", Name = "Crystal", BaseColor = Purple with { A = 0.75f }, Roughness = 0.15f, Emissive = Color.Parse("#4A3490") },
        ],
        Files = [new("Assets/House.glb", "house-model", AssetType.Model, HouseModel.Glb), new("Assets/Robot.glb", "robot-model", AssetType.Model, RobotModel.Glb)],
    };

    private static Scene House()
    {
        var scene = new Scene("Main") { Dimension = SceneDimension.ThreeD };
        var camera = Outdoors(scene, new Vector3(0, 1.5f, 13), "#8DB8D8");
        camera.Transform!.Rotation = Vector3.Zero;
        camera.GetComponent<Camera>()!.FieldOfView = 65;

        var house = scene.CreateObject("House");
        house.Tag = "Ground";
        house.AddComponent(new MeshRenderer { Model = new AssetRef("house-model") });
        // One can walk through the doors and over the hills, because the model collides as it looks.
        house.AddComponent(new ModelCollider3D { Friction = 0 });
        for (int i = 0; i < HouseModel.Windows.Length; i++)
        {
            var glass = Solid(scene, $"Window {i + 1}", HouseModel.Windows[i].Place, HouseModel.Windows[i].Size, "mat-glass");
            glass.AddComponent(new BoxCollider3D { Friction = 0 });
            scene.SetParent(glass.Id, house.Id);
        }
        var lamp = scene.CreateObject("Hall Lamp", house.Id);
        lamp.Transform!.Position = new(0, 2.6f, -2.5f);
        lamp.AddComponent(new Light { LightType = LightType.Point, Color = Color.Parse("#FFD9A0"), Intensity = 0.8f, Range = 8, CastShadows = false });

        GameObject Character(string name, string tag, Vector3 place, Color color, string script)
        {
            var o = scene.CreateObject(name);
            o.Tag = tag;
            o.Transform!.Position = place;
            o.AddComponent(new MeshRenderer { Model = new AssetRef("robot-model"), ModelTurn = 180, Color = color });
            o.AddComponent(new ModelAnimator { Animation = "Idle" });
            o.AddComponent(new Rigidbody3D());
            o.AddComponent(new CapsuleCollider3D { Center = new Vector3(0, 0.8f, 0), Radius = 0.35f, Height = 1.6f, Friction = 0 });
            o.AddComponent(new VisualScript { Script = new AssetRef(script) });
            return o;
        }
        var player = Character("Player", "Player", new(0, 0, 13), Color.White, "visitor");
        var ghost = Character("Ghost", "Ghost", new(2, 0.05f, -8), Color.Parse("#BFE3FF") with { A = 0.4f }, "ghost");
        ghost.AddComponent(new Navigation.PathWalker { Speed = 1.8f });
        camera.AddComponent(new FirstPersonCamera { Target = new EntityRef(player.Id), EyeHeight = 1.5f });

        Vector3[] crystals = [new(-4.5f, 0.75f, -8.5f), new(4.5f, 0.75f, -8.5f), HouseModel.HillTop + new Vector3(0, 0.75f, 0), HouseModel.SmallHillTop + new Vector3(0, 0.75f, 0)];
        var group = scene.CreateObject("Crystals");
        for (int i = 0; i < crystals.Length; i++)
        {
            var crystal = Touch(scene, $"Crystal {i + 1}", "Crystal", crystals[i], new Vector3(0.35f, 0.7f, 0.35f), "mat-crystal", "crystal", PrimitiveShape.Sphere);
            crystal.GetComponent<BoxCollider3D>()!.Size = new Vector3(2, 2, 2);
            scene.SetParent(crystal.Id, group.Id);
        }

        Counter(scene, "Crystal Counter", "Crystals: {crystals} / 4");
        Message(scene);
        scene.Objects[^1].GetComponent<TextRenderer>()!.Size = 0.8f;
        var hint = scene.CreateObject("Mouse Hint");
        hint.Transform!.Position = new Vector3(0, 0.8f, 0);
        hint.AddComponent(new TextRenderer { Text = "", Size = 0.5f, Anchor = TextAnchor.Bottom });
        hint.AddComponent(new VisualScript { Script = new AssetRef("mouse-hint") });
        return scene;
    }

    private const string VisitorScript = """
        {
          "formatVersion": 1, "id": "visitor", "name": "Visitor", "description": "Walks and jumps with the keys. The camera turns it along. When the ghost touches it, it goes back to the start.",
          "variables": [ { "name": "start", "default": 0 }, { "name": "way", "default": 0 } ],
          "scripts": [
            { "id": "walk", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "variables.set", "inputs": { "variable": "start", "value": { "block": "vectors.myPosition" } } },
              { "block": "logic.forever", "branches": { "body": [
                { "block": "variables.set", "inputs": { "variable": "way", "value": { "block": "motion3d.walkDirection" } } },
                { "block": "motion3d.walk", "inputs": { "direction": { "var": "way" }, "speed": 4 } },
                { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "block": "vectors.length", "inputs": { "vector": { "var": "way" } } }, "b": 0.1 } } },
                  "branches": {
                    "then": [ { "block": "animation.play", "inputs": { "clip": "Walk" } } ],
                    "else": [ { "block": "animation.play", "inputs": { "clip": "Idle" } } ] } } ] } } ] },
            { "id": "jump", "position": [40, 420], "event": { "block": "events.whenActionPressed", "inputs": { "action": "Jump" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "motion3d.isGrounded" } },
                "branches": { "then": [ { "block": "motion3d.jump", "inputs": { "speed": 4.5 } } ] } } ] },
            { "id": "caught", "position": [560, 40], "event": { "block": "events.whenMessage", "inputs": { "message": "caught" } }, "body": [
              { "block": "motion3d.setVelocityOf", "inputs": { "object": "me", "velocity": "0, 0, 0" } },
              { "block": "motion3d.put", "inputs": { "object": "me", "position": { "var": "start" } } },
              { "block": "text.setOf", "inputs": { "object": "Message", "text": "The ghost found you!" } },
              { "block": "logic.wait", "inputs": { "seconds": 2 } },
              { "block": "text.setOf", "inputs": { "object": "Message", "text": "" } } ] },
            { "id": "won", "position": [560, 300], "event": { "block": "events.whenMessage", "inputs": { "message": "won" } }, "body": [
              { "block": "text.setOf", "inputs": { "object": "Message", "text": "You found every crystal! Press R to play again." } } ] },
            { "id": "again", "position": [560, 460], "event": { "block": "events.whenKeyPressed", "inputs": { "key": "R" } }, "body": [ { "block": "scene.restart" } ] }
          ]
        }
        """;

    private const string GhostScript = """
        {
          "formatVersion": 1, "id": "ghost", "name": "Ghost", "description": "Finds the way to the player through the doors. After it caught the player, it fades out and goes home.",
          "variables": [ { "name": "home", "default": 0 }, { "name": "busy", "default": false } ],
          "scripts": [
            { "id": "haunt", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "variables.set", "inputs": { "variable": "home", "value": { "block": "vectors.myPosition" } } },
              { "block": "animation.play", "inputs": { "clip": "Walk" } },
              { "block": "animation.setSpeed", "inputs": { "speed": 0.6 } },
              { "block": "logic.wait", "inputs": { "seconds": 2 } },
              { "block": "walking.follow", "inputs": { "object": "Player", "speed": 1.8, "distance": 0 } } ] },
            { "id": "catch", "position": [40, 330], "event": { "block": "events.whenCollision", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "busy" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "busy", "value": true } },
                  { "block": "events.broadcast", "inputs": { "message": "caught" } },
                  { "block": "walking.stop" },
                  { "block": "graphics.fadeTo", "inputs": { "percent": 0, "seconds": 0.8, "easing": "smoothly", "then": "and wait" } },
                  { "block": "motion3d.put", "inputs": { "object": "me", "position": { "var": "home" } } },
                  { "block": "graphics.fadeTo", "inputs": { "percent": 40, "seconds": 0.8, "easing": "smoothly", "then": "and wait" } },
                  { "block": "variables.set", "inputs": { "variable": "busy", "value": false } },
                  { "block": "walking.follow", "inputs": { "object": "Player", "speed": 1.8, "distance": 0 } } ] } } ] },
            { "id": "gone", "position": [560, 40], "event": { "block": "events.whenMessage", "inputs": { "message": "won" } }, "body": [
              { "block": "variables.set", "inputs": { "variable": "busy", "value": true } },
              { "block": "walking.stop" },
              { "block": "graphics.fadeTo", "inputs": { "percent": 0, "seconds": 1.5, "easing": "smoothly", "then": "and wait" } },
              { "block": "scene.destroySelf" } ] }
          ]
        }
        """;

    private const string CrystalScript = """
        {
          "formatVersion": 1, "id": "crystal", "name": "Crystal", "description": "Turns, and counts when the player finds it.",
          "variables": [ { "name": "crystals", "scope": "scene", "default": 0 }, { "name": "taken", "default": false } ],
          "scripts": [
            { "id": "turn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.turnBy", "inputs": { "x": 0, "y": 360, "z": 0, "seconds": 5, "easing": "evenly", "then": "and wait" } } ] } } ] },
            { "id": "find", "position": [40, 220], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "taken" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "taken", "value": true } },
                  { "block": "variables.change", "inputs": { "variable": "crystals", "amount": 1 } },
                  { "block": "logic.if", "inputs": { "condition": { "block": "logic.equals", "inputs": { "a": { "var": "crystals" }, "b": 4 } } },
                    "branches": { "then": [ { "block": "events.broadcast", "inputs": { "message": "won" } } ] } },
                  { "block": "graphics.fadeTo", "inputs": { "percent": 0, "seconds": 0.5, "easing": "evenly", "then": "and wait" } },
                  { "block": "scene.destroySelf" } ] } } ] }
          ]
        }
        """;

    private const string MouseHintScript = """
        {
          "formatVersion": 1, "id": "mouse-hint", "name": "Mouse Hint", "description": "Says how to look around while the mouse is free.",
          "variables": [],
          "scripts": [
            { "id": "tell", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "block": "input.mouseLocked" } } } } },
                { "block": "text.set", "inputs": { "text": "Click to look around with the mouse" } },
                { "block": "logic.waitUntil", "inputs": { "condition": { "block": "input.mouseLocked" } } },
                { "block": "text.set", "inputs": { "text": "" } } ] } } ] }
          ]
        }
        """;
}
