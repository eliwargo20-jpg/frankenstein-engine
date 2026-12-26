using System.Numerics;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Physics3D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>The character template: a robot that walks, jumps, falls over and cheers. Blocks move it and choose its animations.</summary>
public static partial class ProjectTemplates
{
    private static ProjectTemplate RobotYard { get; } = new("character", "3D Robot Yard", "Walk and jump as an animated robot, and collect the power cells while a guard looks for you.",
        "Walk with WASD or the arrow keys and jump with Space. Press E to wave while you walk. Collect all 5 power cells, two of them on the boxes, then step on the green pad. "
        + "The red guard follows you when you come close: if it catches you, you go back to the start. Press R to start again.",
        Yard, new Dictionary<string, string>
        {
            ["Robot"] = RobotScript, ["GuardRobot"] = GuardRobotScript, ["PowerCell"] = PowerCellScript, ["GreenPad"] = GreenPadScript,
        })
    {
        Materials =
        [
            new() { Id = "mat-lamp", Name = "Lamp", BaseColor = Color.Parse("#FFE2A0"), Roughness = 0.3f, Emissive = Color.Parse("#C98A2B") },
            new() { Id = "mat-yard", Name = "Yard", BaseColor = Color.Parse("#7B8C9E"), Roughness = 0.95f },
            new() { Id = "mat-wall", Name = "Wall", BaseColor = Color.Parse("#3E5166"), Roughness = 0.8f },
            new() { Id = "mat-box", Name = "Box", BaseColor = Color.Parse("#C79A62"), Roughness = 0.9f },
            new() { Id = "mat-cell", Name = "Cell", BaseColor = Amber, Roughness = 0.3f, Emissive = Color.Parse("#6B4A14") },
            new() { Id = "mat-green-pad", Name = "Green Pad", BaseColor = Green, Roughness = 0.4f, Emissive = Color.Parse("#2F4A16") },
        ],
        Files = [new("Assets/Robot.glb", "robot-model", AssetType.Model, RobotModel.Glb)],
    };

