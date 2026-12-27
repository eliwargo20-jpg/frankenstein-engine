using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Projects;

/// <summary>
/// A starting point for a new project. Templates are ordinary projects made of built-in components and block scripts:
/// nothing in the runtime knows about them, and everything in them can be edited.
/// </summary>
/// <param name="Id">Stable id used by the CLI (<c>tessera new --template id</c>) and the New Project dialog.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">One sentence in plain language.</param>
/// <param name="HowToPlay">Controls and goal, also written to the project's README.</param>
/// <param name="BuildScene">Creates the first scene.</param>
/// <param name="BlockScripts">Block scripts by file name without extension.</param>
public sealed record ProjectTemplate(
    string Id, string Name, string Description, string HowToPlay,
    Func<Scene> BuildScene, IReadOnlyDictionary<string, string> BlockScripts)
{
    /// <summary>Materials for 3D shapes, saved under their names.</summary>
    public IReadOnlyList<Rendering3D.Material> Materials { get; init; } = [];
    /// <summary>Models and other files that come with the template.</summary>
    public IReadOnlyList<TemplateFile> Files { get; init; } = [];
}

/// <summary>A file of a template, made when a project is created from it.</summary>
/// <param name="Path">Where it goes, inside the project.</param>
/// <param name="Id">The asset id that the scene uses.</param>
/// <param name="Type">What it is.</param>
/// <param name="Make">Makes what is in it.</param>
public sealed record TemplateFile(string Path, string Id, AssetManagement.AssetType Type, Func<byte[]> Make);

/// <summary>The built-in project templates.</summary>
public static partial class ProjectTemplates
{
    public const string DefaultId = "starter";

    private static readonly IReadOnlyDictionary<string, string> NoScripts = new Dictionary<string, string>();

    /// <summary>All templates in the order they are offered.</summary>
    public static IReadOnlyList<ProjectTemplate> All => AllOnce.Value;

    private static readonly Lazy<IReadOnlyList<ProjectTemplate>> AllOnce = new(() =>
    [
        new("blank", "Blank 2D", "An empty scene with a camera. Build everything yourself.",
            "Nothing to play yet. Add objects in the Scene workspace.", Blank, NoScripts),
        new(DefaultId, "Starter Scene", "A camera, a ground block and a player block, ready for your own logic.",
            "Nothing moves yet. Add a Platformer Controller or a block script to the Player.", ProjectCreator.CreateStarterScene, NoScripts),
        new("platformer", "Platformer", "Run, jump and collect every coin, then reach the goal.",
            "Move with A/D or the arrow keys and jump with Space. Collect all 5 coins, then touch the goal. Falling off returns you to the start.",
            Platformer, new Dictionary<string, string>
            {
                ["PlatformerPlayer"] = RespawnScript, ["Coin"] = CoinScript, ["Goal"] = GoalScript,
            }),
        new("top-down", "Top-Down Adventure", "Explore a walled garden and gather gems while a guard chases you.",
            "Move with WASD or the arrow keys. Collect all 4 gems. If the guard touches you, you go back to the start.",
            TopDown, new Dictionary<string, string>
            {
                ["Explorer"] = ExplorerScript, ["Gem"] = GemScript, ["Guard"] = GuardScript,
            }),
        new("arcade", "Arcade Catcher", "Catch falling stars and dodge the bombs.",
            "Move with A/D or the arrow keys. Stars add a point. A bomb resets your score.",
            Arcade, new Dictionary<string, string>
            {
                ["Catcher"] = CatcherScript, ["Star"] = StarScript, ["Bomb"] = BombScript,
            }),
        new("puzzle", "Crate Puzzle", "Push both crates onto the pads to open the door.",
            "Move with WASD or the arrow keys and walk into crates to push them. When both pads are covered, the door opens.",
            Puzzle, new Dictionary<string, string>
            {
                ["Pad"] = PadScript, ["Door"] = DoorScript, ["Exit"] = ExitScript,
            }),
        new("shooter", "Space Shooter", "Fly, fire and stop the invaders from getting past you.",
            "Move with WASD or the arrow keys and hold Space to fire. Each invader is worth a point. Touching one resets your score.",
            Shooter, new Dictionary<string, string>
            {
                ["Ship"] = ShipScript, ["Bullet"] = BulletScript, ["Invader"] = InvaderScript,
            }),
        Islands3D,
        MarbleRun,
        RobotYard,
        GhostHouse,
    ]);

