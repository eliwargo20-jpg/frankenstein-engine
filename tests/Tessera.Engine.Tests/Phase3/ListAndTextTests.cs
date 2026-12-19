using System.Numerics;
using System.Text;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

public class BlockListTests
{
    private const string Items = """[ { "name": "bag", "default": ["sword", 3, true] }, { "name": "n" }, { "name": "t" } ]""";

    private static string Set(string variable, string value) => $$"""{ "block": "variables.set", "inputs": { "variable": "{{variable}}", "value": {{value}} } }""";

    private static (BlockHarness H, VisualScript S) RunScript(string body, string variables = Items)
    {
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("[" + body + "]", variables));
        h.Frames(2);
        return (h, s);
    }

    private static CompiledBlockScript Compile(string body, string variables = Items) =>
        BlockCompiler.Compile(BlockHarness.Parse(BlockHarness.Script("[" + body + "]", variables)), new IssueList());

    [Theory]
    [InlineData("""{ "block": "lists.add", "inputs": { "item": "key", "list": "bag" } }""", "sword, 3, true, key")]
    [InlineData("""{ "block": "lists.insert", "inputs": { "item": "key", "index": 1, "list": "bag" } }""", "key, sword, 3, true")]
    [InlineData("""{ "block": "lists.insert", "inputs": { "item": "key", "index": 4, "list": "bag" } }""", "sword, 3, true, key")]
    [InlineData("""{ "block": "lists.insert", "inputs": { "item": "key", "index": 9, "list": "bag" } }""", "sword, 3, true")]
    [InlineData("""{ "block": "lists.replace", "inputs": { "index": 2, "list": "bag", "item": "key" } }""", "sword, key, true")]
    [InlineData("""{ "block": "lists.replace", "inputs": { "index": 0, "list": "bag", "item": "key" } }""", "sword, 3, true")]
    [InlineData("""{ "block": "lists.delete", "inputs": { "index": 1, "list": "bag" } }""", "3, true")]
    [InlineData("""{ "block": "lists.delete", "inputs": { "index": -1, "list": "bag" } }""", "sword, 3, true")]
    [InlineData("""{ "block": "lists.clear", "inputs": { "list": "bag" } }""", "")]
    public void ListStatements_ChangeTheList(string block, string expected) =>
        Assert.Equal(expected, RunScript(block).S.GetVariable("bag").AsText());

    [Theory]
    [InlineData("""{ "block": "lists.item", "inputs": { "index": 1, "list": "bag" } }""", "sword")]
    [InlineData("""{ "block": "lists.item", "inputs": { "index": 4, "list": "bag" } }""", "")]
    [InlineData("""{ "block": "lists.numberOf", "inputs": { "item": 3, "list": "bag" } }""", "2")]
    [InlineData("""{ "block": "lists.numberOf", "inputs": { "item": "SWORD", "list": "bag" } }""", "1")]
    [InlineData("""{ "block": "lists.numberOf", "inputs": { "item": "gold", "list": "bag" } }""", "0")]
    [InlineData("""{ "block": "lists.length", "inputs": { "list": "bag" } }""", "3")]
    [InlineData("""{ "block": "lists.contains", "inputs": { "list": "bag", "item": "gold" } }""", "false")]
    [InlineData("""{ "block": "lists.join", "inputs": { "list": "bag", "separator": "-" } }""", "sword-3-true")]
    [InlineData("""{ "var": "bag" }""", "sword, 3, true")]
    public void ListReporters_ReadTheList(string value, string expected) =>
        Assert.Equal(expected, RunScript(Set("t", value)).S.GetVariable("t").AsText());

    [Fact]
    public void RandomItem_ComesFromTheList_AndIsEmptyForAnEmptyList()
    {
        var random = """{ "block": "lists.random", "inputs": { "list": "bag" } }""";
        Assert.Contains(RunScript(Set("t", random)).S.GetVariable("t").AsText(), new[] { "sword", "3", "true" });
        Assert.Equal("", RunScript(Set("t", random), """[ { "name": "bag", "default": [] }, { "name": "t" } ]""").S.GetVariable("t").AsText());
    }

    [Fact]
    public void ObjectLists_AreSeparate_AndSceneListsAreShared()
    {
        var h = new BlockHarness();
        string Json(string scope) => BlockHarness.Script("""[ { "block": "lists.add", "inputs": { "item": "x", "list": "l" } } ]""",
            $$"""[ { "name": "l", "scope": "{{scope}}", "default": ["a"] } ]""", id: scope);
        var (_, a) = h.Spawn("A", Json("object"));
        var (_, b) = h.Spawn("B", Json("object"));
        var (_, c) = h.Spawn("C", Json("scene"));
        var (_, d) = h.Spawn("D", Json("scene"));
        h.Frames(2);
        Assert.Equal("a, x", a.GetVariable("l").AsText());
        Assert.Equal("a, x", b.GetVariable("l").AsText());
        Assert.Equal("a, x, x", c.GetVariable("l").AsText());
        Assert.Equal("a, x, x", d.GetVariable("l").AsText());
        Assert.Equal("a", h.Library.Get("object")!.Variables[0].Default.AsText()); // running never edits the document
    }

    [Fact]
    public void LocalLists_StartFreshOnEveryCall()
    {
        var h = new BlockHarness();
        const string fn = """
            [ { "name": "count", "returns": "number", "locals": [ { "name": "tmp", "default": [1] } ], "body": [
                { "block": "lists.add", "inputs": { "item": 2, "list": "tmp" } },
                { "block": "functions.return", "inputs": { "value": { "block": "lists.length", "inputs": { "list": "tmp" } } } } ] } ]
            """;
        var call = """{ "block": "functions.call", "function": "count" }""";
        var (_, s) = h.Spawn("A", BlockHarness.Script($"[{Set("n", call)}, {Set("n", call)}]", """[ { "name": "n" } ]""", fn));
        h.Frames(2);
        Assert.Equal(2, s.GetVariable("n").AsNumber());
    }

    [Fact]
    public void Lists_NeverNest_AndStopGrowingAtTheLimit()
    {
        var list = new BlockList([BlockValue.Text("a")]);
        list.Add(BlockValue.List(list));
        Assert.All(list.Items, i => Assert.Equal(BlockType.Text, i.Type));
        var full = new BlockList(Enumerable.Repeat(BlockValue.Zero, BlockList.MaxItems + 5));
        Assert.Equal(BlockList.MaxItems, full.Count);
        Assert.False(full.Add(BlockValue.Zero));
        Assert.False(full.Insert(1, BlockValue.Zero));
        Assert.Equal("", list.Get(double.NaN).AsText());
    }

    [Fact]
    public void Misuse_IsAClearError()
    {
        var setList = Assert.Single(Compile(Set("bag", "1")).Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains("'bag' is a list", setList.Message);
        var notAList = Assert.Single(Compile("""{ "block": "lists.add", "inputs": { "item": 1, "list": "n" } }""").Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains("'n' is not a list", notAList.Message);
        Assert.EndsWith("inputs.list", notAList.JsonPath);
        var unknown = Assert.Single(Compile("""{ "block": "lists.add", "inputs": { "item": 1, "list": "bagg" } }""").Issues, i => i.Severity == IssueSeverity.Error);
        Assert.Contains("Unknown list 'bagg'", unknown.Message);
        Assert.Contains("No list chosen", Assert.Single(Compile("""{ "block": "lists.clear" }""").Issues, i => i.Severity == IssueSeverity.Error).Message);
    }

    [Fact]
    public void Lists_RoundTrip_AndSetVariableKeepsTheKind()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("[]", Items));
        var again = BlockHarness.Parse(doc.Serialize());
        Assert.True(again.Variables[0].IsList);
        Assert.Equal([BlockType.Text, BlockType.Number, BlockType.Boolean], again.Variables[0].Default.AsList()!.Items.Select(i => i.Type));
        Assert.False(again.Variables[1].IsList);

        var s = RunScript("").S;
        Assert.False(s.SetVariable("bag", BlockValue.Number(1)));
        Assert.False(s.SetVariable("n", BlockValue.List(new BlockList())));
        Assert.True(s.SetVariable("bag", BlockValue.List(new BlockList([BlockValue.Number(7)]))));
        Assert.Equal("7", s.GetVariable("bag").AsText());
    }

    [Fact]
    public void InvalidListItems_AreReported()
    {
        var issues = new IssueList();
        BlockScriptDocument.Deserialize(BlockHarness.Script("[]", """[ { "name": "l", "default": [1, [2]] } ]"""), issues);
        Assert.Contains(issues.Items, i => i.Severity == IssueSeverity.Error && i.JsonPath!.EndsWith("default[1]"));
    }

    [Fact]
    public void GeneratedCode_UsesListSyntax()
    {
        var code = BlockCodeGenerator.Generate(BlockHarness.Parse(BlockHarness.Script("""[ { "block": "lists.add", "inputs": { "item": "key", "list": "bag" } } ]""", Items)));
        Assert.Contains("using System.Collections.Generic;", code);
        Assert.Contains("""bag = ["sword", 3, true];""", code);
        Assert.Contains("""bag.Add("key");""", code);
    }
}

