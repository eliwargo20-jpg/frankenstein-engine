using Avalonia;
using Avalonia.Controls;
using Tessera.Debugging;
using Tessera.Serialization;

namespace Tessera.Editor.Copying;

/// <summary>
/// The clipboard of the computer, so that copies also reach another window of the editor. Another program can hold it for a
/// moment; that is reported and never throws.
/// </summary>
public static class SystemClipboard
{
    public const string Busy = "Another program is using the clipboard. Try again in a moment.";

    public const string CutWouldLose = "Not cut: this has damaged parts, and they would be lost. Drag it instead, or use Remove Damaged Parts in the Edit menu first.";

    /// <summary>Puts a text on the clipboard. False when that failed; what was there may still be there.</summary>
    public static async Task<bool> WriteAsync(Visual view, string text)
    {
        try
        {
            if (TopLevel.GetTopLevel(view)?.Clipboard is not { } clipboard) return false;
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("editor", $"Could not copy: {ex.Message}");
            return false;
        }
    }

    /// <summary>The text on the clipboard: "" when it has none, null when it could not be read.</summary>
    public static async Task<string?> ReadAsync(Visual view)
    {
        try
        {
            return TopLevel.GetTopLevel(view)?.Clipboard is { } clipboard ? await clipboard.GetTextAsync() ?? "" : null;
        }
        catch (Exception ex)
        {
            Log.Warn("editor", $"Could not paste: {ex.Message}");
            return null;
        }
    }

    /// <summary>Why a text can't be pasted where <paramref name="wanted"/> is expected, in plain words.</summary>
    public static string WhyNot(string? text, ClipKind wanted) => text is null ? Busy : (ClipText.KindOf(text), wanted) switch
    {
        (ClipKind.Blocks, ClipKind.Objects) => "You copied blocks. Open Logic to paste them into a script.",
        (ClipKind.Objects, ClipKind.Blocks) => "You copied objects. Open Scene to paste them.",
        (ClipKind.Nothing, ClipKind.Objects) => "There is nothing to paste. Select an object and press Ctrl+C first.",
        (ClipKind.Nothing, _) => "There is nothing to paste. Click a block and press Ctrl+C first.",
        _ => "What you copied can't be used here. It may come from a newer version of the program.",
    };
}
