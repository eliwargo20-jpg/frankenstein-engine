using System.Text.Json.Nodes;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>What a text on the clipboard holds.</summary>
public enum ClipKind { Nothing, Objects, Blocks }

/// <summary>
/// The texts that copied objects and blocks have on the clipboard. The clipboard can hold anything, also from a web page, so
/// a text is only used after its mark was found and its content was read with the same checks as a project file.
/// </summary>
public static class ClipText
{
    private const string Mark = "frankensteinClipboard";
    /// <summary>Longer texts are not looked at.</summary>
    public const int MaxLength = 64_000_000;

    public static ClipKind KindOf(string? text) => Parse(text)?.Kind ?? ClipKind.Nothing;

    internal static string Write(ClipKind kind, JsonObject content)
    {
        content.Insert(0, Mark, kind.ToString().ToLowerInvariant());
        return Json.Format(content);
    }

    internal static JsonObject? Read(string? text, ClipKind kind) => Parse(text) is { } found && found.Kind == kind ? found.Root : null;

    private static (ClipKind Kind, JsonObject Root)? Parse(string? text)
    {
        if (text is null || text.Length > MaxLength || !text.TrimStart().StartsWith('{') || !text.Contains(Mark, StringComparison.Ordinal)) return null;
        if (Json.ParseObject(text, new IssueList()) is not { } root || root[Mark] is not JsonValue v || !v.TryGetValue<string>(out var name)) return null;
        return name switch { "objects" => (ClipKind.Objects, root), "blocks" => (ClipKind.Blocks, root), _ => null };
    }
}