    /// <summary>Finds a template by id (case-insensitive), or null.</summary>
    public static ProjectTemplate? Find(string? id) => All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------------------------------------ scene helpers

    private static readonly Color Teal = Color.Parse("#35C9BD"), Green = Color.Parse("#A5D66B"), Amber = Color.Parse("#E8AE58"),
        Purple = Color.Parse("#A68AE8"), Red = Color.Parse("#EF7373"), Steel = Color.Parse("#344456"), Night = Color.Parse("#101722");

    private static Scene NewScene(float viewSize = 5)
    {
        var scene = new Scene("Main");
        scene.CreateObject("Main Camera").AddComponent(new Camera { OrthographicSize = viewSize, BackgroundColor = Night });
        return scene;
    }

    private static GameObject Box(Scene scene, string name, float x, float y, float w, float h, Color color, int order = 0)
    {
        var o = scene.CreateObject(name);
        o.Transform!.Position = new Vector3(x, y, 0);
        o.AddComponent(new SpriteRenderer { Size = new Vector2(w, h), Color = color, Order = order });
        return o;
    }

    private static GameObject Wall(Scene scene, string name, float x, float y, float w, float h, Color? color = null)
    {
        var o = Box(scene, name, x, y, w, h, color ?? Steel);
        o.AddComponent(new BoxCollider2D { Size = new Vector2(w, h) });
        return o;
    }

    private static GameObject Trigger(Scene scene, string name, string tag, float x, float y, float size, Color color, string script)
    {
        var o = Box(scene, name, x, y, size, size, color, order: 1);
        o.Tag = tag;
        o.AddComponent(new BoxCollider2D { Size = new Vector2(size, size), IsTrigger = true });
        o.AddComponent(new VisualScript { Script = new AssetRef(script) });
        return o;
    }

    private static GameObject FloatingPlayer(Scene scene, float x, float y, float speed)
    {
        var o = Box(scene, "Player", x, y, 0.8f, 0.8f, Teal, order: 2);
        o.Tag = "Player";
        o.AddComponent(new Rigidbody2D { GravityScale = 0 });
        o.AddComponent(new BoxCollider2D { Size = new Vector2(0.8f, 0.8f) });
        o.AddComponent(new TopDownController2D { Speed = speed });
        return o;
    }

    /// <summary>A line of text in the top-left corner. {name} in the text shows a variable.</summary>
    private static void Counter(Scene scene, string name, string text)
    {
        var o = scene.CreateObject(name);
        o.Transform!.Position = new Vector3(0.3f, -0.2f, 0);
        o.AddComponent(new TextRenderer { Text = text, Size = 0.55f, Anchor = TextAnchor.TopLeft });
    }

    /// <summary>An empty text near the top of the screen that block scripts fill in.</summary>
    private static void Message(Scene scene)
    {
        var o = scene.CreateObject("Message");
        o.Transform!.Position = new Vector3(0, 2, 0);
        o.AddComponent(new TextRenderer { Text = "", Size = 1, Color = Green, Anchor = TextAnchor.Center });
    }

    private static void Room(Scene scene, float halfWidth, float halfHeight)
    {
        Wall(scene, "Wall Top", 0, halfHeight + 0.25f, halfWidth * 2 + 1, 0.5f);
        Wall(scene, "Wall Bottom", 0, -halfHeight - 0.25f, halfWidth * 2 + 1, 0.5f);
        Wall(scene, "Wall Left", -halfWidth - 0.25f, 0, 0.5f, halfHeight * 2);
        Wall(scene, "Wall Right", halfWidth + 0.25f, 0, 0.5f, halfHeight * 2);
    }

    // ------------------------------------------------------------------------------------------------ scenes

    private static Scene Blank() => NewScene();

