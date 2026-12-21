using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

public class VariableToolsTests
{
    private static BlockScriptDocument Doc() => BlockCode.Parse("""
        script "A"
        var score = 0
        var bag = [1, 2]
        when gameStarts {
            score = score + 1
        }
        """).Document!;

    [Fact]
    public void Rename_ChangesEveryBlockThatNamesIt()
    {
        var doc = Doc();
        Assert.Equal(2, VariableTools.Uses(doc, "SCORE").Count);
        Assert.Equal(2, VariableTools.Rename(doc, doc.Variables[0], "points"));
        Assert.Equal("points", doc.Variables[0].Name);
        Assert.Empty(VariableTools.Uses(doc, "score"));
        var issues = BlockCompiler.Compile(doc, new IssueList()).Issues;
        Assertions.NoErrors(issues);
    }

    [Fact]
    public void Rename_LeavesACustomBlocksOwnVariableAlone_AndRefusesToHideBehindIt()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script(
            """[ { "block": "variables.set", "inputs": { "variable": "score", "value": 1 } } ]""",
            """[ { "name": "score", "default": 0 }, { "name": "lives", "default": 3 } ]""",
            functions: """[ { "name": "Own", "locals": [ { "name": "score", "default": 0 } ], "body": [ { "block": "variables.set", "inputs": { "variable": "score", "value": 5 } } ] } ]"""));
        Assert.Equal(1, VariableTools.Rename(doc, doc.Variables[0], "points"));
        Assert.Equal("score", doc.Functions[0].Body[0].Inputs["variable"].Literal!.Value.AsText());
        Assert.Contains("custom block 'Own'", VariableTools.WhyNot(doc, doc.Variables[1], "Score"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a{b")]
    [InlineData("BAG")]
    public void BadNames_AreRefused(string name)
    {
        var doc = Doc();
        Assert.NotNull(VariableTools.WhyNot(doc, doc.Variables[0], name));
        Assert.Throws<ArgumentException>(() => VariableTools.Rename(doc, doc.Variables[0], name));
    }

    [Fact]
    public void OnlyTheCase_CanChange()
    {
        var doc = Doc();
        Assert.Null(VariableTools.WhyNot(doc, doc.Variables[0], "Score"));
    }

    [Fact]
    public void TextsThatShowTheVariable_AreRenamedToo()
    {
        Assert.Equal("Score: {points} of {max}", VariableTools.RenameInText("Score: { Score } of {max}", "score", "points"));
        var doc = BlockHarness.Parse(BlockHarness.Script("""[ { "block": "text.set", "inputs": { "text": "S {score}" } }, { "block": "text.say", "inputs": { "text": "{score}" } } ]""", """[ { "name": "score", "default": 0 } ]"""));
        VariableTools.Rename(doc, doc.Variables[0], "p$1");
        var body = doc.Scripts[0].Body;
        Assert.Equal("S {p$1}", body[0].Inputs["text"].Literal!.Value.AsText());
        Assert.Equal("{score}", body[1].Inputs["text"].Literal!.Value.AsText()); // "say" shows the text as it is
    }

    [Fact]
    public void ShownOnScreen_IsSaved_AndSurvivesTheTextForm()
    {
        var doc = Doc();
        Assert.DoesNotContain("\"show\"", doc.Serialize());
        foreach (var v in doc.Variables) v.Show = true;
        Assert.All(BlockHarness.Parse(doc.Serialize()).Variables, v => Assert.True(v.Show));
        var again = BlockCode.Parse(BlockCode.Print(doc)).Document!;
        Assert.All(again.Variables, v => Assert.True(v.Show));
        Assert.Equal("1, 2", again.Variables[1].Default.AsText());
    }
}

public class VariableMonitorTests
{
    private static RenderQueue2D Draw(BlockHarness h)
    {
        var q = new RenderQueue2D();
        q.Build(h.Scene);
        return q;
    }

    /// <summary>A box is drawn as nine pieces.</summary>
    private static int Boxes(BlockHarness h) => Draw(h).Sprites.Count(s => s.Layer == int.MaxValue && s.Order == 0) / 9;

    private static string Block(string id, string input, string name) => $$"""{ "block": "{{id}}", "inputs": { "{{input}}": "{{name}}" } }""";

    [Fact]
    public void CheckedVariables_ShowABox_AndBlocksSwitchThem()
    {
        var h = new BlockHarness();
        h.Spawn("A", BlockHarness.Script($"[ {Block("variables.hide", "variable", "a")}, {Block("lists.show", "list", "l")}, {Block("dictionaries.show", "dictionary", "d")} ]",
            """[ { "name": "a", "default": 1, "show": true }, { "name": "b", "default": 2, "show": true }, { "name": "l", "default": [1] }, { "name": "d", "default": { "k": 1 } }, { "name": "g", "scope": "global", "default": 7, "show": true } ]"""));
        h.Frames(1);
        Assert.Equal(["g"], SharedVariables.For(h.Services).Shown().Select(s => s.Name));
        Assert.Equal(7, SharedVariables.For(h.Services).Shown().Single().Value.AsNumber());
        Assert.Equal(4, Boxes(h)); // b, l, d and g
    }

    [Fact]
    public void SharedVariables_ShowOnce_AndLaterObjectsDontBringThemBack()
    {
        const string Vars = """[ { "name": "g", "scope": "scene", "default": 0, "show": true } ]""";
        var h = new BlockHarness();
        h.Spawn("A", BlockHarness.Script("[]", Vars, id: "a"));
        h.Spawn("B", BlockHarness.Script("[]", Vars, id: "b"));
        h.Frames(1);
        Assert.Equal(1, Boxes(h));
        SharedVariables.For(h.Services).Show(VariableScope.Scene, "G", false);
        h.Spawn("C", BlockHarness.Script("[]", Vars, id: "c"));
        h.Frames(2);
        Assert.Equal(0, Boxes(h));
    }

    [Fact]
    public void ManyBoxes_StartNewColumns_AndStopAtTheEdgeOfTheScreen()
    {
        var q = new RenderQueue2D();
        for (int i = 0; i < 2000; i++) q.AddMonitor("v" + i, "1");
        int boxes = q.Sprites.Count(s => s.Order == 0) / 9;
        Assert.InRange(boxes, 40, 1500);
        q.Clear();
        q.AddMonitor("v", new string('x', 10));
        Assert.Equal(9, q.Sprites.Count(s => s.Order == 0));
    }

    [Fact]
    public void ACustomBlocksOwnVariable_CantBeShown()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("[]", "[]",
            functions: $$"""[ { "name": "Own", "locals": [ { "name": "x", "default": 0 } ], "body": [ {{Block("variables.show", "variable", "x")}} ] } ]"""));
        var issues = BlockCompiler.Compile(doc, new IssueList()).Issues;
        Assert.Contains(issues, i => i.Message.Contains("only exists inside this custom block"));
    }
}

