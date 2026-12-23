using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Whole chains from making to saving, opening again and playing. What single blocks do is in BlockBehaviourTests.</summary>
[Collection("CSharpScripts")]
public class WorkflowTests
{
    private static BlockNode Block(string id, params (string Name, object Value)[] inputs)
    {
        var n = new BlockNode(id);
        foreach (var (name, value) in inputs)
            n.Inputs[name] = value switch { BlockNode b => new BlockArg(b), int i => new BlockArg(BlockValue.Number(i)), _ => new BlockArg(BlockValue.Text((string)value)) };
        return n;
    }

    /// <summary>What a game does: every variable that counts, after every frame.</summary>
    private static List<string> Trace(GameOnDisk game, int frames)
    {
        var trace = new List<string>();
        game.Play().Frames(frames, () => trace.Add($"{game.Value("Hero", "own")} {game.Value("Hero", "all")} {game.Value("Helper", "heard")} {game.At("Hero")}"));
        return trace;
    }

    [Fact]
    public void AScriptMadeBlockByBlock_IsEditedSavedReopened_AndPlaysTheSame()
    {
        using var game = new GameOnDisk();
        // Create, add and connect: when the game starts, 5 times: own += 2, all += own, move; if own > 6 tell the helper.
        var doc = new BlockScriptDocument { Id = "hero", Name = "Hero" };
        doc.Variables.Add(new() { Name = "own", Scope = VariableScope.Object, Default = BlockValue.Number(0) });
        doc.Variables.Add(new() { Name = "all", Scope = VariableScope.Global, Default = BlockValue.Number(100) });
        var loop = Block("logic.repeat", ("times", 5));
        var condition = Block("logic.if", ("condition", Block("logic.greaterThan", ("a", Block("variables.get", ("variable", "own"))), ("b", 6))));
        condition.Branches["then"] = [Block("events.broadcast", ("message", "enough"))];
        loop.Branches["body"] =
        [
            Block("variables.change", ("variable", "own"), ("amount", 2)),
            Block("variables.change", ("variable", "all"), ("amount", Block("variables.get", ("variable", "own")))),
            Block("movement.moveBy", ("dx", 1), ("dy", 0)),
            condition,
        ];
        var stack = new BlockStack();
        stack.Body.Add(loop);
        doc.Scripts.Add(stack);
        game.Save(doc);
        game.Object("Hero").AddComponent(new VisualScript { Script = new AssetRef("hero") });
        game.Script(game.Object("Helper"), "helper", "var heard = 0\nwhen message(\"enough\") { heard += 1 }");

        var first = Trace(game, 12);
        Assert.Equal((10, 130, 2), (game.Number("Hero", "own"), game.Number("Hero", "all"), game.Number("Helper", "heard")));
        Assert.Equal(5, game.At("Hero").X, 3);

        // Opened again and saved without a change, it is the same file and the same game.
        var text = File.ReadAllText(game.ScriptPath("hero"));
        game.Save(game.Open("hero"));
        Assert.Equal(text, File.ReadAllText(game.ScriptPath("hero")));
        Assert.Equal(first, Trace(game, 12));

        // Edit an input of the reopened script: 5 turns become 3.
        var opened = game.Open("hero");
        opened.AllNodes().Single(n => n.Block == "logic.repeat").Inputs["times"] = new BlockArg(BlockValue.Number(3));
        game.Save(opened);
        Trace(game, 12);
        Assert.Equal((6, 112, 0), (game.Number("Hero", "own"), game.Number("Hero", "all"), game.Number("Helper", "heard")));
        Assert.Empty(game.Problems);
    }

    [Fact]
    public void MissingObjects_AndFailingScripts_AreReported_AndTheRestOfTheGameGoesOn()
    {
        using var game = new GameOnDisk();
        game.Script(game.Object("Hero"), "hero", """
            var alive = 0
            var found = 5
            when gameStarts {
                scene.setActive("Nobody", false)
                movement.goToObject("Nobody")
                found = objects.count("Nothing")
                forever { alive += 1 }
            }
            """);
        game.Script(game.Object("Broken"), "broken", """
            var after = 0
            when gameStarts {
                dig()
                after = 1
            }
            define dig() instant { dig() }
            """);
        game.Play().Frames(10);
        Assert.Equal((10, 0), (game.Number("Hero", "alive"), game.Number("Hero", "found")));
        Assert.Equal(0, game.Number("Broken", "after"));
        Assert.Single(game.Problems, p => p.Contains("No object named or with id 'Nobody'"));
        Assert.Single(game.Problems, p => p.Contains("Broken") && p.Contains("levels deep"));
    }

