using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.SceneManagement;
using Tessera.UI;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase3;

/// <summary>Menus used with the arrow keys and a gamepad.</summary>
public class MenuTests
{
    private readonly BlockHarness _h = new();
    private readonly List<string> _clicked = [];

    private UiInput Ui => _h.Services.Get<UiInput>()!;
    private string? Chosen => Ui.Chosen?.GameObject!.Name;

    private T Add<T>(string name, GameObject? parent, float x = 0, float y = 0, Action<T>? set = null) where T : UiElement, new()
    {
        var o = _h.Scene.CreateObject(name, parent?.Id);
        o.Transform!.Position = new Vector3(x, y, 0);
        var e = o.AddComponent(new T { Size = new(2, 1) });
        set?.Invoke(e);
        e.Clicked += _ => _clicked.Add(name);
        return e;
    }

    private UiPanel Menu(string name = "Menu", bool on = true) => Add<UiPanel>(name, null, set: p => { p.Size = new(12, 9); p.Menu = on; });

    private UiPanel Column()
    {
        var menu = Menu();
        Add<UiButton>("C", menu.GameObject, 0, -2);
        Add<UiButton>("A", menu.GameObject, 0, 2);
        Add<UiButton>("B", menu.GameObject);
        _h.Frames(2);
        return menu;
    }

    private void Press(params Key[] keys)
    {
        foreach (var k in keys)
        {
            _h.Keys.SetKey(k, true);
            _h.Frames(1);
            _h.Keys.SetKey(k, false);
            _h.Frames(2);
        }
    }

    private void Press(GamepadButton b)
    {
        _h.Keys.SetGamepadButton(0, b, true);
        _h.Frames(1);
        _h.Keys.SetGamepadButton(0, b, false);
        _h.Frames(2);
    }

    [Fact]
    public void ArrowsChoose_EnterAndSpacePress_AndTheEndGoesOnAtTheStart()
    {
        Column();
        Assert.Equal("A", Chosen);
        Press(Key.Down, Key.Enter, Key.Down, Key.Space, Key.Down, Key.Enter, Key.Up, Key.Enter);
        Assert.Equal(["B", "C", "A", "C"], _clicked);
        Press(Key.Left);
        Assert.Equal("C", Chosen);
    }

    [Fact]
    public void Gamepad_CrossStickAndA()
    {
        Column();
        Press(GamepadButton.DPadDown);
        Press(GamepadButton.A);
        _h.Keys.SetGamepadAxis(0, GamepadAxis.LeftY, -1);
        _h.Frames(1);
        _h.Keys.SetGamepadAxis(0, GamepadAxis.LeftY, 0.2f);
        _h.Frames(1);
        Press(GamepadButton.A);
        Assert.Equal(["B", "C"], _clicked);
    }

    [Fact]
    public void HoldingAKey_GoesOnAfterAWhile()
    {
        Column();
        _h.Keys.SetKey(Key.Down, true);
        _h.Frames(10);
        Assert.Equal("B", Chosen);
        _h.Frames(20);
        Assert.Equal("C", Chosen);
    }

    [Fact]
    public void ClickComesWhenTheKeyIsLetGo_AndNotWhenAnotherButtonWasChosenMeanwhile()
    {
        Column();
        _h.Keys.SetKey(Key.Enter, true);
        _h.Frames(3);
        Assert.Empty(_clicked);
        Assert.True(Ui.IsPressed(Ui.Chosen!));
        Press(Key.Down);
        _h.Keys.SetKey(Key.Enter, false);
        _h.Frames(2);
        Assert.Empty(_clicked);
    }

    [Fact]
    public void WithoutMenu_KeysDoNothing()
    {
        var panel = Menu(on: false);
        Add<UiButton>("A", panel.GameObject);
        _h.Frames(1);
        Press(Key.Down, Key.Enter);
        Assert.Null(Chosen);
        Assert.Empty(_clicked);
    }

    [Fact]
    public void KeysHeldInTheGame_DoNotCountInAMenuThatOpens()
    {
        var menu = Column();
        menu.Visible = false;
        _h.Frames(1);
        Assert.Null(Chosen);
        _h.Keys.SetKey(Key.Down, true);
        _h.Keys.SetKey(Key.Space, true);
        _h.Keys.SetGamepadButton(0, GamepadButton.A, true);
        _h.Frames(2);
        menu.Visible = true;
        _h.Frames(60);
        Assert.Equal("A", Chosen);
        _h.Keys.ReleaseAll();
        _h.Frames(2);
        Assert.Empty(_clicked);
        Press(Key.Down);
        Assert.Equal("B", Chosen);
    }

    [Fact]
    public void Rows_AreFollowedSideways_AndOffButtonsAreSkipped()
    {
        var menu = Menu();
        foreach (var (n, x, y) in new[] { ("1", -3f, 1f), ("2", 0f, 1f), ("3", 3f, 1f), ("4", -3f, -1f), ("5", 0f, -1f), ("6", 3f, -1f) }) Add<UiButton>(n, menu.GameObject, x, y);
        _h.Scene.FindByName("2")!.GetComponent<UiButton>()!.Enabled = false;
        _h.Frames(2);
        Press(Key.Right);
        Assert.Equal("3", Chosen);
        Press(Key.Down);
        Assert.Equal("6", Chosen);
        Press(Key.Right);
        Assert.Equal("4", Chosen);
        Press(Key.Right, Key.Up); // above it is the one that is off
        Assert.NotEqual("2", Chosen);
    }