public class ThinkAndAskTests
{
    private const string Vars = """[ { "name": "name", "default": "" }, { "name": "moved", "default": 0 } ]""";
    private const string AskName = """{ "block": "input.ask", "inputs": { "question": "Name?" } }, { "block": "variables.set", "inputs": { "variable": "name", "value": { "block": "input.answer" } } }""";

    [Fact]
    public void Think_ShowsAThought_UntilSomethingIsSaid()
    {
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("""[ { "block": "text.think", "inputs": { "text": "hm" } }, { "block": "logic.wait", "inputs": { "seconds": 0.1 } }, { "block": "text.say", "inputs": { "text": "hi" } } ]"""));
        h.Frames(1);
        Assert.True(s.IsThinking);
        h.Frames(12);
        Assert.False(s.IsThinking);
    }

    [Fact]
    public void Ask_WaitsForEnter_AndAnswerHoldsTheText()
    {
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("[" + AskName + "]", Vars));
        h.Frames(3);
        var ask = h.Services.Get<AskPrompt>()!;
        Assert.Equal("Name?", ask.Current);
        h.Frames(1, _ => h.Keys.AddText("Zoé!"));
        h.Frames(1, _ => h.Keys.SetKey(Key.Backspace, true));
        h.Keys.SetKey(Key.Backspace, false);
        Assert.Equal("Zoé", ask.Typed);
        Assert.Equal("", s.GetVariable("name").AsText());
        var q = new RenderQueue2D();
        q.Build(h.Scene);
        Assert.Contains(q.Sprites, d => d.Layer == int.MaxValue);
        h.Frames(1, _ => h.Keys.SetKey(Key.Enter, true));
        h.Frames(2);
        Assert.Null(ask.Current);
        Assert.Equal("Zoé", s.GetVariable("name").AsText());
    }

    [Fact]
    public void WhileTyping_KeysDontControlTheGame_AndComeBackAfterwards()
    {
        var h = new BlockHarness();
        h.Spawn("A", BlockHarness.Script("[" + AskName + "]", Vars));
        h.Frames(3);
        h.Keys.SetKey(Key.D, true);
        h.Keys.SetKey(Key.Escape, true);
        Assert.True(h.Services.Input.IsKeyDown(Key.Escape));
        Assert.False(h.Services.Input.IsKeyDown(Key.D));
        Assert.Equal(0, h.Services.Input.GetAxis("MoveX"));
        h.Services.Get<AskPrompt>()!.Submit("x");
        h.Frames(3);
        Assert.True(h.Services.Input.IsKeyDown(Key.D));
        Assert.Equal(1, h.Services.Input.GetAxis("MoveX"));
    }

    [Fact]
    public void TwoQuestions_ComeOneAfterTheOther_AndADeletedObjectsQuestionGoes()
    {
        var h = new BlockHarness();
        var (a, _) = h.Spawn("A", BlockHarness.Script("[" + AskName + "]", Vars, id: "a"));
        var (_, b) = h.Spawn("B", BlockHarness.Script("[" + AskName.Replace("Name?", "Second?") + "]", Vars, id: "b"));
        h.Frames(2);
        var ask = h.Services.Get<AskPrompt>()!;
        Assert.Equal("Name?", ask.Current);
        h.Frames(1, _ => h.Keys.AddText("half"));
        h.Scene.Remove(a.Id);
        h.Frames(2);
        Assert.Equal("Second?", ask.Current);
        Assert.Equal("", ask.Typed);
        ask.Submit("b");
        h.Frames(2);
        Assert.Equal("b", b.GetVariable("name").AsText());
    }

    [Fact]
    public void SimulatedTyping_TypesOneCharacterPerFrame()
    {
        var script = SimulatedInputScript.Parse("Type=Hi you@3");
        Assert.Equal("Type=Hi you@3", script.ToString());
        var state = new InputState();
        var typed = "";
        for (int f = 0; f < 20; f++) { script.Apply(state, f); typed += state.TypedText; state.NextFrame(); }
        Assert.Equal("Hi you", typed);
        Assert.False(SimulatedInputScript.TryParse("Type=@3", out _, out _));
    }
}

