using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics2D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Copied objects and blocks arrive complete, wherever they are pasted, and nothing else on the clipboard does harm.</summary>
public sealed class ClipTests
{
    private static readonly SceneSerializer Serializer = new();

    private static List<GameObject> Paste(string text, Scene into, GameObject? inside = null) => Paste(text, into, out _, inside);
    private static List<GameObject> Paste(string text, Scene into, out int lost, GameObject? inside = null) =>
        ObjectClip.Read(text, Serializer)!.AddTo(into, Serializer, inside, out lost);

    /// <summary>A "Hero" at (5, 2) with a "Hand" at (1, 0) that holds a "Sword", and a camera that follows the hero.</summary>
    private static (Scene Scene, GameObject Hero, GameObject Hand, GameObject Camera) Level()
    {
        var scene = new Scene("Level");
        var hero = scene.CreateObject("Hero");
        hero.Tag = "Player";
        hero.Transform!.Position = new(5, 2, 0);
        hero.AddComponent(new SpriteRenderer { Order = 7 });
        var hand = scene.CreateObject("Hand", hero.Id);
        hand.Transform!.Position = new(1, 0, 0);
        scene.CreateObject("Sword", hand.Id);
        var camera = scene.CreateObject("Eye");
        camera.AddComponent(new CameraFollow2D { Target = new EntityRef(hero.Id) });
        return (scene, hero, hand, camera);
    }

    [Fact]
    public void Objects_InTheSameScene_AreNewOnesNextToTheOriginal()
    {
        var (scene, hero, _, _) = Level();
        var copy = Assert.Single(Paste(ObjectClip.Write(scene, [hero], Serializer), scene));
        Assert.Equal(["Hero", "Hand", "Sword", "Hero (1)", "Hand", "Sword", "Eye"], scene.Objects.Select(o => o.Name).ToArray());
        Assert.Equal(("Player", new Vector3(5, 2, 0), 7), (copy.Tag, copy.Transform!.Position, copy.GetComponent<SpriteRenderer>()!.Order));
        Assert.Equal(scene.Objects.Count, scene.Objects.Select(o => o.Id).Distinct().Count());
        var parts = scene.Objects.SelectMany(o => o.Components).Select(c => c.Id).ToList();
        Assert.Equal(parts.Count, parts.Distinct().Count());
        Assert.Same(copy, scene.Find(scene.GetDescendants(copy.Id).First().ParentId));
    }

    [Fact]
    public void Links_BetweenCopiedObjects_PointToTheCopies_AndOthersStayOrAreEmptied()
    {
        var (scene, hero, _, camera) = Level();
        var both = Paste(ObjectClip.Write(scene, [hero, camera], Serializer), scene, out int lost);
        Assert.Equal((0, both[0].Id), (lost, both[1].GetComponent<CameraFollow2D>()!.Target.Id));
        var alone = ObjectClip.Write(scene, [camera], Serializer);
        Assert.Equal(hero.Id, Paste(alone, scene, out lost)[0].GetComponent<CameraFollow2D>()!.Target.Id);
        Assert.Equal(0, lost);
        Assert.True(Paste(alone, new Scene("Other"), out lost)[0].GetComponent<CameraFollow2D>()!.Target.IsEmpty);
        Assert.Equal(1, lost);
    }

    [Fact]
    public void CutObjects_GetTheirIdsBackOnce_SoLinksToThemStillWork()
    {
        var (scene, hero, _, camera) = Level();
        var text = ObjectClip.Write(scene, [hero], Serializer);
        scene.Remove(hero.Id);
        var back = Paste(text, scene)[0];
        Assert.Equal(("Hero", hero.Id), (back.Name, back.Id));
        Assert.Same(back, scene.Find(camera.GetComponent<CameraFollow2D>()!.Target.Id));
        Assert.Equal(["Hand", "Sword"], scene.GetDescendants(back.Id).Select(o => o.Name).ToArray());
        Assert.NotEqual(hero.Id, Paste(text, scene)[0].Id);
        Assert.NotEqual(hero.Id, Paste(text, new Scene("Other"))[0].Id);
        AssertReadsCleanly(scene);
    }

