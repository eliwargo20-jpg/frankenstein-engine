using System.Numerics;
using Tessera.Core;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.UI;

namespace Tessera.Editor.UiDesigner;

/// <summary>The screen elements that the UI Designer and the Create menus offer.</summary>
public static class UiTemplates
{
    public const string Group = "Screen Element";

    public static IReadOnlyList<ObjectTemplate> All { get; } =
    [
        Of("Button", "Something to click", () => new UiButton()),
        Of("Label", "Text. {name} shows a variable", () => new UiLabel()),
        Of("Image", "A picture, such as an icon or a logo", () => new UiImage { Size = new(2, 2) }),
        Of("Panel", "A box to put other elements in", () => new UiPanel { Size = new(6, 4) }),
        Of("Health Bar", "A bar that turns red when little is left", () => new UiBar { Size = new(4, 0.5f), Anchor = UiAnchor.TopLeft, LowPercent = 30, ShowText = UiBarText.ValueAndMax }, new(0.3f, -0.3f)),
        Of("Progress Bar", "A bar that fills up", () => new UiBar { Size = new(6, 0.5f), Value = 40, FillColor = Color.FromBytes(0x2F, 0x6F, 0xDE), ShowText = UiBarText.Percent }),
        Of("Slider", "A handle to choose a number with, such as the volume", () => new UiSlider { Size = new(4, 0.6f), Value = 50 }),
        Of("Text Box", "A box the player types in", () => new UiTextBox()),
        Of("Item Grid", "Cells that show the items of a list, such as an inventory", () => new UiGrid()),
        Of("Dialogue Box", "A box in which characters talk", () => new UiDialogue(), new(0, 0.3f)),
        new("Menu", "Menu", BuildMenu) { Group = Group, Tip = "A panel with a title and three buttons, for mouse, keys and gamepad" },
        new("Game HUD", "HUD", BuildHud) { Group = Group, Tip = "A health bar at the top left and a score at the top right. Make a variable named score for all objects to fill it in" },
    ];

    private static ObjectTemplate Of(string name, string tip, Func<UiElement> make, Vector2 position = default) => new(name, name, (o, _) =>
    {
        o.AddComponent(make());
        o.Transform!.Position = new Vector3(position, 0);
    }) { Group = Group, Tip = tip };

    private static void Inside(EditorSession s, GameObject parent, string name, UiElement element, float x, float y)
    {
        var o = s.Scene.CreateObject(name, parent.Id);
        o.AddComponent(element);
        o.Transform!.Position = new Vector3(x, y, 0);
    }

    private static void BuildMenu(GameObject o, EditorSession s)
    {
        o.AddComponent(new UiPanel { Size = new(6, 6.6f), Menu = true });
        Inside(s, o, "Title", new UiLabel { Text = s.Project.Name, TextSize = 0.8f, Size = new(5, 1.2f), Anchor = UiAnchor.Top }, 0, -0.4f);
        Inside(s, o, "Play Button", new UiButton { Text = "Play", Size = new(4, 1), Anchor = UiAnchor.Top }, 0, -2);
        Inside(s, o, "Options Button", new UiButton { Text = "Options", Size = new(4, 1), Anchor = UiAnchor.Top }, 0, -3.4f);
        Inside(s, o, "Quit Button", new UiButton { Text = "Quit", Size = new(4, 1), Anchor = UiAnchor.Top }, 0, -4.8f);
    }

    private static void BuildHud(GameObject o, EditorSession s)
    {
        // See-through and as large as the screen, so its elements stay in the corners.
        o.AddComponent(new UiPanel { Color = new Color(0, 0, 0, 0), Stretch = UiStretch.Both, Margin = 0.3f });
        Inside(s, o, "Health Bar", new UiBar { Size = new(4, 0.5f), Anchor = UiAnchor.TopLeft, LowPercent = 30, ShowText = UiBarText.ValueAndMax }, 0, 0);
        Inside(s, o, "Score", new UiLabel { Text = "Score: {score}", Size = new(4, 0.6f), Anchor = UiAnchor.TopRight, Align = UiAnchor.Right }, 0, 0);
    }
}
