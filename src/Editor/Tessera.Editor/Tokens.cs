using Avalonia.Media;

namespace Tessera.Editor;

/// <summary>
/// The editor's design tokens: the only place where interface colors and fonts are defined. App registers them as
/// XAML resources and code uses the brushes directly. Two palettes live elsewhere on purpose: block categories
/// (BlockCategories, shared with the engine) and C# syntax highlighting (CodeWorkspace).
/// </summary>
public static class Tokens
{
    public const string BackgroundHex = "#070B11", BackgroundAltHex = "#0B1119", PanelHex = "#111A25", ElevatedHex = "#1A2633",
        BorderHex = "#3A4D61", AccentHex = "#35C9BD", AccentAltHex = "#A5D66B", WarningHex = "#E8AE58", PurpleHex = "#A68AE8",
        TextHex = "#F7FAFC", MutedHex = "#A9B8C6", ErrorHex = "#EF7373", SuccessHex = "#A5D66B", BlueHex = "#6FA8F0";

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
    /// <summary>Third axis color (Z), next to <see cref="Error"/> (X) and <see cref="Success"/> (Y).</summary>
    public static readonly IBrush Blue = Brush(BlueHex);
    /// <summary>Text on accent-colored surfaces.</summary>
    public static readonly IBrush OnAccent = Background;

    /// <summary>JetBrains Mono when it is installed, otherwise the system's monospaced font.</summary>
    public static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Mono, Consolas, Menlo, monospace");

    /// <summary>The names XAML uses for the brushes above.</summary>
    public static readonly IReadOnlyDictionary<string, IBrush> Resources = new Dictionary<string, IBrush>
    {
        ["TsBg"] = Background, ["TsBgAlt"] = BackgroundAlt, ["TsPanel"] = Panel, ["TsPanelAlt"] = Elevated, ["TsBorder"] = Border,
        ["TsAccent"] = Accent, ["TsOnAccent"] = OnAccent, ["TsText"] = Text, ["TsMuted"] = Muted,
        // Fluent theme: dark text and marks on the bright accent color.
        ["ToggleButtonForegroundChecked"] = OnAccent, ["ToggleButtonForegroundCheckedPointerOver"] = OnAccent, ["ToggleButtonForegroundCheckedPressed"] = OnAccent,
        ["CheckBoxCheckGlyphForegroundChecked"] = OnAccent, ["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = OnAccent, ["CheckBoxCheckGlyphForegroundCheckedPressed"] = OnAccent,
        ["AccentButtonForeground"] = OnAccent, ["AccentButtonForegroundPointerOver"] = OnAccent, ["AccentButtonForegroundPressed"] = OnAccent,
        // Hints in empty fields. The theme draws them half transparent, so they start from the bright text color.
        ["TextControlPlaceholderForeground"] = Text, ["TextControlPlaceholderForegroundPointerOver"] = Text, ["TextControlPlaceholderForegroundFocused"] = Text,
    };

    /// <summary>A token color at <paramref name="opacity"/> (0..1).</summary>
    public static IBrush Tint(string hex, double opacity) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex), opacity);

    private static IBrush Brush(string hex) => new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(hex));
}