    [Fact]
    public void MouseTakesOver_AndTheFirstKeyOnlyShowsWhereOneIs()
    {
        Column();
        _h.Keys.SetMousePosition(new Vector2(640, 360 + 144)); // on C
        _h.Frames(2);
        Assert.Null(Chosen);
        Assert.Equal("C", Ui.Highlighted!.GameObject!.Name);
        Press(Key.Enter);
        Assert.Empty(_clicked);
        Assert.Equal("C", Chosen);
        Press(Key.Up, Key.Enter);
        Assert.Equal(["B"], _clicked);
    }

    [Fact]
    public void BackButton_IsPressedByEscapeAndB()
    {
        var menu = Column();
        Press(Key.Escape);
        Assert.Empty(_clicked);
        menu.BackButton = "C";
        Press(Key.Escape);
        Press(GamepadButton.B);
        Assert.Equal(["C", "C"], _clicked);
        Assert.Equal("A", Chosen);
    }

    [Fact]
    public void FrontMenuGetsTheKeys_AndTheOtherOneRemembersItsButton()
    {
        Column();
        Press(Key.Down);
        var front = Menu("Front");
        Add<UiButton>("OK", front.GameObject);
        _h.Frames(2);
        Press(Key.Enter);
        front.Visible = false;
        _h.Frames(2);
        Press(Key.Enter);
        Assert.Equal(["OK", "B"], _clicked);
    }

    [Fact]
    public void Slider_MovesSideways_AndTellsTheBlocks()
    {
        var menu = Menu();
        var slider = Add<UiSlider>("Volume", menu.GameObject, 0, 2, s => { s.Value = 50; s.Step = 10; });
        Add<UiButton>("OK", menu.GameObject);
        int changes = 0;
        slider.Changed += _ => changes++;
        _h.Frames(2);
        Press(Key.Right, Key.Right, Key.Left, Key.Enter);
        Assert.Equal(60, slider.CurrentValue);
        Assert.Equal(3, changes);
        Press(Key.Down);
        Assert.Equal("OK", Chosen);
    }

    [Fact]
    public void TextBox_IsOpenedWithEnter_AndLeftWithEnterOrAGamepad()
    {
        var menu = Menu();
        var box = Add<UiTextBox>("Name", menu.GameObject, 0, 2);
        Add<UiButton>("OK", menu.GameObject);
        _h.Frames(2);
        Press(Key.Enter);
        Assert.True(box.IsTyping);
        _h.Keys.AddText("Ada");
        Press(Key.Down);
        Assert.Equal("Ada", box.Text);
        Assert.True(box.IsTyping);
        Press(Key.Enter);
        Assert.False(box.IsTyping);
        Press(Key.Enter);
        Assert.True(box.IsTyping);
        Press(GamepadButton.A);
        Assert.False(box.IsTyping);
        Press(Key.Down);
        Assert.Equal("OK", Chosen);
    }

    [Fact]
    public void Grid_IsFollowedCellByCell()
    {
        var menu = Menu();
        var grid = Add<UiGrid>("Bag", menu.GameObject, 0, 2, g => { g.Size = new(4, 4); g.Columns = 2; g.Rows = 2; });
        Add<UiButton>("OK", menu.GameObject, 0, -3);
        _h.Frames(2);
        Press(Key.Right, Key.Down, Key.Enter);
        Assert.Equal(4, grid.ChosenCell);
        Press(Key.Down);
        Assert.Equal("OK", Chosen);
    }

    [Fact]
    public void Dialogue_GoesFirst_AndAGamepadGoesOnInIt()
    {
        var menu = Column();
        var talk = Add<UiDialogue>("Talk", null, 0, 0, d => { d.HideAtStart = false; d.LettersPerSecond = 0; });
        _h.Frames(1);
        talk.Say("Hi", "Bo");
        _h.Frames(1);
        Press(GamepadButton.A);
        Assert.False(talk.IsTalking);
        Assert.Empty(_clicked);
        _h.Frames(5);
        Press(GamepadButton.A);
        Assert.Equal(["A"], _clicked);
        Assert.True(menu.Visible);
    }

    [Fact]
    public void Blocks_ChooseAnElement_AndTellWhichOneIsChosen()
    {
        Column();
        var (_, vs) = _h.Spawn("Game", BlockHarness.Script("""
            [ { "block": "ui.choose", "inputs": { "element": "C" } },
              { "block": "logic.wait", "inputs": { "seconds": 0.05 } },
              { "block": "variables.set", "inputs": { "variable": "yes", "value": { "block": "ui.isChosen", "inputs": { "element": "C" } } } },
              { "block": "variables.set", "inputs": { "variable": "no", "value": { "block": "ui.isChosen", "inputs": { "element": "A" } } } } ]
            """, """[ { "name": "yes", "default": false }, { "name": "no", "default": true } ]"""));
        _h.Frames(10);
        Assert.Equal("C", Chosen);
        Assert.True(vs.GetVariable("yes").AsBool());
        Assert.False(vs.GetVariable("no").AsBool());
    }

    [Fact]
    public void Validation_FindsAMenuWithoutButtons_AndAWrongBackButton()
    {
        List<string> Codes() { var issues = new IssueList(); UiValidation.Validate(_h.Scene, issues); return issues.Items.Select(i => i.Code).ToList(); }
        var menu = Menu();
        Assert.Equal([UiValidation.EmptyMenu], Codes());
        Add<UiButton>("Close", menu.GameObject);
        Assert.Empty(Codes());
        menu.BackButton = "Clos";
        Assert.Equal([UiValidation.NoBackButton], Codes());
        menu.BackButton = "Close";
        Assert.Empty(Codes());
    }
}