    private static Scene Yard()
    {
        var scene = new Scene("Main") { Dimension = SceneDimension.ThreeD };
        var camera = Outdoors(scene, new Vector3(0, 6, 17), "#22384D");

        var yard = scene.CreateObject("Yard");
        void Block(string name, Vector3 place, Vector3 size, string material)
        {
            var o = Solid(scene, name, place, size, material);
            o.AddComponent(new BoxCollider3D { Friction = 0 });
            scene.SetParent(o.Id, yard.Id);
        }
        Block("Floor", new(0, -0.5f, 0), new(20, 1, 22), "mat-yard");
        Block("Left Wall", new(-10.25f, 0.5f, 0), new(0.5f, 2, 23), "mat-wall");
        Block("Right Wall", new(10.25f, 0.5f, 0), new(0.5f, 2, 23), "mat-wall");
        Block("Back Wall", new(0, 0.5f, -11.25f), new(20, 2, 0.5f), "mat-wall");
        Block("Front Wall", new(0, 0, 11.25f), new(20, 1, 0.5f), "mat-wall");
        Block("Low Box", new(-7, 0.5f, -1), new(3, 1, 3), "mat-box");
        Block("High Box", new(-7, 1, -4.5f), new(3, 2, 3), "mat-box");
        Block("Right Box", new(7, 0.6f, 2), new(3, 1.2f, 3), "mat-box");

        GameObject Character(string name, Vector3 place, Color color, string script)
        {
            var o = scene.CreateObject(name);
            o.Transform!.Position = place;
            // The robot looks toward +Z, like most characters in .glb files, and forward is -Z here.
            o.AddComponent(new MeshRenderer { Model = new AssetRef("robot-model"), ModelTurn = 180, Color = color });
            o.AddComponent(new ModelAnimator { Animation = "Idle" });
            o.AddComponent(new Rigidbody3D());
            o.AddComponent(new CapsuleCollider3D { Center = new Vector3(0, 0.75f, 0), Radius = 0.35f, Height = 1.5f, Friction = 0 });
            o.AddComponent(new VisualScript { Script = new AssetRef(script) });
            return o;
        }
        var robot = Character("Robot", new(0, 0, 8.5f), Color.White, "robot");
        robot.Tag = "Player";
        // The lamp is held by the hand, so it swings with every animation.
        var lamp = scene.CreateObject("Lamp", robot.Id);
        (lamp.Transform!.Position, lamp.Transform.Scale) = (new(0, -0.42f, 0), new(0.15f, 0.2f, 0.15f));
        lamp.AddComponent(new MeshRenderer { Shape = PrimitiveShape.Cylinder, Material = new AssetRef("mat-lamp"), CastShadows = false });
        lamp.AddComponent(new Light { LightType = LightType.Point, Color = Color.Parse("#FFD27A"), Intensity = 1.2f, Range = 4, CastShadows = false });
        lamp.AddComponent(new AttachToModel { BodyPart = "Right Hand" });
        Character("Guard", new(0, 0, -2), Color.Parse("#FF8A7A"), "guard-robot").Tag = "Guard";
        camera.AddComponent(new CameraFollow3D { Target = new EntityRef(robot.Id), Offset = new Vector3(0, 5.5f, 8.5f) });

        Vector3[] cells = [new(5, 0.7f, 6.5f), new(-7, 2.7f, -4.5f), new(-5, 0.7f, -9), new(8, 0.7f, -8), new(7, 1.9f, 2)];
        var group = scene.CreateObject("Power Cells");
        for (int i = 0; i < cells.Length; i++)
            scene.SetParent(Touch(scene, $"Cell {i + 1}", "Cell", cells[i], new Vector3(0.4f, 0.7f, 0.4f), "mat-cell", "power-cell", PrimitiveShape.Cylinder).Id, group.Id);
        Touch(scene, "Green Pad", "Goal", new(3, 0.02f, -9), new(2.4f, 0.1f, 2.4f), "mat-green-pad", "green-pad", PrimitiveShape.Cylinder).GetComponent<BoxCollider3D>()!.Size = new Vector3(0.7f, 10, 0.7f);

        Counter(scene, "Cell Counter", "Power cells: {cells} / 5");
        Message(scene);
        scene.Objects[^1].GetComponent<Rendering2D.TextRenderer>()!.Size = 0.8f;
        return scene;
    }

