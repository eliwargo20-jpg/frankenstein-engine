using System.Numerics;
using System.Text;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>Registers the screen elements with the engine.</summary>
public static class UiModule
{
    public static void Initialize(ComponentRegistry registry)
    {
        registry.Register<UiPanel>();
        registry.Register<UiLabel>();
        registry.Register<UiImage>();
        registry.Register<UiButton>();
        registry.Register<UiBar>();
        registry.Register<UiSlider>();
        registry.Register<UiTextBox>();
        registry.Register<UiGrid>();
        registry.Register<UiDialogue>();
    }
}

/// <summary>Validation of screen elements (TS23xx).</summary>
public static class UiValidation
{
    /// <summary>warning: an object has two screen elements; only the first one is used.</summary>
    public const string SecondElement = "TS2301";
    /// <summary>warning: the object is turned or resized, which screen elements ignore.</summary>
    public const string TurnedElement = "TS2302";
    /// <summary>warning: the element has no width or height, so nobody can see it.</summary>
    public const string NoSize = "TS2303";
    /// <summary>warning: the highest value isn't above the lowest one.</summary>
    public const string EmptyRange = "TS2304";

    /// <summary>warning: the menu has nothing the player can choose.</summary>
    public const string EmptyMenu = "TS2305";
    /// <summary>warning: the back button of a menu isn't in it.</summary>
    public const string NoBackButton = "TS2306";

    public static void Validate(Scene scene, IssueList issues, AssetManagement.AssetDatabase? assets = null)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            bool first = true;
            for (int j = 0; j < o.Components.Count; j++)
            {
                if (o.Components[j] is not UiElement e) continue;
                var path = JsonPaths.Component(scene, i, j);
                if (!first)
                {
                    issues.Warning(SecondElement, $"'{o.Name}' has more than one screen element. Only the first one is used.", path, "Put the other one on an object of its own, inside this one.");
                    continue;
                }
                first = false;
                if (o.Transform is { } t && (t.Rotation != Vector3.Zero || t.Scale != Vector3.One))
                    issues.Warning(TurnedElement, $"'{o.Name}' is turned or resized with its Transform. Screen elements stay upright and use their own Size.", path,
                        "Set Rotation to 0 and Scale to 1, and change Size instead.");
                if ((!(e.Size.X > 0) && e.Stretch is not (UiStretch.Width or UiStretch.Both)) || (!(e.Size.Y > 0) && e.Stretch is not (UiStretch.Height or UiStretch.Both)))
                    issues.Warning(NoSize, $"'{o.Name}' has no width or height, so it can't be seen.", path + ".size", "Give it a size above 0, or stretch it.");
                if (e is UiValueElement v && !(v.Max > v.Lowest))
                    issues.Warning(EmptyRange, $"The highest value of '{o.Name}' must be above its lowest one ({UiValueElement.Format(v.Lowest)}).", path + ".max", "Raise Max.");
                if (e is UiPanel { Menu: true } menu)
                {
                    var inside = scene.Objects.Where(x => x.GetComponent<UiElement>() is { CanBeChosen: true } && IsIn(scene, x, o)).ToList();
                    if (inside.Count == 0)
                        issues.Warning(EmptyMenu, $"'{o.Name}' is a menu, but there is no button in it.", path + ".menu", "Put its buttons inside it in the hierarchy, or switch Menu off.");
                    else if (menu.BackButton.Length > 0 && !inside.Exists(x => x.Name == menu.BackButton || x.Id == menu.BackButton))
                        issues.Warning(NoBackButton, $"There is no button called '{menu.BackButton}' in the menu '{o.Name}'.", path + ".backButton", "Use the name of a button inside the menu, or leave Back Button empty.");
                }
                var text = e switch { UiTextBox b => b.Text + b.Hint, UiDialogue d => d.Speaker + d.Text, IHasText h => h.Text, _ => "" };
                var missing = TextValidation.Missing(text, e, assets);
                if (missing.Count > 0)
                    issues.Warning(TextValidation.UnsupportedCharacter, $"The text of '{o.Name}' uses characters its font doesn't have: {string.Join(" ", missing)}. They show as empty boxes.",
                        $"{path}.text", "Choose a font that has them (import a .ttf or .otf file), or use Latin, Greek or Cyrillic letters, digits and common symbols.");
            }
        }
    }

    private static bool IsIn(Scene scene, GameObject o, GameObject container)
    {
        var up = scene.Find(o.ParentId);
        for (int guard = 0; up is not null && guard < 200; guard++, up = scene.Find(up.ParentId)) if (up == container) return true;
        return false;
    }
}