public class EffectAndColorTests
{
    private sealed class Pictures : IImagePixels
    {
        public ImagePixels? Get(string assetId) => assetId != "ring" ? null
            : new ImagePixels(2, 1, [255, 255, 255, 255, 255, 255, 255, 0]); // left half solid, right half see-through
    }

    private static (BlockHarness H, GameObject Me, VisualScript S, SpriteRenderer Wall) Touch(string color, Vector2 wallAt)
    {
        var h = new BlockHarness();
        h.Services.Register<IImagePixels>(new Pictures());
        var (me, s) = h.Spawn("Me", BlockHarness.Script($$"""[ { "block": "logic.forever", "branches": { "body": [ { "block": "variables.set", "inputs": { "variable": "hit", "value": { "block": "graphics.isTouchingColor", "inputs": { "color": "{{color}}" } } } } ] } } ]""",
            """[ { "name": "hit", "default": false } ]"""));
        me.AddComponent(new SpriteRenderer());
        var wall = h.Scene.CreateObject("Wall");
        wall.Transform!.Position = new Vector3(wallAt, 0);
        var sprite = wall.AddComponent(new SpriteRenderer { Color = new Color(1, 0, 0, 1) });
        return (h, me, s, sprite);
    }

    [Theory]
    [InlineData("#FF0000", 0.9f, true)]
    [InlineData("#FF0000", 1.2f, false)]
    [InlineData("#0000FF", 0.5f, false)]
    [InlineData("nonsense", 0.5f, false)]
    public void TouchingColor_LooksAtWhatIsUnderTheSprite(string color, float x, bool expected)
    {
        var (h, _, s, _) = Touch(color, new Vector2(x, 0));
        h.Frames(2);
        Assert.Equal(expected, s.GetVariable("hit").AsBool());
    }