    [Fact]
    public void AScriptThatIsGone_OrWrong_IsNamedBeforeTheGameStarts()
    {
        using var game = new GameOnDisk();
        game.Script(game.Object("Hero"), "hero", "when gameStarts { movement.moveBy(1, 0) }");
        game.SaveAndReopen();
        File.Delete(game.ScriptPath("hero"));
        var gone = ProjectValidator.Validate(game.Project.RootPath).Issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        Assert.Contains(gone, i => i.ToString().Contains("hero") && i.File!.StartsWith("Scenes/", StringComparison.Ordinal));

        // A connection that doesn't fit: a number where a question belongs, and a vector where a number belongs.
        var doc = new BlockScriptDocument { Id = "hero", Name = "Hero" };
        var stack = new BlockStack();
        stack.Body.Add(Block("logic.waitUntil", ("condition", Block("motion3d.x"))));
        stack.Body.Add(Block("logic.wait", ("seconds", Block("vectors.myPosition"))));
        doc.Scripts.Add(stack);
        game.Save(doc);
        var wrong = ProjectValidator.Validate(game.Project.RootPath).Issues.Where(i => i.Code == VisualScriptIssueCodes.TypeMismatch).ToList();
        Assert.Equal(2, wrong.Count);
        Assert.All(wrong, i => Assert.True(i.File == "VisualScripts/hero.blocks.json" && i.Hint is { Length: > 0 }));
    }

    [Theory]
    [InlineData(SceneDimension.TwoD)]
    [InlineData(SceneDimension.ThreeD)]
    public void AScene_IsMadeChangedSavedReopenedAndPlayed(SceneDimension dimension)
    {
        using var game = new GameOnDisk(dimension);
        bool flat = dimension == SceneDimension.TwoD;
        var cart = game.Object("Cart", 3, 1, flat ? 0 : -2);
        cart.Transform!.Rotation = flat ? new(0, 0, 90) : new(0, 90, 0);
        cart.Transform.Scale = new(2, 2, 2);
        var wheel = game.Scene.CreateObject("Wheel", cart.Id);
        wheel.Transform!.Position = new(1, 0, 0);
        wheel.AddComponent<Component>(flat ? new SpriteRenderer { Color = Color.FromBytes(1, 2, 3) } : new MeshRenderer { Shape = PrimitiveShape.Sphere });
        var ball = game.Object("Ball", 0, 5, 0, flat ? new Rigidbody2D() : new Rigidbody3D(), flat ? new CircleCollider2D() : new SphereCollider3D());
        game.Object("Floor", 0, -1, 0, flat ? new BoxCollider2D { Size = new(20, 1) } : new BoxCollider3D { Size = new(20, 1, 20) }).Tag = "Ground";
        var eye = game.Scene.FindByName("Main Camera")!;
        if (flat) eye.AddComponent(new Gameplay.CameraFollow2D { Target = new EntityRef(ball.Id) }); else eye.AddComponent(new CameraFollow3D { Target = new EntityRef(ball.Id) });
        var old = game.Object("Old");
        game.Scene.CreateObject("Old child", old.Id);
        Assert.Equal(2, game.Scene.Remove(old.Id).Count);

        string Text() => new SceneSerializer().Serialize(game.Scene);
        var (before, place) = (Text(), game.Scene.GetWorldMatrix(wheel).Translation);
        game.SaveAndReopen();
        Assert.Equal(before, Text());
        Assert.Equal(["Main Camera", "Cart", "Wheel", "Ball", "Floor"], game.Scene.Objects.Select(o => o.Name));
        Assert.Equal(dimension, game.Scene.Dimension);
        var again = game.Scene.FindByName("Wheel")!;
        Assert.True(Vector3.Distance(place, game.Scene.GetWorldMatrix(again).Translation) < 1e-4f && Vector3.Distance(place, flat ? new(3, 3, 0) : new(3, 1, -4)) < 1e-4f, $"{place}");
        Assert.Equal(cart.Id, again.ParentId);

        game.Play().Frames(180);
        Assert.Equal(0, game.At("Ball").Y, 0.05f); // on the floor
        var target = flat ? game.Get("Main Camera").GetComponent<Gameplay.CameraFollow2D>()!.Target : game.Get("Main Camera").GetComponent<CameraFollow3D>()!.Target;
        Assert.Same(game.Get("Ball"), game.Run.Scene.Find(target.Id));
        Assert.Equal(before, new SceneSerializer().Serialize(game.Project.LoadScene(game.Scene.Id, new IssueList())!)); // playing changes no file
        Assert.Empty(game.Problems);
    }

