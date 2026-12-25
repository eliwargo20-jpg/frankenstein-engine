using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase3;

/// <summary>Screen elements: where they are, what they draw and what the mouse and blocks do with them. The screen is 1280 × 720 pixels, so 72 pixels are 1 unit.</summary>
public class ScreenElementTests
{
    private const float Aspect = 1280f / 720;

    private static T Add<T>(Scene scene, string name, Action<T>? set = null, GameObject? parent = null, float x = 0, float y = 0) where T : UiElement, new()
    {
        var o = scene.CreateObject(name, parent?.Id);
        o.Transform!.Position = new Vector3(x, y, 0);
        var e = o.AddComponent(new T());
        set?.Invoke(e);
        return e;
    }

    private static Vector2 Pixel(float x, float y) => new(640 + x * 72, 360 - y * 72);
    private static void Point(BlockHarness h, float x, float y) => h.Keys.SetMousePosition(Pixel(x, y));

    private static void Click(BlockHarness h, float x, float y)
    {
        Point(h, x, y);
        h.Keys.SetMouseButton(MouseButton.Left, true);
        h.Frames(1);
        h.Keys.SetMouseButton(MouseButton.Left, false);
        h.Frames(2);
    }

    private static string Hat(string block, string element) => $$"""{ "block": "{{block}}", "inputs": { "element": "{{element}}" } }""";
    private const string Count = """[ { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } } ]""";
    private const string N = """[ { "name": "n", "default": 0 } ]""";

    // ---- layout ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(UiAnchor.TopLeft, -8.8889f, 4)]
    [InlineData(UiAnchor.Center, -1, -0.5f)]
    [InlineData(UiAnchor.BottomRight, 6.8889f, -5)]
    public void Anchor_PutsTheElementInItsCorner(UiAnchor anchor, float left, float bottom)
    {
        var scene = new Scene("S");
        var e = Add<UiPanel>(scene, "P", p => { p.Size = new(2, 1); p.Anchor = anchor; });
        var r = UiLayout.Compute(scene, Aspect).Find(e)!.Rect;
        Assert.Equal(left, r.Min.X, 0.001f);
        Assert.Equal(bottom, r.Min.Y, 0.001f);
        Assert.True((r.Size - new Vector2(2, 1)).Length() < 0.001f);
    }

    [Fact]
    public void Child_IsPlacedInItsParent_AndFolderObjectsOnlyShift()
    {
        var scene = new Scene("S");
        var panel = Add<UiPanel>(scene, "P", p => p.Size = new(6, 4), x: 1);
        var folder = scene.CreateObject("Folder", panel.GameObject!.Id);
        folder.Transform!.Position = new(0.5f, 0, 0);
        var label = Add<UiLabel>(scene, "L", l => { l.Size = new(2, 1); l.Anchor = UiAnchor.TopLeft; }, folder);
        var placed = UiLayout.Compute(scene, Aspect).Find(label)!;
        Assert.Equal(new Vector2(-1.5f, 1), placed.Rect.Min);
        Assert.Same(panel, placed.Parent!.Element);
    }

    [Fact]
    public void Stretch_FollowsTheShapeOfTheScreen()
    {
        var scene = new Scene("S");
        var e = Add<UiPanel>(scene, "P", p => { p.Size = new(1, 1); p.Stretch = UiStretch.Width; p.Margin = 0.5f; p.Anchor = UiAnchor.TopLeft; });
        Assert.Equal(new Vector2(19, 1), UiLayout.Compute(scene, 2).Find(e)!.Rect.Size);
        var phone = UiLayout.Compute(scene, 0.5f).Find(e)!.Rect;
        Assert.Equal(new Vector2(-2, 4), phone.Min);
        Assert.Equal(new Vector2(2, 5), phone.Max);
    }

    [Fact]
    public void Layers_OrderSiblings_AndChildrenStayAboveTheirParent()
    {
        var scene = new Scene("S");
        var a = Add<UiPanel>(scene, "A", p => p.Layer = 5);
        var b = Add<UiPanel>(scene, "B");
        var child = Add<UiPanel>(scene, "C", p => p.Layer = -9, a.GameObject);
        Assert.Equal([b, a, child], UiLayout.Compute(scene, 1).All.Select(p => p.Element));
        Assert.Equal(5, UiLayout.Compute(scene, 1).Find(child)!.Layer);
    }