    [Fact]
    public void TouchingColor_IgnoresSeeThroughPartsOfThePicture()
    {
        var (h, me, s, wall) = Touch("#FF0000", new Vector2(0.75f, 0));
        me.GetComponent<SpriteRenderer>()!.Sprite = new AssetRef("ring");
        h.Frames(2);
        Assert.False(s.GetVariable("hit").AsBool());
        me.GetComponent<SpriteRenderer>()!.FlipX = true;
        h.Frames(2);
        Assert.True(s.GetVariable("hit").AsBool());
        wall.Visible = false;
        h.Frames(2);
        Assert.False(s.GetVariable("hit").AsBool());
    }

    [Fact]
    public void EffectBlocks_ChangeWhatIsDrawn_AndAreNotSaved()
    {
        static string Fx(string block, string effect, int amount) => $$"""{ "block": "graphics.{{block}}", "inputs": { "effect": "{{effect}}", "amount": {{amount}} } }""";
        var h = new BlockHarness();
        var (o, _) = h.Spawn("A", BlockHarness.Script($"[ {Fx("setEffect", "ghost", 50)}, {Fx("changeEffect", "ghost", 25)}, {Fx("changeEffect", "whirl", 90)}, {Fx("setEffect", "brightness", 500)} ]"));
        var sprite = o.AddComponent(new SpriteRenderer());
        h.Frames(1);
        Assert.Equal((75f, 90f, 100f), (sprite.Effects.Ghost, sprite.Effects.Whirl, sprite.Effects.Brightness));
        var q = new RenderQueue2D();
        q.Build(h.Scene);
        var draw = q.Sprites.Single(d => d.Owner == o);
        Assert.Equal(0.25f, draw.Color.A, 3);
        Assert.Same(sprite.Effects, draw.Effects);
        Assert.DoesNotContain("ffects", new Serialization.SceneSerializer().Serialize(h.Scene));
    }

    [Fact]
    public void ClearEffects_TurnsAllOff()
    {
        var h = new BlockHarness();
        var (o, _) = h.Spawn("A", BlockHarness.Script("""[ { "block": "graphics.clearEffects" } ]"""));
        var sprite = o.AddComponent(new SpriteRenderer { Effects = new SpriteEffects { Whirl = 5 } });
        h.Frames(1);
        Assert.False(sprite.Effects.ChangesPicture);
    }

    [Fact]
    public void ColorEffect_TurnsTheHue()
    {
        var c = new SpriteEffects { Color = 200f / 3 }.Apply(new Color(1, 0, 0, 1));
        Assert.Equal((0f, 1f, 0f), (MathF.Round(c.R, 2), MathF.Round(c.G, 2), MathF.Round(c.B, 2)));
        Assert.Equal(Color.White, new SpriteEffects { Brightness = 100 }.Apply(new Color(0, 0, 0, 1)));
        Assert.Same(SpriteEffects.None, SpriteEffects.None.With("ghost", double.NaN));
    }
}