    private const string RobotScript = """
        {
          "formatVersion": 1, "id": "robot", "name": "Robot", "description": "Walks and jumps with the keys and shows the animation that fits. A hit makes it fall over.",
          "variables": [ { "name": "start", "default": 0 }, { "name": "way", "default": 0 }, { "name": "busy", "default": false } ],
          "functions": [
            { "name": "walk and look there", "params": [], "position": [620, 40], "body": [
              { "block": "variables.set", "inputs": { "variable": "way", "value": { "block": "motion3d.walkDirection" } } },
              { "block": "motion3d.walk", "inputs": { "direction": { "var": "way" }, "speed": 4.5 } },
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "block": "vectors.length", "inputs": { "vector": { "var": "way" } } }, "b": 0.1 } } },
                "branches": { "then": [
                  { "block": "motion3d.lookAt", "inputs": { "object": "me", "target": { "block": "vectors.add", "inputs": { "a": { "block": "vectors.myPosition" }, "b": { "var": "way" } } } } } ] } } ] },
            { "name": "choose the animation", "params": [], "position": [620, 330], "body": [
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "block": "motion3d.isGrounded" } } } },
                "branches": {
                  "then": [ { "block": "animation.play", "inputs": { "clip": "Jump" } } ],
                  "else": [
                    { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "block": "vectors.length", "inputs": { "vector": { "var": "way" } } }, "b": 0.1 } } },
                      "branches": {
                        "then": [ { "block": "animation.play", "inputs": { "clip": "Walk" } } ],
                        "else": [ { "block": "animation.play", "inputs": { "clip": "Idle" } } ] } } ] } } ] } ],
          "scripts": [
            { "id": "live", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "variables.set", "inputs": { "variable": "start", "value": { "block": "vectors.myPosition" } } },
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "busy" } } } },
                  "branches": { "then": [
                    { "block": "functions.call", "function": "walk and look there" },
                    { "block": "functions.call", "function": "choose the animation" } ] } } ] } } ] },
            { "id": "jump", "position": [40, 330], "event": { "block": "events.whenActionPressed", "inputs": { "action": "Jump" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.and", "inputs": { "a": { "block": "motion3d.isGrounded" }, "b": { "block": "logic.not", "inputs": { "value": { "var": "busy" } } } } } },
                "branches": { "then": [ { "block": "motion3d.jump", "inputs": { "speed": 7 } } ] } } ] },
            { "id": "wave", "position": [330, 500], "event": { "block": "events.whenKeyPressed", "inputs": { "key": "E" } }, "body": [
              { "block": "animation.playOn", "inputs": { "clip": "Wave", "times": "once", "part": "Left Arm" } },
              { "block": "events.broadcast", "inputs": { "message": "hello" } } ] },
            { "id": "caught", "position": [40, 500], "event": { "block": "events.whenMessage", "inputs": { "message": "caught" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "busy" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "busy", "value": true } },
                  { "block": "motion3d.setVelocityOf", "inputs": { "object": "me", "velocity": "0, 0, 0" } },
                  { "block": "animation.playUntilDone", "inputs": { "clip": "Fall" } },
                  { "block": "motion3d.put", "inputs": { "object": "me", "position": { "var": "start" } } },
                  { "block": "variables.set", "inputs": { "variable": "busy", "value": false } } ] } } ] },
            { "id": "won", "position": [620, 680], "event": { "block": "events.whenMessage", "inputs": { "message": "won" } }, "body": [
              { "block": "variables.set", "inputs": { "variable": "busy", "value": true } },
              { "block": "motion3d.setVelocityOf", "inputs": { "object": "me", "velocity": "0, 0, 0" } },
              { "block": "motion3d.setRotation", "inputs": { "x": 0, "y": 180, "z": 0 } },
              { "block": "animation.playOnce", "inputs": { "clip": "Cheer" } } ] },
            { "id": "cheered", "position": [620, 900], "event": { "block": "animation.whenFinished", "inputs": { "clip": "Cheer" } }, "body": [
              { "block": "text.setOf", "inputs": { "object": "Message", "text": "All power is back! Press R to play again." } },
              { "block": "animation.play", "inputs": { "clip": "Idle" } } ] },
            { "id": "again", "position": [40, 830], "event": { "block": "events.whenKeyPressed", "inputs": { "key": "R" } }, "body": [ { "block": "scene.restart" } ] }
          ]
        }
        """;