public class TextTests
{
    private static RenderQueue2D Build(Scene scene, Action<RenderQueue2D>? configure = null)
    {
        var q = new RenderQueue2D { Aspect = 2 };
        configure?.Invoke(q);
        q.Build(scene);
        return q;
    }

    private static (Vector2 Min, Vector2 Max) Area(IEnumerable<SpriteDraw> draws)
    {
        var points = draws.SelectMany(d => new[] { d.C0, d.C1, d.C2, d.C3 }).ToList();
        return (points.Aggregate(Vector2.Min), points.Aggregate(Vector2.Max));
    }

    private static Scene SceneWith(TextRenderer text, Vector3 at = default, float cameraSize = 5)
    {
        var scene = new Scene("T");
        scene.CreateObject("Camera").AddComponent(new Camera { OrthographicSize = cameraSize });
        var o = scene.CreateObject("Label");
        o.Transform!.Position = at;
        o.AddComponent(text);
        return scene;
    }

    [Fact]
    public void Font_HasTheCharactersItPromises()
    {
        foreach (var r in "AZaz09 .,!?:%+-éñßŁőΩяЖ€₽→★♥✓".EnumerateRunes()) Assert.True(BuiltInFont.Default.Has(r), r.ToString());
        Assert.False(BuiltInFont.Default.Has(new Rune('漢')));
        Assert.True(BuiltInFont.Default.Get(new Rune('漢')).Source.Width > 0); // a visible box
        Assert.False(BuiltInFont.Default.Has(new Rune(1)));
        using var png = BuiltInFont.OpenAtlas();
        Assert.Equal(0x89, png.ReadByte());
    }

