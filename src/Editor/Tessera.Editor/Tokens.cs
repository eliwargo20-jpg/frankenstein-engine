using Avalonia.Media;

namespace Tessera.Editor;

/// <summary>
/// The editor's design tokens: the only place where interface colors and fonts are defined. App registers them as
/// XAML resources and code uses the brushes directly. The interface is black and white; the only colors are the outlines of
/// blocks (BlockCategories, shared with the engine). So nothing may depend on color alone: errors, axes and selected things
/// also differ in wording, shape or line style.
/// </summary>
public static class Tokens
{
    public const string BackgroundHex = "#000000", BackgroundAltHex = "#080808", PanelHex = "#0E0E0E", ElevatedHex = "#181818",
        BorderHex = "#4A4A4A", AccentHex = "#FFFFFF", AccentAltHex = "#E0E0E0", WarningHex = "#D6D6D6", PurpleHex = "#BDBDBD",
        TextHex = "#FFFFFF", MutedHex = "#B4B4B4", ErrorHex = "#FFFFFF", SuccessHex = "#FFFFFF", SubtleHex = "#8E8E8E", SelectedHex = "#3C3C3C",
        AxisXHex = "#E6E6E6", AxisYHex = "#B4B4B4", AxisZHex = "#828282";

    public static readonly Color BackgroundColor = Color.Parse(BackgroundHex);
    public static readonly Color BackgroundAltColor = Color.Parse(BackgroundAltHex);
    public static readonly Color PanelColor = Color.Parse(PanelHex);
    public static readonly Color ElevatedColor = Color.Parse(ElevatedHex);
    public static readonly Color BorderColor = Color.Parse(BorderHex);
    public static readonly Color AccentColor = Color.Parse(AccentHex);
    public static readonly Color TextColor = Color.Parse(TextHex);
    public static readonly Color MutedColor = Color.Parse(MutedHex);

    public static readonly IBrush Background = Brush(BackgroundHex);
    public static readonly IBrush BackgroundAlt = Brush(BackgroundAltHex);
    public static readonly IBrush Panel = Brush(PanelHex);
    public static readonly IBrush Elevated = Brush(ElevatedHex);
    public static readonly IBrush Border = Brush(BorderHex);
    public static readonly IBrush Accent = Brush(AccentHex);
    public static readonly IBrush AccentAlt = Brush(AccentAltHex);
    public static readonly IBrush Warning = Brush(WarningHex);
    public static readonly IBrush Purple = Brush(PurpleHex);
    public static readonly IBrush Text = Brush(TextHex);
    public static readonly IBrush Muted = Brush(MutedHex);
    public static readonly IBrush Error = Brush(ErrorHex);
    public static readonly IBrush Success = Brush(SuccessHex);
    /// <summary>The weakest readable text, such as comments in code.</summary>
    public static readonly IBrush Subtle = Brush(SubtleHex);
    /// <summary>Behind selected rows and selected text, under white text.</summary>
    public static readonly IBrush Selected = Brush(SelectedHex);
    public static readonly IBrush AxisX = Brush(AxisXHex);
    public static readonly IBrush AxisY = Brush(AxisYHex);
    public static readonly IBrush AxisZ = Brush(AxisZHex);
    /// <summary>Text on accent-colored surfaces.</summary>
    public static readonly IBrush OnAccent = Background;

    /// <summary>JetBrains Mono when it is installed, otherwise the system's monospaced font.</summary>
    public static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Mono, Consolas, Menlo, monospace");

    /// <summary>The names XAML uses for the brushes above.</summary>
    public static readonly IReadOnlyDictionary<string, IBrush> Resources = new Dictionary<string, IBrush>
    {
        ["TsBg"] = Background, ["TsBgAlt"] = BackgroundAlt, ["TsPanel"] = Panel, ["TsPanelAlt"] = Elevated, ["TsBorder"] = Border,
        ["TsAccent"] = Accent, ["TsOnAccent"] = OnAccent, ["TsText"] = Text, ["TsMuted"] = Muted,
        // Fluent theme: dark text and marks on the white accent color.
        ["ToggleButtonForegroundChecked"] = OnAccent, ["ToggleButtonForegroundCheckedPointerOver"] = OnAccent, ["ToggleButtonForegroundCheckedPressed"] = OnAccent,
        ["CheckBoxCheckGlyphForegroundChecked"] = OnAccent, ["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = OnAccent, ["CheckBoxCheckGlyphForegroundCheckedPressed"] = OnAccent,
        ["AccentButtonForeground"] = OnAccent, ["AccentButtonForegroundPointerOver"] = OnAccent, ["AccentButtonForegroundPressed"] = OnAccent,
        // Hints in empty fields. The theme draws them half transparent, so they start from the bright text color.
        ["TextControlPlaceholderForeground"] = Text, ["TextControlPlaceholderForegroundPointerOver"] = Text, ["TextControlPlaceholderForegroundFocused"] = Text,
        // Selected rows and text: the theme would use the accent color, which is as white as the text on it.
        ["SystemControlHighlightListAccentLowBrush"] = Selected, ["SystemControlHighlightListAccentMediumBrush"] = Selected, ["SystemControlHighlightListAccentHighBrush"] = Selected,
        ["TreeViewItemBackgroundSelected"] = Selected, ["TreeViewItemBackgroundSelectedPointerOver"] = Selected, ["TreeViewItemBackgroundSelectedPressed"] = Selected,
        ["ComboBoxItemBackgroundSelected"] = Selected, ["ComboBoxItemBackgroundSelectedUnfocused"] = Selected, ["ComboBoxItemBackgroundSelectedPointerOver"] = Selected, ["ComboBoxItemBackgroundSelectedPressed"] = Selected,
        ["TextControlSelectionHighlightColor"] = Brush("#5A5A5A"),
    };

    /// <summary>A token color at <paramref name="opacity"/> (0..1).</summary>
    public static IBrush Tint(string hex, double opacity) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex), opacity);

    private static IBrush Brush(string hex) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex));
}