    [Fact]
    public void AGame_GoesFrom2DTo3DAndBack_WithItsOwnPhysicsEachTime()
    {
        using var game = new GameOnDisk();
        game.Script(game.Object("Guide", 0, 0, 0), "guide", "global var visits = 0\nwhen gameStarts { visits += 1 }\nwhen keyPressed(\"Enter\") { scene.change(\"Cave\") }");
        var cave = GameOnDisk.NewScene("Cave", SceneDimension.ThreeD);
        game.Save(GameOnDisk.Parse("cave", "global var visits = 0\nwhen gameStarts { visits += 10 }\nwhen keyPressed(\"Enter\") { scene.change(\"Main\") }"));
        var guide = cave.CreateObject("Guide");
        guide.AddComponent(new VisualScript { Script = new AssetRef("cave") });
        guide.AddComponent(new Rigidbody3D());
        guide.AddComponent(new BoxCollider3D());
        game.Project.SaveScene(cave);
        game.Play().Frames(2);
        for (int round = 1; round <= 2; round++)
        {
            Assert.True(game.Run.Services is { Physics3D: null } && game.Run.Scene.Name == "Main");
            game.Tap(Key.Enter);
            game.Frames(30);
            Assert.True(game.Run.Services is { Physics3D: not null } && game.Run.Scene.Name == "Cave");
            Assert.True(game.At("Guide").Y < -0.5f); // falls in 3D
            game.Tap(Key.Enter);
        }
        Assert.Equal(23, game.Number("Guide", "visits"));
        Assert.Empty(game.Problems);
    }

    [Fact]
    public void APicture_ReplacedRenamedAndCopied_StaysOnTheObjectThatUsesIt()
    {
        using var game = new GameOnDisk();
        var png = game.Project.FullPath("Assets/hero.png");
        File.WriteAllBytes(png, AnimationTestData.Png(20, 20));
        File.WriteAllText(png + ".meta", new AssetMeta { Id = "hero-id", Type = AssetType.Texture, SliceWidth = 10, SliceHeight = 10, Costumes = ["stand", "jump", "fall"] }.Serialize());
        game.Project.Assets.Refresh(new IssueList(), false);
        var hero = game.Object("Hero", 0, 0, 0, new SpriteRenderer { Sprite = new AssetRef("hero-id"), Frame = 0 });
        game.Script(hero, "hero", "when gameStarts { costume.switch(\"fall\") }");
        game.Play().Frames(2);
        Assert.Equal(2, game.Get("Hero").GetComponent<SpriteRenderer>()!.Frame);

        // The picture is changed (bigger, one more costume), then renamed and copied: the object keeps its picture.
        File.WriteAllBytes(png, AnimationTestData.Png(20, 30));
        File.WriteAllText(png + ".meta", new AssetMeta { Id = "hero-id", Type = AssetType.Texture, SliceWidth = 10, SliceHeight = 10, Costumes = ["stand", "jump", "sit", "fall"] }.Serialize());
        game.SaveAndReopen();
        AssetEntry Asset(string id) => game.Project.Assets.Assets.Single(a => a.Id == id);
        AssetFiles.Rename(game.Project, Asset("hero-id"), "knight");
        game.SaveAndReopen();
        AssetFiles.Duplicate(game.Project, Asset("hero-id"));
        game.Play().Frames(2);
        Assert.Equal(("hero-id", 3), (game.Get("Hero").GetComponent<SpriteRenderer>()!.Sprite.Id, game.Get("Hero").GetComponent<SpriteRenderer>()!.Frame));
        Assert.EndsWith("knight.png", Asset("hero-id").RelativePath, StringComparison.Ordinal);
        Assert.Equal(2, game.Project.Assets.Assets.Count(a => a.Type == AssetType.Texture));
        Assert.True(ProjectValidator.Validate(game.Project.RootPath).IsValid);
        Assert.Empty(game.Problems);
    }
}