    [Fact]
    public void ChildObject_GoesBackIntoItsParent_OrToTheSamePlaceInAnotherScene_OrInside()
    {
        var (scene, hero, hand, camera) = Level();
        var text = ObjectClip.Write(scene, [hand], Serializer);
        Assert.Equal(hero.Id, Paste(text, scene)[0].ParentId);
        var other = new Scene("Other");
        var alone = Paste(text, other)[0];
        Assert.Equal((null, new Vector3(6, 2, 0)), (alone.ParentId, alone.Transform!.Position));
        var held = Paste(text, scene, camera)[0];
        Assert.Equal((camera.Id, new Vector3(1, 0, 0)), (held.ParentId, held.Transform!.Position));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Hello!")]
    [InlineData("{")]
    [InlineData("""{ "name": "package", "version": "1.0" }""")]
    [InlineData("""{ "frankensteinClipboard": 5 }""")]
    [InlineData("""{ "frankensteinClipboard": "objects" }""")]
    [InlineData("""{ "frankensteinClipboard": "objects", "content": { "formatVersion": 999, "objects": [] } }""")]
    [InlineData("""{ "frankensteinClipboard": "objects", "content": { "formatVersion": 1, "id": "a", "name": "A", "objects": [5, {}] } }""")]
    [InlineData("""{ "frankensteinClipboard": "blocks", "content": { "formatVersion": 1, "id": "a", "scripts": [] } }""")]
    [InlineData("""{ "frankensteinClipboard": "blocks", "customBlock": "gone", "content": { "formatVersion": 1, "id": "a", "scripts": [] } }""")]
    public void OtherTexts_AreNothingToPaste(string? text)
    {
        Assert.Null(ObjectClip.Read(text, Serializer));
        Assert.Null(BlockClip.Read(text));
    }

    [Fact]
    public void BrokenObjects_ComeAsFarAsTheyCanBeRead_AndSayWhatIsWrong()
    {
        var clip = ObjectClip.Read("""
            { "frankensteinClipboard": "objects", "roots": [ { "id": "a", "x": "far" }, 7 ], "content": { "formatVersion": 1, "id": "s", "name": "S", "objects": [
              { "id": "a", "name": "A", "parent": "b", "components": [ { "type": "Transform", "position": [1, 2, 0] }, { "type": "FromAnotherProject", "speed": 5 } ] },
              { "id": "b", "name": "B", "parent": "a", "components": [] },
              { "id": "a", "name": "Twice", "components": [] } ] } }
            """, Serializer)!;
        Assert.Equal(2, clip.Count);
        Assert.Contains(clip.Unreadable, u => u.Contains("FromAnotherProject"));
        var scene = new Scene("S2");
        clip.AddTo(scene, Serializer, null, out _);
        Assert.Equal(2, scene.Objects.Count);
        Assert.False(SceneSerializer.HasDamage(scene));
        Assert.Contains("FromAnotherProject", Serializer.Serialize(scene)); // kept, for when its script is there
    }

    private static void AssertReadsCleanly(Scene scene)
    {
        var issues = new IssueList();
        Assert.NotNull(Serializer.Deserialize(Serializer.Serialize(scene), issues));
        Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
    }

    // ------------------------------------------------------------------------------------------------ blocks

    private static BlockNode Set(string variable, double value)
    {
        var n = new BlockNode("variables.set");
        n.Inputs["variable"] = new BlockArg(BlockValue.Text(variable));
        n.Inputs["value"] = new BlockArg(BlockValue.Number(value));
        return n;
    }

    /// <summary>Calls "jump", which calls "land"; those use score and speed. "unused" is not used by anything.</summary>
    private static BlockScriptDocument Script()
    {
        var doc = new BlockScriptDocument { Name = "Hero" };
        doc.Variables.Add(new() { Name = "score", Scope = VariableScope.Global, Default = BlockValue.Number(3) });
        doc.Variables.Add(new() { Name = "speed" });
        doc.Variables.Add(new() { Name = "unused" });
        var jump = new BlockFunction { Name = "jump" };
        jump.Body.Add(new BlockNode("functions.call") { Function = "land" });
        jump.Body.Add(Set("speed", 5));
        var land = new BlockFunction { Name = "land" };
        land.Body.Add(Set("score", 1));
        doc.Functions.AddRange([jump, land]);
        var s = new BlockStack();
        s.Body.AddRange([Set("score", 0), new BlockNode("functions.call") { Function = "jump" }]);
        doc.Scripts.Add(s);
        return doc;
    }

    private static string[] Errors(BlockScriptDocument doc) =>
        BlockCompiler.Compile(doc, new IssueList()).Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message).ToArray();