    private const string GuardRobotScript = """
        {
          "formatVersion": 1, "id": "guard-robot", "name": "Guard Robot", "description": "Walks from side to side and follows the player who comes close.",
          "variables": [ { "name": "goal", "default": 0 }, { "name": "side", "default": 3 }, { "name": "speed", "default": 1.5 } ],
          "functions": [
            { "name": "choose where to go", "params": [], "position": [620, 40], "body": [
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.distanceTo", "inputs": { "object": "Robot" } }, "b": 3.5 } } },
                "branches": {
                  "then": [
                    { "block": "variables.set", "inputs": { "variable": "goal", "value": { "block": "vectors.positionOf", "inputs": { "object": "Robot" } } } },
                    { "block": "variables.set", "inputs": { "variable": "speed", "value": 3 } } ],
                  "else": [
                    { "block": "variables.set", "inputs": { "variable": "goal", "value": { "block": "vectors.make", "inputs": { "x": { "var": "side" }, "y": 0, "z": -2 } } } },
                    { "block": "variables.set", "inputs": { "variable": "speed", "value": 1.5 } },
                    { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": {
                        "a": { "block": "vectors.distance", "inputs": { "a": { "block": "vectors.myPosition" }, "b": { "var": "goal" } } }, "b": 0.5 } } },
                      "branches": { "then": [ { "block": "variables.set", "inputs": { "variable": "side", "value": { "block": "math.multiply", "inputs": { "a": { "var": "side" }, "b": -1 } } } } ] } } ] } } ] } ],
          "scripts": [
            { "id": "watch", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "animation.play", "inputs": { "clip": "Walk" } },
              { "block": "logic.forever", "branches": { "body": [
                { "block": "functions.call", "function": "choose where to go" },
                { "block": "variables.set", "inputs": { "variable": "goal", "value": { "block": "vectors.make", "inputs": {
                  "x": { "block": "vectors.part", "inputs": { "part": "x", "vector": { "var": "goal" } } }, "y": { "block": "motion3d.y" }, "z": { "block": "vectors.part", "inputs": { "part": "z", "vector": { "var": "goal" } } } } } } },
                { "block": "motion3d.lookAt", "inputs": { "object": "me", "target": { "var": "goal" } } },
                { "block": "motion3d.walk", "inputs": { "direction": { "block": "motion3d.direction", "inputs": { "side": "forward", "object": "me" } }, "speed": { "var": "speed" } } },
                { "block": "animation.setSpeed", "inputs": { "speed": { "block": "math.divide", "inputs": { "a": { "var": "speed" }, "b": 3 } } } } ] } } ] },
            { "id": "greet", "position": [330, 420], "event": { "block": "events.whenMessage", "inputs": { "message": "hello" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "motion3d.distanceTo", "inputs": { "object": "Robot" } }, "b": 12 } } },
                "branches": { "then": [
                  { "block": "logic.wait", "inputs": { "seconds": 0.4 } },
                  { "block": "animation.playOn", "inputs": { "clip": "Wave", "times": "once", "part": "Left Arm" } } ] } } ] },
            { "id": "catch", "position": [40, 420], "event": { "block": "events.whenCollision", "inputs": { "tag": "Player" } }, "body": [
              { "block": "events.broadcast", "inputs": { "message": "caught" } } ] }
          ]
        }
        """;

    private const string PowerCellScript = """
        {
          "formatVersion": 1, "id": "power-cell", "name": "Power Cell", "description": "Turns, and counts when the robot collects it.",
          "variables": [ { "name": "cells", "scope": "scene", "default": 0 }, { "name": "taken", "default": false } ],
          "scripts": [
            { "id": "turn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "motion3d.turnBy", "inputs": { "x": 0, "y": 0, "z": 360, "seconds": 4, "easing": "evenly", "then": "and wait" } } ] } } ] },
            { "id": "collect", "position": [40, 220], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "taken" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "taken", "value": true } },
                  { "block": "variables.change", "inputs": { "variable": "cells", "amount": 1 } },
                  { "block": "transform.scaleTo", "inputs": { "scale": 0, "seconds": 0.3, "easing": "speeding up", "then": "and wait" } },
                  { "block": "scene.destroySelf" } ] } } ] }
          ]
        }
        """;

    private const string GreenPadScript = """
        {
          "formatVersion": 1, "id": "green-pad", "name": "Green Pad", "description": "Ends the game when the robot brings all power cells.",
          "variables": [ { "name": "cells", "scope": "scene", "default": 0 }, { "name": "done", "default": false } ],
          "scripts": [
            { "id": "arrive", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "done" } } } },
                "branches": { "then": [
                  { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "var": "cells" }, "b": 5 } } },
                    "branches": {
                      "then": [
                        { "block": "text.setOf", "inputs": { "object": "Message", "text": "Bring all 5 power cells first." } },
                        { "block": "logic.wait", "inputs": { "seconds": 2 } },
                        { "block": "text.setOf", "inputs": { "object": "Message", "text": "" } } ],
                      "else": [
                        { "block": "variables.set", "inputs": { "variable": "done", "value": true } },
                        { "block": "text.setOf", "inputs": { "object": "Message", "text": "" } },
                        { "block": "events.broadcast", "inputs": { "message": "won" } } ] } } ] } } ] }
          ]
        }
        """;
}