    private static Scene Platformer()
    {
        var scene = NewScene();
        Wall(scene, "Ground", 2, -3.5f, 16, 1);
        Wall(scene, "Step 1", 3, -1.5f, 3, 0.4f);
        Wall(scene, "Step 2", 7.5f, 0, 3, 0.4f);
        Wall(scene, "Far Ground", 17, -3.5f, 8, 1);
        var lift = Wall(scene, "Moving Platform", 11, -1, 2.5f, 0.4f, Purple);
        lift.AddComponent(new Rigidbody2D { BodyType = BodyType2D.Kinematic });
        lift.AddComponent(new MovingPlatform2D { Travel = new Vector2(2.5f, 0), Speed = 1.5f });

        var player = Box(scene, "Player", -4, -2, 0.8f, 1, Teal, order: 2);
        player.Tag = "Player";
        player.AddComponent(new Rigidbody2D());
        player.AddComponent(new BoxCollider2D { Size = new Vector2(0.8f, 1) });
        player.AddComponent(new PlatformerController2D());
        player.AddComponent(new VisualScript { Script = new AssetRef("platformer-player") });

        (float X, float Y)[] coins = [(-1, -2.5f), (3, -0.7f), (7.5f, 0.8f), (12, 0), (16, -2.5f)];
        for (int i = 0; i < coins.Length; i++) Trigger(scene, $"Coin {i + 1}", "Coin", coins[i].X, coins[i].Y, 0.4f, Amber, "coin");
        Trigger(scene, "Goal", "Goal", 20, -2.25f, 1.5f, Steel, "goal");

        scene.Objects[0].AddComponent(new CameraFollow2D { Target = new EntityRef(player.Id) });
        Counter(scene, "Coin Counter", "Coins: {coins} / 5");
        Message(scene);
        return scene;
    }

    private static Scene TopDown()
    {
        var scene = NewScene(6);
        Room(scene, 9, 5);
        Wall(scene, "Hedge 1", -3, 1.5f, 0.6f, 4, Color.Parse("#4E7A46"));
        Wall(scene, "Hedge 2", 3, -1.5f, 0.6f, 4, Color.Parse("#4E7A46"));
        FloatingPlayer(scene, -7, 0, 5).AddComponent(new VisualScript { Script = new AssetRef("explorer") });
        (float X, float Y)[] gems = [(-5, 4), (0, -4), (6, 4), (7, -4)];
        for (int i = 0; i < gems.Length; i++) Trigger(scene, $"Gem {i + 1}", "Gem", gems[i].X, gems[i].Y, 0.5f, Purple, "gem");
        Trigger(scene, "Guard", "Guard", 7, 0, 0.9f, Red, "guard");
        Counter(scene, "Gem Counter", "Gems: {gems} / 4");
        Message(scene);
        return scene;
    }

    private static Scene Arcade()
    {
        var scene = NewScene();
        Wall(scene, "Wall Left", -8.25f, 0, 0.5f, 12);
        Wall(scene, "Wall Right", 8.25f, 0, 0.5f, 12);
        var player = Box(scene, "Player", 0, -4, 1.8f, 0.5f, Teal, order: 2);
        player.Tag = "Player";
        player.AddComponent(new Rigidbody2D { GravityScale = 0 });
        player.AddComponent(new BoxCollider2D { Size = new Vector2(1.8f, 0.5f) });
        player.AddComponent(new VisualScript { Script = new AssetRef("catcher") });
        Trigger(scene, "Star 1", "Star", -4, 6, 0.5f, Amber, "star");
        Trigger(scene, "Star 2", "Star", 0, 9, 0.5f, Amber, "star");
        Trigger(scene, "Star 3", "Star", 4, 12, 0.5f, Amber, "star");
        Trigger(scene, "Bomb", "Bomb", 2, 15, 0.7f, Red, "bomb");
        Counter(scene, "Score Text", "Score: {score}");
        return scene;
    }

    private static Scene Puzzle()
    {
        var scene = NewScene();
        Room(scene, 7, 4);
        Wall(scene, "Divider Top", 4, 2.5f, 0.5f, 3);
        Wall(scene, "Divider Bottom", 4, -2.5f, 0.5f, 3);
        var door = Wall(scene, "Door", 4, 0, 0.5f, 2, Amber);
        door.AddComponent(new VisualScript { Script = new AssetRef("door") });
        FloatingPlayer(scene, -5.5f, 0, 4);
        foreach (var (name, y) in new[] { ("Crate 1", 2f), ("Crate 2", -2f) })
        {
            var crate = Box(scene, name, -3, y, 0.9f, 0.9f, Color.Parse("#B98A56"), order: 1);
            crate.Tag = "Crate";
            crate.AddComponent(new Rigidbody2D { GravityScale = 0, LinearDamping = 12 });
            crate.AddComponent(new BoxCollider2D { Size = new Vector2(0.9f, 0.9f) });
        }
        Trigger(scene, "Pad 1", "Pad", 1, 2, 0.8f, Purple, "pad");
        Trigger(scene, "Pad 2", "Pad", 1, -2, 0.8f, Purple, "pad");
        Trigger(scene, "Exit", "Exit", 6, 0, 1, Steel, "exit");
        Counter(scene, "Pad Counter", "Pads: {pads covered} / 2");
        Message(scene);
        return scene;
    }