    [Fact]
    public void Blocks_BringWhatTheyUse_AndRunInAnotherScript()
    {
        var from = Script();
        var before = from.Serialize();
        var text = BlockClip.Write(from, from.Scripts[0].Event, from.Scripts[0].Body)!;
        Assert.Equal(before, from.Serialize());
        var into = new BlockScriptDocument { Name = "Other" };
        var pasted = BlockClip.Read(text)!.AddTo(into, new(100, 50));
        Assert.Equal(["score", "speed"], into.Variables.Select(v => v.Name).Order().ToArray());
        Assert.Equal((VariableScope.Global, 3.0), (into.Variables.Single(v => v.Name == "score").Scope, into.Variables.Single(v => v.Name == "score").Default.AsNumber()));
        Assert.Equal(["jump", "land"], into.Functions.Select(f => f.Name).Order().ToArray());
        Assert.Equal(["jump", "land", "score", "speed"], pasted.Added.Order().ToArray());
        Assert.Same(into.Scripts[0].Event, pasted.First);
        Assert.Equal(new Vector2(100, 50), into.Scripts[0].Position);
        Assert.NotEqual(from.Scripts[0].Id, into.Scripts[0].Id);
        Assert.Empty(Errors(into));
    }

    [Fact]
    public void Blocks_UseWhatIsThere_ButNeverSomethingElseWithTheSameName()
    {
        var from = Script();
        var text = BlockClip.Write(from, null, from.Scripts[0].Body)!;
        var same = Script();
        Assert.Empty(BlockClip.Read(text)!.AddTo(same, default).Added);
        Assert.Equal((3, 2), (same.Variables.Count, same.Functions.Count));

        var into = new BlockScriptDocument();
        into.Variables.Add(new() { Name = "Score", Default = BlockValue.List(new BlockList([])) });
        var land = new BlockFunction { Name = "land" };
        land.Parameters.Add(new("height", BlockType.Number));
        into.Functions.Add(land);
        Assert.Equal(["jump", "land 2", "score 2", "speed"], BlockClip.Read(text)!.AddTo(into, default).Added.Order().ToArray());
        Assert.True(into.Variables[0].IsList);
        Assert.Equal("land 2", into.Functions.Single(f => f.Name == "jump").Body[0].Function);
        Assert.Empty(Errors(into));
    }

    [Fact]
    public void CustomBlock_PastedWhereItIs_BecomesAnotherOne()
    {
        var doc = Script();
        var land = doc.Functions[1];
        land.Body.Add(new BlockNode("functions.call") { Function = "land" });
        var clip = BlockClip.Read(BlockClip.Write(doc, land))!;
        Assert.Null(clip.AddTo(doc, new(10, 20)).First);
        var copy = doc.Functions[^1];
        Assert.Equal(("land 2", new Vector2(10, 20), "land 2"), (copy.Name, copy.Position, copy.Body[1].Function));
        Assert.Equal("land", doc.Functions[0].Body[0].Function);
        clip.AddTo(doc, default);
        Assert.Equal("land 3", doc.Functions[^1].Name);
    }

    [Fact]
    public void OwnVariableOfACustomBlock_DoesNotBringTheOtherOneWithThatName()
    {
        var doc = Script();
        doc.Functions[0].Locals.Add(new() { Name = "speed" });
        var into = new BlockScriptDocument();
        BlockClip.Read(BlockClip.Write(doc, null, [doc.Functions[0].Body[1]]))!.AddTo(into, default);
        Assert.Empty(into.Variables);
    }

    [Fact]
    public void FullScript_RefusesBlocks()
    {
        var from = Script();
        var clip = BlockClip.Read(BlockClip.Write(from, null, from.Scripts[0].Body))!;
        var full = new BlockScriptDocument();
        var s = new BlockStack();
        for (int i = 0; i < BlockScriptDocument.MaxBlocks - 2; i++) s.Body.Add(Set("a", i));
        full.Scripts.Add(s);
        Assert.NotNull(clip.WhyNot(full));
        Assert.Null(clip.WhyNot(new BlockScriptDocument()));
    }
}