    [Fact]
    public void Layout_WrapsAtSpaces_SplitsLongWords_AndKeepsLineBreaks()
    {
        Assert.Equal(1, TextLayout.Create("one two three", 1).LineCount);
        var wrapped = TextLayout.Create("one two three", 1, maxWidth: 4);
        Assert.True(wrapped.LineCount > 1);
        Assert.True(wrapped.Size.X <= 4);
        Assert.True(TextLayout.Create("aaaaaaaaaaaaaaaaaaaa", 1, maxWidth: 3) is { LineCount: > 2, Size.X: <= 3 });
        Assert.Equal(3, TextLayout.Create("a\r\n\nb", 1).LineCount);
        Assert.Equal(11, wrapped.Glyphs.Count); // no letter lost
        Assert.Empty(TextLayout.Create("a", float.NaN).Glyphs);
        Assert.Equal(TextLayout.Create("ab", 2).Size.X, TextLayout.Create("ab", 1).Size.X * 2, 3);
    }

    [Fact]
    public void WorldText_IsCenteredOnItsObject()
    {
        var (min, max) = Area(Build(SceneWith(new TextRenderer { Text = "HH", Size = 1 }, new Vector3(3, 2, 0))).Sprites);
        Assert.Equal(3, (min.X + max.X) / 2, 1);
        Assert.InRange(2, min.Y, max.Y);
    }