    [Fact]
    public void HidingAndSwitchingOff_CountsForEverythingInside()
    {
        var scene = new Scene("S");
        var a = Add<UiPanel>(scene, "A", p => { p.Visible = false; p.Enabled = false; });
        var child = Add<UiButton>(scene, "B", parent: a.GameObject);
        var placed = UiLayout.Compute(scene, 1).Find(child)!;
        Assert.False(placed.Visible);
        Assert.False(placed.Enabled);
    }

    // ---- drawing -----------------------------------------------------------------------------------------------

    private static List<SpriteDraw> Drawn(Scene scene)
    {
        var queue = new RenderQueue2D { Aspect = Aspect };
        queue.Build(scene);
        return [.. queue.Sprites];
    }

    [Fact]
    public void EveryElement_DrawsOnTheScreen_AndNothingWhenHidden()
    {
        foreach (var type in new Func<Scene, UiElement>[] { s => Add<UiPanel>(s, "x"), s => Add<UiLabel>(s, "x"), s => Add<UiImage>(s, "x"), s => Add<UiButton>(s, "x"),
            s => Add<UiBar>(s, "x"), s => Add<UiSlider>(s, "x"), s => Add<UiTextBox>(s, "x"), s => Add<UiGrid>(s, "x"), s => Add<UiDialogue>(s, "x") })
        {
            var scene = new Scene("S");
            var e = type(scene);
            var drawn = Drawn(scene);
            Assert.True(drawn.Count > 0, e.GetType().Name);
            Assert.All(drawn, d => Assert.True(d.Screen));
            e.Visible = false;
            Assert.Empty(Drawn(scene));
        }
    }

    [Fact]
    public void Text_ThatDoesNotFit_GetsSmaller()
    {
        var scene = new Scene("S");
        var button = Add<UiButton>(scene, "B", b => { b.Size = new(2, 0.8f); b.Text = "Start the game"; });
        var layout = button.LayOut(0, button.Text, button.TextSize, new Vector2(1.8f, 0.6f), 0.5f, true, Tessera.Rendering2D.BuiltInFont.Default);
        Assert.True(layout.Size.X <= 1.81f && layout.Size.Y <= 0.61f, layout.Size.ToString());
        Assert.Same(layout, button.LayOut(0, button.Text, button.TextSize, new Vector2(1.8f, 0.6f), 0.5f, true, Tessera.Rendering2D.BuiltInFont.Default));
    }

    // ---- clicking ----------------------------------------------------------------------------------------------

    [Fact]
    public void ClickingAButton_RunsItsBlocks_OncePerClick()
    {
        var h = new BlockHarness();
        Add<UiButton>(h.Scene, "Start", x: 3);
        var (_, vs) = h.Spawn("Game", BlockHarness.Script(Count, N, evt: Hat("ui.whenClicked", "Start")));
        h.Frames(1);
        Click(h, 3, 0);
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
        Click(h, -3, 0);
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
        Click(h, 3, 0);
        Assert.Equal(2, vs.GetVariable("n").AsNumber());
    }

    [Fact]
    public void EmptyName_MeansTheScriptsOwnObject()
    {
        var h = new BlockHarness();
        var (own, vs) = h.Spawn("Mine", BlockHarness.Script(Count, N, evt: Hat("ui.whenClicked", "")));
        own.AddComponent(new UiButton());
        Add<UiButton>(h.Scene, "Other", x: 5);
        h.Frames(1);
        Click(h, 5, 0);
        Assert.Equal(0, vs.GetVariable("n").AsNumber());
        Click(h, 0, 0);
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
    }