    private static Scene Shooter()
    {
        var scene = NewScene();
        Room(scene, 7, 5.5f);
        var ship = FloatingPlayer(scene, 0, -4, 7);
        ship.AddComponent(new VisualScript { Script = new AssetRef("ship") });
        // The ship fires copies of this bullet. The original waits out of view.
        var bullet = Trigger(scene, "Bullet", "Bullet", 0, -30, 0.25f, Amber, "bullet");
        bullet.AddComponent(new Rigidbody2D { GravityScale = 0 });
        for (int i = 0; i < 4; i++) Trigger(scene, $"Invader {i + 1}", "Invader", -4.5f + i * 3, 7 + i, 0.9f, Green, "invader");
        Counter(scene, "Score Text", "Score: {score}");
        return scene;
    }

    // ------------------------------------------------------------------------------------------------ block scripts

    private const string RespawnScript = """
        {
          "formatVersion": 1, "id": "platformer-player", "name": "Platformer Player",
          "description": "Returns the player to the start after a fall.",
          "scripts": [
            { "id": "respawn", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "movement.y" }, "b": -9 } } },
                  "branches": { "then": [
                    { "block": "physics.setVelocity", "inputs": { "x": 0, "y": 0 } },
                    { "block": "movement.goTo", "inputs": { "x": -4, "y": -2 } } ] } }
              ] } } ] }
          ]
        }
        """;

    private const string CoinScript = """
        {
          "formatVersion": 1, "id": "coin", "name": "Coin", "description": "Spins, and counts when the player collects it.",
          "variables": [ { "name": "coins", "scope": "scene", "default": 0 } ],
          "scripts": [
            { "id": "spin", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [ { "block": "transform.rotateBy", "inputs": { "degrees": 3 } } ] } } ] },
            { "id": "collect", "position": [40, 200], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "variables.change", "inputs": { "variable": "coins", "amount": 1 } },
              { "block": "debug.log", "inputs": { "text": { "block": "math.join", "inputs": { "a": "Coins: ", "b": { "var": "coins" } } } } },
              { "block": "scene.destroySelf" } ] }
          ]
        }
        """;

    private const string GoalScript = """
        {
          "formatVersion": 1, "id": "goal", "name": "Goal", "description": "Turns green and wins the game once every coin is collected.",
          "variables": [ { "name": "coins", "scope": "scene", "default": 0 }, { "name": "won", "scope": "scene", "default": false } ],
          "scripts": [
            { "id": "win", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "var": "coins" }, "b": 4 } } },
                "branches": {
                  "then": [
                    { "block": "variables.set", "inputs": { "variable": "won", "value": true } },
                    { "block": "text.say", "inputs": { "text": "" } },
                    { "block": "graphics.setColor", "inputs": { "color": "#A5D66B" } },
                    { "block": "text.setOf", "inputs": { "object": "Message", "text": "You win!" } } ],
                  "else": [ { "block": "text.say", "inputs": { "text": "Collect all 5 coins first." } } ] } } ] }
          ]
        }
        """;

    private const string ExplorerScript = """
        {
          "formatVersion": 1, "id": "explorer", "name": "Explorer", "description": "Goes back to the start when the guard catches the player.",
          "scripts": [
            { "id": "caught", "position": [40, 40], "event": { "block": "events.whenMessage", "inputs": { "message": "caught" } }, "body": [
              { "block": "movement.goTo", "inputs": { "x": -7, "y": 0 } },
              { "block": "text.sayFor", "inputs": { "text": "Caught! Back to the start.", "seconds": 2 } } ] }
          ]
        }
        """;

    private const string GemScript = """
        {
          "formatVersion": 1, "id": "gem", "name": "Gem", "description": "Counts when the player collects it.",
          "variables": [ { "name": "gems", "scope": "scene", "default": 0 } ],
          "scripts": [
            { "id": "collect", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "variables.change", "inputs": { "variable": "gems", "amount": 1 } },
              { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.greaterThan", "inputs": { "a": { "var": "gems" }, "b": 3 } } },
                "branches": {
                  "then": [ { "block": "text.setOf", "inputs": { "object": "Message", "text": "You win!" } } ],
                  "else": [ { "block": "debug.log", "inputs": { "text": { "block": "math.join", "inputs": { "a": "Gems: ", "b": { "var": "gems" } } } } } ] } },
              { "block": "scene.destroySelf" } ] }
          ]
        }
        """;