    [Theory]
    [InlineData(TextAnchor.TopLeft, -10, 5)]
    [InlineData(TextAnchor.Center, 0, 0)]
    [InlineData(TextAnchor.BottomRight, 10, -5)]
    public void ScreenText_StaysInItsCorner_WhateverTheCameraDoes(TextAnchor anchor, float x, float y)
    {
        var scene = SceneWith(new TextRenderer { Text = "Hi", Size = 1, Anchor = anchor, BackgroundColor = Color.White }, cameraSize: 20);
        scene.Objects[0].Transform!.Position = new Vector3(50, 50, 0);
        var q = Build(scene);
        Assert.All(q.Sprites, d => Assert.True(d.Screen));
        var (min, max) = Area(q.Sprites);
        Assert.InRange(x, min.X - 0.2f, max.X + 0.2f);
        Assert.InRange(y, min.Y - 0.2f, max.Y + 0.2f);
        Assert.True(min.X >= -10.2f && max.X <= 10.2f && min.Y >= -5.2f && max.Y <= 5.2f); // only the soft edge may stick out

        // The editor shows it in the camera's frame: 4 times larger (camera 20 vs 5) around (50, 50).
        var (eMin, eMax) = Area(Build(scene, e => e.ScreenInWorld = true).Sprites);
        Assert.Equal(50 + min.X * 4, eMin.X, 2);
        Assert.Equal(50 + max.Y * 4, eMax.Y, 2);
    }

    [Fact]
    public void ScreenText_SortsAboveTheWorld_AndHiddenTextDrawsNothing()
    {
        var text = new TextRenderer { Text = "x", Anchor = TextAnchor.Top, Layer = -5 };
        var scene = SceneWith(text);
        scene.CreateObject("Sprite").AddComponent(new SpriteRenderer { Layer = 100 });
        Assert.True(Build(scene).Sprites[^1].Screen);
        text.Visible = false;
        Assert.DoesNotContain(Build(scene).Sprites, d => d.TextureId == BuiltInFont.TextureId);
    }