    [Fact]
    public void LettingGoElsewhere_IsNoClick_AndDisabledOrCoveredButtonsDontReact()
    {
        var h = new BlockHarness();
        var button = Add<UiButton>(h.Scene, "B");
        int clicks = 0;
        button.Clicked += _ => clicks++;
        h.Frames(1);
        Point(h, 0, 0);
        h.Keys.SetMouseButton(MouseButton.Left, true);
        h.Frames(1);
        Point(h, 5, 0);
        h.Keys.SetMouseButton(MouseButton.Left, false);
        h.Frames(1);
        Assert.Equal(0, clicks);
        button.Enabled = false;
        Click(h, 0, 0);
        Assert.Equal(0, clicks);
        button.Enabled = true;
        var cover = Add<UiPanel>(h.Scene, "Cover", p => p.Layer = 1);
        Click(h, 0, 0);
        Assert.Equal(0, clicks);
        cover.Visible = false;
        Click(h, 0, 0);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void LabelOrPictureOnAButton_PassesTheClickOn()
    {
        var h = new BlockHarness();
        var button = Add<UiButton>(h.Scene, "B");
        Add<UiImage>(h.Scene, "Icon", parent: button.GameObject);
        Add<UiLabel>(h.Scene, "Text", parent: button.GameObject);
        int clicks = 0;
        button.Clicked += _ => clicks++;
        h.Frames(1);
        Click(h, 0, 0);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Clicked_AlsoWorksForSprites_ButNotThroughAButton()
    {
        var h = new BlockHarness();
        h.Scene.CreateObject("Camera").AddComponent(new Camera { OrthographicSize = 5 });
        var (o, vs) = h.Spawn("Coin", BlockHarness.Script(Count, N, evt: Hat("ui.whenClicked", "Coin")), new Vector2(2, 0));
        o.AddComponent(new SpriteRenderer { Size = new(1, 1) });
        h.Frames(1);
        var at = Enumerable.Range(0, 1280).Select(x => new Vector2(x, 360)).First(p => MathF.Abs(h.Services.ScreenToWorld(h.Scene, p).X - 2) < 0.02f);
        void ClickCoin()
        {
            h.Keys.SetMousePosition(at);
            h.Keys.SetMouseButton(MouseButton.Left, true);
            h.Frames(1);
            h.Keys.SetMouseButton(MouseButton.Left, false);
            h.Frames(1);
        }
        ClickCoin();
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
        Add<UiPanel>(h.Scene, "Cover", p => p.Stretch = UiStretch.Both);
        ClickCoin();
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
    }

    // ---- bars, sliders, text boxes, grids, dialogue ------------------------------------------------------------

    [Fact]
    public void Bar_FollowsAVariable_AndBlocksChangeIt()
    {
        var h = new BlockHarness();
        var bar = Add<UiBar>(h.Scene, "Health Bar", b => b.Variable = "health");
        var (_, vs) = h.Spawn("Hero", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "health", "value": 60 } },
              { "block": "logic.wait", "inputs": { "seconds": 0.1 } },
              { "block": "ui.changeValue", "inputs": { "element": "Health Bar", "amount": -20 } } ]
            """, """[ { "name": "health", "default": 100, "scope": "scene" } ]"""));
        h.Frames(1);
        Assert.Equal(0.6f, bar.Fraction, 0.001f);
        h.Frames(20);
        Assert.Equal(40, bar.CurrentValue);
        Assert.Equal(40, vs.GetVariable("health").AsNumber());
    }

    [Fact]
    public void Bar_StopsAtEmptyAndFull()
    {
        var bar = new UiBar { Max = 50 };
        bar.SetValue(80);
        Assert.Equal(50, bar.CurrentValue);
        bar.SetValue(-3);
        Assert.Equal(0, bar.CurrentValue);
        bar.SetValue(double.NaN);
        Assert.Equal(0, bar.CurrentValue);
        Assert.Equal(0, new UiBar { Max = 0 }.Fraction);
    }

    [Fact]
    public void Slider_IsDragged_InSteps_AndTellsTheBlocks()
    {
        var h = new BlockHarness();
        var slider = Add<UiSlider>(h.Scene, "Volume", s => { s.Size = new(5, 1); s.Value = 0; s.Step = 10; });
        var (_, vs) = h.Spawn("Game", BlockHarness.Script("""[ { "block": "variables.set", "inputs": { "variable": "n", "value": { "block": "ui.value", "inputs": { "element": "Volume" } } } } ]""", N, evt: Hat("ui.whenChanged", "Volume")));
        h.Frames(1);
        Point(h, 0.05f, 0);
        h.Keys.SetMouseButton(MouseButton.Left, true);
        h.Frames(2);
        Assert.Equal(50, slider.CurrentValue);
        Assert.Equal(50, vs.GetVariable("n").AsNumber());
        Point(h, 30, 4); // still held, far away
        h.Frames(2);
        Assert.Equal(100, vs.GetVariable("n").AsNumber());
    }

    [Fact]
    public void TextBox_TakesTyping_FillsItsVariable_AndEnterStartsBlocks()
    {
        var h = new BlockHarness();
        var box = Add<UiTextBox>(h.Scene, "Name", b => { b.MaxLength = 5; b.Variable = "who"; });
        var (_, vs) = h.Spawn("Game", BlockHarness.Script(Count, """[ { "name": "n", "default": 0 }, { "name": "who", "default": "", "scope": "scene" } ]""", evt: Hat("ui.whenEntered", "Name")));
        h.Frames(1);
        h.Keys.AddText("zz"); // nobody clicked it yet
        h.Frames(1);
        Assert.Equal("", box.Text);
        Click(h, 0, 0);
        Assert.True(box.IsTyping);
        h.Keys.AddText("Ada12345");
        h.Frames(1);
        Assert.Equal("Ada12", box.Text);
        h.Keys.SetKey(Key.Backspace, true);
        h.Frames(1);
        h.Keys.SetKey(Key.Backspace, false);
        h.Keys.SetKey(Key.Enter, true);
        h.Frames(2);
        Assert.Equal("Ada1", vs.GetVariable("who").AsText());
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
        Assert.False(box.IsTyping);
    }

    [Fact]
    public void Grid_ShowsAList_AndTellsWhichItemWasClicked()
    {
        var h = new BlockHarness();
        var grid = Add<UiGrid>(h.Scene, "Bag", g => { g.List = "items"; g.Columns = 2; g.Rows = 2; g.Size = new(4, 4); });
        var (_, vs) = h.Spawn("Game", BlockHarness.Script("""[ { "block": "variables.set", "inputs": { "variable": "got", "value": { "block": "ui.chosenItem", "inputs": { "element": "Bag" } } } } ]""",
            """[ { "name": "got", "default": "" }, { "name": "items", "default": ["sword", "potion", "key"], "scope": "scene" } ]""", evt: Hat("ui.whenClicked", "Bag")));
        h.Frames(1);
        Click(h, 1, 1);
        Assert.Equal("potion", vs.GetVariable("got").AsText());
        Assert.Equal(2, grid.ChosenCell);
        Click(h, 1, -1); // an empty cell
        Assert.Equal("", vs.GetVariable("got").AsText());
        Assert.Equal(4, grid.ChosenCell);
    }

    [Fact]
    public void Dialogue_WaitsForThePlayer_ThenClosesAndGoesOn()
    {
        var h = new BlockHarness();
        var box = Add<UiDialogue>(h.Scene, "Talk", d => { d.Anchor = UiAnchor.Center; d.LettersPerSecond = 10; });
        var (_, vs) = h.Spawn("Game", BlockHarness.Script("""
            [ { "block": "ui.say", "inputs": { "speaker": "Bob", "text": "Hi there", "element": "Talk" } },
              { "block": "variables.set", "inputs": { "variable": "n", "value": 1 } },
              { "block": "ui.say", "inputs": { "speaker": "", "text": "Bye", "element": "Talk" } },
              { "block": "variables.set", "inputs": { "variable": "n", "value": 2 } } ]
            """, N));
        h.Frames(10);
        Assert.True(box.Visible);
        Assert.Equal("Bob", box.Speaker);
        Assert.InRange(box.Written, 0.05f, 0.5f);
        Click(h, 0, 0); // shows the rest
        Assert.Equal(1, box.Written);
        Assert.Equal(0, vs.GetVariable("n").AsNumber());
        Click(h, 0, 0); // goes on
        Assert.Equal(1, vs.GetVariable("n").AsNumber());
        Assert.Equal("Bye", box.Text);
        Assert.True(box.Visible);
        h.Frames(60);
        h.Keys.SetKey(Key.Space, true);
        h.Frames(5);
        Assert.Equal(2, vs.GetVariable("n").AsNumber());
        Assert.False(box.Visible);
    }

    [Fact]
    public void Dialogue_IsHiddenAtTheStart()
    {
        var h = new BlockHarness();
        var box = Add<UiDialogue>(h.Scene, "Talk");
        h.Frames(1);
        Assert.False(box.Visible);
    }

    // ---- the other blocks --------------------------------------------------------------------------------------

    [Fact]
    public void Blocks_ShowHideSwitchWriteAndColor()
    {
        var h = new BlockHarness();
        var panel = Add<UiPanel>(h.Scene, "Panel");
        var label = Add<UiLabel>(h.Scene, "Label", parent: panel.GameObject);
        var button = Add<UiButton>(h.Scene, "Button");
        var (_, vs) = h.Spawn("Game", BlockHarness.Script("""
            [ { "block": "ui.hide", "inputs": { "element": "Panel" } },
              { "block": "variables.set", "inputs": { "variable": "n", "value": { "block": "ui.isShown", "inputs": { "element": "Label" } } } },
              { "block": "ui.setEnabled", "inputs": { "element": "Button", "state": "off" } },
              { "block": "ui.setText", "inputs": { "text": "Score: 5", "element": "Label" } },
              { "block": "ui.setColor", "inputs": { "element": "Label", "color": "#FF0000" } },
              { "block": "ui.setValue", "inputs": { "element": "Button", "value": 5 } } ]
            """, N));
        h.Frames(2);
        Assert.False(panel.Visible);
        Assert.Equal("false", vs.GetVariable("n").AsText().ToLowerInvariant());
        Assert.False(button.Enabled);
        Assert.Equal("Score: 5", label.DisplayText);
        Assert.Equal(new Color(1, 0, 0, 1), label.TextColor);
    }

    [Fact]
    public void Label_ShowsVariables()
    {
        var h = new BlockHarness();
        var label = Add<UiLabel>(h.Scene, "Label", l => l.Text = "Coins: {coins} {typo}");
        h.Spawn("Game", BlockHarness.Script("[]", """[ { "name": "coins", "default": 7, "scope": "scene" } ]"""));
        h.Frames(1);
        Assert.Equal("Coins: 7 {typo}", label.DisplayText);
    }

    // ---- saving and checking -----------------------------------------------------------------------------------

    [Fact]
    public void Elements_SurviveSavingAndLoading()
    {
        var scene = new Scene("S");
        var panel = Add<UiPanel>(scene, "P", p => { p.Anchor = UiAnchor.BottomRight; p.Stretch = UiStretch.Height; p.Margin = 0.3f; p.BorderWidth = 0.1f; });
        Add<UiSlider>(scene, "S", s => { s.Min = 5; s.Max = 9; s.Variable = "v"; }, panel.GameObject);
        var json = new SceneSerializer().Serialize(scene);
        var issues = new IssueList();
        var loaded = new SceneSerializer().Deserialize(json, issues)!;
        Assert.Empty(issues.Items);
        var p = loaded.FindByName("P")!.GetComponent<UiPanel>()!;
        Assert.Equal((UiAnchor.BottomRight, UiStretch.Height, 0.3f, 0.1f), (p.Anchor, p.Stretch, p.Margin, p.BorderWidth));
        var s = loaded.FindByName("S")!.GetComponent<UiSlider>()!;
        Assert.Equal((5f, 9f, "v"), (s.Min, s.Max, s.Variable));
        Assert.Equal(json, new SceneSerializer().Serialize(loaded));
    }

    [Fact]
    public void Validation_ExplainsElementsThatCannotWork()
    {
        var scene = new Scene("S");
        Add<UiPanel>(scene, "Two").GameObject!.AddComponent(new UiLabel());
        Add<UiPanel>(scene, "Turned").GameObject!.Transform!.Rotation = new(0, 0, 30);
        Add<UiPanel>(scene, "Flat", p => p.Size = new(0, 1));
        Add<UiPanel>(scene, "Stretched", p => { p.Size = new(0, 1); p.Stretch = UiStretch.Width; });
        Add<UiSlider>(scene, "Range", s => { s.Min = 5; s.Max = 5; });
        var issues = new IssueList();
        UiValidation.Validate(scene, issues);
        Assert.Equal([UiValidation.SecondElement, UiValidation.TurnedElement, UiValidation.NoSize, UiValidation.EmptyRange], issues.Items.Select(i => i.Code));
        Assert.False(issues.HasErrors);
    }
}