    private const string GuardScript = """
        {
          "formatVersion": 1, "id": "guard", "name": "Guard", "description": "Chases the player slowly and goes home after a catch.",
          "scripts": [
            { "id": "chase", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "movement.moveToward", "inputs": { "object": "Player", "distance": 0.03 } } ] } } ] },
            { "id": "catch", "position": [40, 200], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "events.broadcast", "inputs": { "message": "caught" } },
              { "block": "movement.goTo", "inputs": { "x": 7, "y": 0 } } ] }
          ]
        }
        """;

    private const string CatcherScript = """
        {
          "formatVersion": 1, "id": "catcher", "name": "Catcher", "description": "Moves left and right.",
          "scripts": [
            { "id": "move", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "physics.setVelocity", "inputs": {
                  "x": { "block": "math.multiply", "inputs": { "a": { "block": "input.axis", "inputs": { "axis": "MoveX" } }, "b": 9 } }, "y": 0 } } ] } } ] }
          ]
        }
        """;

    private const string StarScript = """
        {
          "formatVersion": 1, "id": "star", "name": "Star", "description": "Falls, and scores when the player catches it.",
          "variables": [ { "name": "score", "scope": "scene", "default": 0 } ],
          "functions": [
            { "name": "back to top", "params": [], "position": [400, 40], "body": [
              { "block": "movement.goTo", "inputs": { "x": { "block": "math.random", "inputs": { "from": -7, "to": 7 } }, "y": 7 } } ] } ],
          "scripts": [
            { "id": "fall", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "movement.changeY", "inputs": { "dy": -0.07 } },
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "movement.y" }, "b": -6 } } },
                  "branches": { "then": [ { "block": "functions.call", "function": "back to top" } ] } } ] } } ] },
            { "id": "caught", "position": [40, 260], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "variables.change", "inputs": { "variable": "score", "amount": 1 } },
              { "block": "debug.log", "inputs": { "text": { "block": "math.join", "inputs": { "a": "Score: ", "b": { "var": "score" } } } } },
              { "block": "functions.call", "function": "back to top" } ] }
          ]
        }
        """;

    private const string BombScript = """
        {
          "formatVersion": 1, "id": "bomb", "name": "Bomb", "description": "Falls, and resets the score when it hits the player.",
          "variables": [ { "name": "score", "scope": "scene", "default": 0 } ],
          "functions": [
            { "name": "back to top", "params": [], "position": [400, 40], "body": [
              { "block": "movement.goTo", "inputs": { "x": { "block": "math.random", "inputs": { "from": -7, "to": 7 } }, "y": 9 } } ] } ],
          "scripts": [
            { "id": "fall", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "movement.changeY", "inputs": { "dy": -0.1 } },
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "movement.y" }, "b": -6 } } },
                  "branches": { "then": [ { "block": "functions.call", "function": "back to top" } ] } } ] } } ] },
            { "id": "hit", "position": [40, 260], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "variables.set", "inputs": { "variable": "score", "value": 0 } },
              { "block": "debug.log", "inputs": { "text": "Boom! Score back to 0." } },
              { "block": "functions.call", "function": "back to top" } ] }
          ]
        }
        """;

    private const string PadScript = """
        {
          "formatVersion": 1, "id": "pad", "name": "Pad", "description": "Lights up when a crate is pushed onto it. Each pad counts once.",
          "variables": [ { "name": "covered", "default": false }, { "name": "pads covered", "scope": "scene", "default": 0 } ],
          "scripts": [
            { "id": "cover", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Crate" } }, "body": [
              { "block": "logic.if", "inputs": { "condition": { "block": "logic.not", "inputs": { "value": { "var": "covered" } } } },
                "branches": { "then": [
                  { "block": "variables.set", "inputs": { "variable": "covered", "value": true } },
                  { "block": "graphics.setColor", "inputs": { "color": "#A5D66B" } },
                  { "block": "variables.change", "inputs": { "variable": "pads covered", "amount": 1 } },
                  { "block": "logic.if", "inputs": { "condition": { "block": "logic.equals", "inputs": { "a": { "var": "pads covered" }, "b": 2 } } },
                    "branches": { "then": [ { "block": "events.broadcast", "inputs": { "message": "open door" } } ] } } ] } } ] }
          ]
        }
        """;