    [Fact]
    public void WorldText_In3D_BecomesALabel_AndIsDroppedBehindTheCamera()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1, 2, 0.1f, 100);
        var front = Build(SceneWith(new TextRenderer { Text = "x" }), q => q.Projection3D = view);
        Assert.True(Assert.Single(front.Sprites).Screen);
        Assert.Empty(Build(SceneWith(new TextRenderer { Text = "x" }, new Vector3(0, 0, 20)), q => q.Projection3D = view).Sprites);
    }

    [Fact] // acceptance test 5: create a variable, change it, display it
    public void Text_ShowsVariables_AsTheyChange()
    {
        var h = new BlockHarness();
        const string variables = """[ { "name": "score", "scope": "scene", "default": 5 }, { "name": "hp", "default": 3 }, { "name": "bag", "scope": "scene", "default": ["a", "b"] } ]""";
        var (player, _) = h.Spawn("Player", BlockHarness.Script("""
            [ { "block": "logic.wait", "inputs": { "seconds": 0.5 } },
              { "block": "variables.change", "inputs": { "variable": "score", "amount": 10 } },
              { "block": "variables.set", "inputs": { "variable": "hp", "value": 1 } } ]
            """, variables));
        var own = player.AddComponent(new TextRenderer { Text = "HP {hp}" });
        var hud = h.Scene.CreateObject("HUD").AddComponent(new TextRenderer { Text = "Score: {score} {{Score}} {bag} {hp} {nope} {" });
        Assert.Equal("HP {hp}", own.DisplayText); // not running: as written
        h.Frames(2);
        Assert.Equal("Score: 5 {5} a, b {hp} {nope} {", hud.DisplayText); // start values show before any change; hp belongs to another object
        Assert.Equal("HP 3", own.DisplayText);
        h.Frames(60);
        Assert.StartsWith("Score: 15 {15}", hud.DisplayText);
        Assert.Equal("HP 1", own.DisplayText);
    }

    [Fact]
    public void TextBlocks_ChangeTexts()
    {
        var h = new BlockHarness();
        var label = h.Scene.CreateObject("Label").AddComponent(new TextRenderer());
        var (me, s) = h.Spawn("Me", BlockHarness.Script("""
            [ { "block": "text.setOf", "inputs": { "object": "Label", "text": "You win!" } },
              { "block": "text.set", "inputs": { "text": 42 } },
              { "block": "text.setSize", "inputs": { "size": 2 } },
              { "block": "text.setColor", "inputs": { "color": "#FF0000" } },
              { "block": "variables.set", "inputs": { "variable": "t", "value": { "block": "text.get", "inputs": { "object": "Label" } } } },
              { "block": "graphics.hide" } ]
            """, """[ { "name": "t" } ]"""));
        var mine = me.AddComponent(new TextRenderer());
        h.Frames(2);
        Assert.Equal("You win!", label.Text);
        Assert.Equal("You win!", s.GetVariable("t").AsText());
        Assert.Equal(("42", 2f, 255, false), (mine.Text, mine.Size, (int)mine.Color.R8, mine.Visible));
    }

    [Fact]
    public void Say_ShowsABubble_AndSayForWaitsUntilItIsGone()
    {
        var h = new BlockHarness();
        var (o, s) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "text.sayFor", "inputs": { "text": "Hi", "seconds": 1 } },
              { "block": "variables.set", "inputs": { "variable": "done", "value": true } },
              { "block": "logic.wait", "inputs": { "seconds": 0.5 } },
              { "block": "text.say", "inputs": { "text": "Bye" } },
              { "block": "logic.wait", "inputs": { "seconds": 0.5 } },
              { "block": "text.say", "inputs": { "text": "" } } ]
            """, """[ { "name": "done", "default": false } ]"""));
        h.Frames(30);
        Assert.Equal("Hi", s.SpeechBubble);
        Assert.False(s.GetVariable("done").AsBool());
        Assert.Contains(Build(h.Scene).Sprites, d => d.TextureId == BuiltInFont.TextureId);
        h.Frames(40);
        Assert.Equal("", s.SpeechBubble);
        Assert.True(s.GetVariable("done").AsBool());
        h.Frames(35);
        Assert.Equal("Bye", s.SpeechBubble);
        h.Frames(40);
        Assert.Equal("", s.SpeechBubble);
        Assert.DoesNotContain(Build(h.Scene).Sprites, d => d.TextureId == BuiltInFont.TextureId);
        Assert.NotNull(o);
    }

    [Fact]
    public void Bubble_StaysInsideTheView_AndAnObjectHasOnlyOne()
    {
        var h = new BlockHarness();
        h.Scene.CreateObject("Camera").AddComponent(new Camera { OrthographicSize = 5 });
        var (o, first) = h.Spawn("A", BlockHarness.Script("[]"), new Vector2(9.9f, 4.9f));
        var second = o.AddComponent(new VisualScript { Script = new AssetRef("s") });
        first.Say("one");
        second.Say("Something long enough to need more than a single line");
        Assert.Equal("", first.SpeechBubble);
        var (min, max) = Area(Build(h.Scene).Sprites);
        Assert.True(min.X >= -10 && max.X <= 10.1f && min.Y >= -5 && max.Y <= 5.1f);
    }

    [Fact]
    public void SayFor_IsRejectedInInstantBlocks()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("[]", functions: """[ { "name": "f", "instant": true, "body": [ { "block": "text.sayFor" } ] } ]"""));
        Assert.Contains(BlockCompiler.Compile(doc, new IssueList()).Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("text.sayFor"));
        var code = BlockCodeGenerator.Generate(BlockHarness.Parse(BlockHarness.Script("""[ { "block": "text.sayFor", "inputs": { "text": "Hi", "seconds": 1 } } ]""")));
        Assert.Contains("IEnumerator OnGameStart()", code);
        Assert.Contains("""yield return SayFor("Hi", 1);""", code);
    }

    [Fact]
    public void UnsupportedCharacters_AreAWarning()
    {
        var issues = new IssueList();
        TextValidation.Validate(SceneWith(new TextRenderer { Text = "Hi 漢字\n\tok" }), issues);
        var w = Assert.Single(issues.Items);
        Assert.Equal((TextValidation.UnsupportedCharacter, IssueSeverity.Warning, "objects[1].components[1].text"), (w.Code, w.Severity, w.JsonPath));
        Assert.Contains("漢 字", w.Message);
    }
}
