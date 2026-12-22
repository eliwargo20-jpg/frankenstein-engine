using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.UI;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Blocks for screen elements: buttons, texts, bars, sliders, text boxes, item grids and dialogue boxes.</summary>
internal static class BuiltInUiBlocks
{
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Any(string name, string d = "") => new(name, BlockType.Any, BlockValue.Text(d));
    private static BlockInput On(string d) => new("element", BlockType.Object, BlockValue.Text(d), Suggest: BlockSuggestion.ScreenElement);
    private static BlockInput Name(string d) => new("element", BlockType.Text, BlockValue.Text(d), Suggest: BlockSuggestion.ScreenElement);
    private const string Whose = " Empty means the object this script is on.";

    /// <summary>The element a value means (empty = this object's), if it is of the right kind.</summary>
    private static T? Find<T>(BlockContext c, BlockValue v, string kind) where T : class
    {
        var o = v.AsObject() is null && v.AsText().Length == 0 ? c.Self : c.Resolve(v);
        if (o is null) return null;
        foreach (var component in o.Components) if (component is T found) return found;
        c.WarnOnce($"ui:{typeof(T).Name}:{o.Id}", $"'{o.Name}' is not {kind}, so this block does nothing.");
        return null;
    }

    private static UiElement? Element(BlockContext c, BlockValue v) => Find<UiElement>(c, v, "a screen element");
    private static UiValueElement? Bar(BlockContext c, BlockValue v) => Find<UiValueElement>(c, v, "a bar or slider");
    private static string Code(string member) => "Find({element}).GetComponent<UiElement>()." + member;