    private const string DoorScript = """
        {
          "formatVersion": 1, "id": "door", "name": "Door", "description": "Disappears when the pads are covered.",
          "scripts": [
            { "id": "open", "position": [40, 40], "event": { "block": "events.whenMessage", "inputs": { "message": "open door" } }, "body": [
              { "block": "debug.log", "inputs": { "text": "The door is open!" } },
              { "block": "scene.destroySelf" } ] }
          ]
        }
        """;

    private const string ExitScript = """
        {
          "formatVersion": 1, "id": "exit", "name": "Exit", "description": "Wins the game when the player gets here.",
          "scripts": [
            { "id": "win", "position": [40, 40], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "graphics.setColor", "inputs": { "color": "#A5D66B" } },
              { "block": "text.setOf", "inputs": { "object": "Message", "text": "You win!" } } ] }
          ]
        }
        """;

    private const string ShipScript = """
        {
          "formatVersion": 1, "id": "ship", "name": "Ship", "description": "Fires bullets while the Jump action (Space) is held.",
          "scripts": [
            { "id": "fire", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "logic.if", "inputs": { "condition": { "block": "input.actionHeld", "inputs": { "action": "Jump" } } },
                  "branches": { "then": [
                    { "block": "scene.spawnCopy", "inputs": { "object": "Bullet", "x": { "block": "movement.x" },
                      "y": { "block": "math.add", "inputs": { "a": { "block": "movement.y" }, "b": 0.7 } } } },
                    { "block": "logic.wait", "inputs": { "seconds": 0.25 } } ] } } ] } } ] }
          ]
        }
        """;

    private const string BulletScript = """
        {
          "formatVersion": 1, "id": "bullet", "name": "Bullet", "description": "Copies fly up and disappear when they hit an invader or leave the screen.",
          "scripts": [
            { "id": "fly", "position": [40, 40], "event": { "block": "events.whenCreatedAsCopy" }, "body": [
              { "block": "logic.repeat", "inputs": { "times": 50 }, "branches": { "body": [
                { "block": "movement.changeY", "inputs": { "dy": 0.2 } } ] } },
              { "block": "scene.destroySelf" } ] },
            { "id": "hit", "position": [40, 200], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Invader" } }, "body": [
              { "block": "scene.destroySelf" } ] }
          ]
        }
        """;

    private const string InvaderScript = """
        {
          "formatVersion": 1, "id": "invader", "name": "Invader", "description": "Flies down. Scores when shot, and resets the score when it touches the ship.",
          "variables": [ { "name": "score", "scope": "scene", "default": 0 } ],
          "functions": [
            { "name": "back to top", "params": [], "position": [400, 40], "body": [
              { "block": "movement.goTo", "inputs": { "x": { "block": "math.random", "inputs": { "from": -6, "to": 6 } }, "y": 7 } } ] } ],
          "scripts": [
            { "id": "fly", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "logic.forever", "branches": { "body": [
                { "block": "movement.changeY", "inputs": { "dy": -0.04 } },
                { "block": "logic.if", "inputs": { "condition": { "block": "logic.lessThan", "inputs": { "a": { "block": "movement.y" }, "b": -6 } } },
                  "branches": { "then": [ { "block": "functions.call", "function": "back to top" } ] } } ] } } ] },
            { "id": "shot", "position": [40, 260], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Bullet" } }, "body": [
              { "block": "variables.change", "inputs": { "variable": "score", "amount": 1 } },
              { "block": "debug.log", "inputs": { "text": { "block": "math.join", "inputs": { "a": "Score: ", "b": { "var": "score" } } } } },
              { "block": "functions.call", "function": "back to top" } ] },
            { "id": "crash", "position": [40, 440], "event": { "block": "events.whenTriggerEnter", "inputs": { "tag": "Player" } }, "body": [
              { "block": "variables.set", "inputs": { "variable": "score", "value": 0 } },
              { "block": "debug.log", "inputs": { "text": "Crash! Score back to 0." } },
              { "block": "functions.call", "function": "back to top" } ] }
          ]
        }
        """;
}