    public static IEnumerable<BlockDefinition> All()
    {
        // ---- events
        yield return new("ui.whenClicked", Ui, BlockShape.Hat, "when {element} is clicked")
        { Event = HatEvent.Clicked, Inputs = [Name("Button")], Code = "void OnClicked_{element}()",
          Description = "Runs each time the player clicks this button, another screen element or an object with a picture. A running copy restarts." + Whose };
        yield return new("ui.whenChanged", Ui, BlockShape.Hat, "when {element} changes")
        { Event = HatEvent.ElementChanged, Inputs = [Name("Slider")], Code = "void OnChanged_{element}()",
          Description = "Runs when the player moves this slider or types in this text box. A running copy restarts." + Whose };
        yield return new("ui.whenEntered", Ui, BlockShape.Hat, "when Enter is pressed in {element}")
        { Event = HatEvent.ElementEntered, Inputs = [Name("Text Box")], Code = "void OnEntered_{element}()",
          Description = "Runs when the player has typed something in this text box and presses Enter." + Whose };

        // ---- showing and using
        yield return new("ui.show", Ui, BlockShape.Stack, "show {element}")
        { Inputs = [On("Panel")], Code = Code("Visible = true;"), Description = "Shows a screen element, with everything inside it." + Whose,
          Execute = (c, a) => { if (Element(c, a[0]) is { } e) e.Visible = true; } };
        yield return new("ui.hide", Ui, BlockShape.Stack, "hide {element}")
        { Inputs = [On("Panel")], Code = Code("Visible = false;"), Description = "Hides a screen element, with everything inside it." + Whose,
          Execute = (c, a) => { if (Element(c, a[0]) is { } e) e.Visible = false; } };
        yield return new("ui.setEnabled", Ui, BlockShape.Stack, "switch {element} {state}")
        { Inputs = [On("Button"), new("state", BlockType.Text, BlockValue.Text("off"), InputKind.Dropdown, ["on", "off"])], Code = Code("Enabled = {state} == \"on\";"),
          Description = "A button, slider or text box that is off is dimmed and can't be used.",
          Execute = (c, a) => { if (Element(c, a[0]) is { } e) e.Enabled = a[1].AsText().Equals("on", StringComparison.OrdinalIgnoreCase); } };
        yield return new("ui.isShown", Ui, BlockShape.Boolean, "{element} shown?")
        { Inputs = [On("Panel")], ReturnType = BlockType.Boolean, Code = Code("Visible"), Description = "True when the element is on the screen: neither it nor something it is in is hidden.",
          Evaluate = (c, a) => BlockValue.Boolean(Element(c, a[0]) is { } e && UiLayout.Compute(c.Scene, 1).Find(e) is { Visible: true }) };
        yield return new("ui.isPointedAt", Ui, BlockShape.Boolean, "mouse over {element}?")
        { Inputs = [On("Button")], ReturnType = BlockType.Boolean, Code = Code("IsPointedAt"), Description = "True while the mouse is on this screen element and nothing covers it." + Whose,
          Evaluate = (c, a) => BlockValue.Boolean(Element(c, a[0]) is { } e && c.Game?.Get<UiInput>()?.PointedAt == e) };
        yield return new("ui.isOverAny", Ui, BlockShape.Boolean, "mouse over any screen element?")
        { ReturnType = BlockType.Boolean, Code = "UiInput.PointedAt != null", Description = "True while the mouse is on a button, panel or other screen element. Use it so that a click on a button doesn't also shoot.",
          Evaluate = (c, _) => BlockValue.Boolean(c.Game?.Get<UiInput>()?.PointedAt is not null) };

        yield return new("ui.choose", Ui, BlockShape.Stack, "choose {element} in its menu")
        { Inputs = [On("Button")], Code = Code("ChooseInMenu();"), Description = "Moves the frame of a menu to this button, for players who use the arrow keys or a gamepad. The panel it is in needs Menu switched on. Without this block, the top button is chosen first." + Whose,
          Execute = Choose };
        yield return new("ui.isChosen", Ui, BlockShape.Boolean, "{element} chosen?")
        { Inputs = [On("Button")], ReturnType = BlockType.Boolean, Code = Code("IsHighlighted"), Description = "True while the player has chosen this element with the arrow keys or a gamepad, or the mouse is on it. Use it to explain a button before it is pressed." + Whose,
          Evaluate = (c, a) => BlockValue.Boolean(Element(c, a[0]) is { } e && c.Game?.Get<UiInput>()?.Highlighted == e) };

        // ---- what they show
        yield return new("ui.setText", Ui, BlockShape.Stack, "write {text} on {element}")
        { Inputs = [Any("text", "Hello!"), On("Label")], Code = Code("Text = {text};"), Description = "Changes the text of a label, button or text box." + Whose,
          Execute = (c, a) => { if (Find<IHasText>(c, a[1], "something with a text") is { } t) t.Text = a[0].AsText(); } };
        yield return new("ui.getText", Ui, BlockShape.Reporter, "text on {element}")
        { Inputs = [On("Text Box")], ReturnType = BlockType.Text, Code = Code("Text"), Description = "What is written on a label or button, or what the player typed in a text box." + Whose,
          Evaluate = (c, a) => BlockValue.Text(Find<IHasText>(c, a[0], "something with a text")?.DisplayText ?? "") };
        yield return new("ui.setValue", Ui, BlockShape.Stack, "set {element} to {value}")
        { Inputs = [On("Health Bar"), Num("value", 100)], Code = Code("SetValue({value});"), Description = "Sets how full a bar is, or where a slider stands. If it shows a variable, the variable changes too.",
          Execute = (c, a) => Bar(c, a[0])?.SetValue(a[1].AsNumber()) };
        yield return new("ui.changeValue", Ui, BlockShape.Stack, "change {element} by {amount}")
        { Inputs = [On("Health Bar"), Num("amount", -10)], Code = Code("SetValue(CurrentValue + {amount});"), Description = "Fills a bar (or empties it, with a number below 0). It stops at empty and full.",
          Execute = (c, a) => { if (Bar(c, a[0]) is { } b) b.SetValue(b.CurrentValue + a[1].AsNumber()); } };
        yield return new("ui.setMax", Ui, BlockShape.Stack, "set highest value of {element} to {value}")
        { Inputs = [On("Health Bar"), Num("value", 100)], Code = Code("Max = {value};"), Description = "The value at which the bar is full.",
          Execute = (c, a) => { if (Bar(c, a[0]) is { } b) b.Max = (float)a[1].AsNumber(); } };
        yield return new("ui.value", Ui, BlockShape.Reporter, "value of {element}")
        { Inputs = [On("Slider")], ReturnType = BlockType.Number, Code = Code("CurrentValue"), Description = "The number a slider or bar stands at." + Whose,
          Evaluate = (c, a) => BlockValue.Number(Math.Round(Bar(c, a[0])?.CurrentValue ?? 0, 5)) };
        yield return new("ui.setPicture", Ui, BlockShape.Stack, "set picture of {element} to {picture}")
        { Inputs = [On("Image"), new("picture", BlockType.Text, BlockValue.EmptyText, Suggest: BlockSuggestion.Picture)], Code = Code("Image = Asset({picture});"),
          Description = "Shows a picture of the project, by its file name, on an image, panel or button. Empty removes the picture.", Execute = SetPicture };
        yield return new("ui.setFrame", Ui, BlockShape.Stack, "show frame {frame} on {element}")
        { Inputs = [Num("frame"), On("Image")], Code = "Find({element}).GetComponent<UiImage>().Frame = {frame};",
          Description = "Which frame of its sprite sheet an image shows. The first one is 0, like in \"switch to frame\"; -1 is the whole picture.",
          Execute = (c, a) => { if (Find<UiImage>(c, a[1], "an image") is { } i) i.Frame = Math.Max(-1, (int)Math.Clamp(Math.Round(a[0].AsNumber()), -1, 1e6)); } };
        yield return new("ui.setColor", Ui, BlockShape.Stack, "set color of {element} to {color}")
        { Inputs = [On("Panel"), new("color", BlockType.Text, BlockValue.Text("#FFFFFF"))], Code = Code("Color = Color.Parse({color});"),
          Description = "\"#RRGGBB\" or \"#RRGGBBAA\". Changes the letters of a label, the full part of a bar or slider, and the box of everything else.", Execute = SetColor };

        // ---- item grids and dialogue
        yield return new("ui.chosenItem", Ui, BlockShape.Reporter, "clicked item of {element}")
        { Inputs = [On("Item Grid")], ReturnType = BlockType.Any, Code = Code("ChosenItem"), Description = "What is in the cell of the item grid that was clicked last. Empty text when there is nothing in it." + Whose,
          Evaluate = (c, a) => Find<UiGrid>(c, a[0], "an item grid")?.ChosenItem ?? BlockValue.EmptyText };
        yield return new("ui.chosenCell", Ui, BlockShape.Reporter, "clicked cell number of {element}")
        { Inputs = [On("Item Grid")], ReturnType = BlockType.Number, Code = Code("ChosenCell"), Description = "Number of the cell that was clicked last: 1 is the first one, which shows item 1 of the list. 0 means none.",
          Evaluate = (c, a) => BlockValue.Number(Find<UiGrid>(c, a[0], "an item grid")?.ChosenCell ?? 0) };
        yield return new("ui.say", Ui, BlockShape.Stack, "{speaker} says {text} in {element} and wait")
        { Inputs = [Any("speaker", "Old Man"), Any("text", "Welcome, traveler!"), On("Dialogue Box")], Code = "yield return Find({element}).GetComponent<UiDialogue>().Say({text}, {speaker});",
          Description = "Opens a dialogue box, writes the text letter by letter and waits until the player goes on with a click on the box, Space, Enter or A on a gamepad.",
          Execute = (c, a) => Find<UiDialogue>(c, a[2], "a dialogue box")?.Say(a[1].AsText(), a[0].AsText(), c.Thread),
          WaitWhile = (c, a) => Find<UiDialogue>(c, a[2], "a dialogue box")?.IsSaying(c.Thread) == true };
    }

    private static void Choose(BlockContext c, BlockValue[] a)
    {
        if (Element(c, a[0]) is not { } e) return;
        if (!e.CanBeChosen || UiPanel.MenuOf(e) is not { } menu)
            c.WarnOnce("choose:" + e.Id, $"'{e.GameObject?.Name}' can't be chosen. Use a button, slider, text box or item grid inside a panel that has Menu switched on.");
        else menu.Chosen = e;
    }

    private static void SetPicture(BlockContext c, BlockValue[] a)
    {
        if (Element(c, a[0]) is not { } e) return;
        var name = a[1].AsText();
        var id = UiPictures.Find(c.Game?.Assets, name);
        if (name.Length > 0 && id is null) { c.WarnOnce("picture:" + name, $"There is no picture called '{name}' in the project."); return; }
        var picture = id is null ? AssetRef.None : new AssetRef(id);
        if (e is UiImage image) image.Image = picture;
        else if (e is UiBox box) box.Image = picture;
        else c.WarnOnce("picture-on:" + e.Id, $"'{e.GameObject?.Name}' can't show a picture. Use an image, panel or button.");
    }

    private static void SetColor(BlockContext c, BlockValue[] a)
    {
        if (Element(c, a[0]) is not { } e) return;
        if (!Color.TryParse(a[1].AsText(), out var color)) { c.WarnOnce("color:" + a[1].AsText(), $"\"{a[1].AsText()}\" is not a color; use \"#RRGGBB\"."); return; }
        switch (e)
        {
            case UiLabel label: label.TextColor = color; break;
            case UiImage image: image.Color = color; break;
            case UiBar bar: bar.FillColor = color; break;
            case UiSlider slider: slider.FillColor = color; break;
            case UiBox box: box.Color = color; break;
        }
    }
}
