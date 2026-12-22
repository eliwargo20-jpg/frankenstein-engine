using Avalonia;
using Avalonia.Controls;
using Tessera.VisualScripting;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>Where things are in the Logic workspace, so the tutorial can point at them.</summary>
public sealed partial class BlockWorkspace
{
    private readonly Button _new, _makeVariable;

    /// <summary>Every block script of the project, with unsaved changes.</summary>
    public IReadOnlyList<BlockScriptDocument> Documents => _scripts.Select(s => s.Doc).ToList();

    public Control NewScriptButton => _new;
    public Control AttachButton => _attach;
    public Control MakeVariableButton => _makeVariable;
    public Control ScriptBox => _scriptBox;

    /// <summary>The block the tutorial asks for. Opening its group then shows this block, also when the group is longer than the palette.</summary>
    public string? SoughtBlock { get; set; }

    private double OffsetFor(string category)
    {
        var top = _palette.OffsetOf(category);
        if (SoughtBlock is not { } id || BlockLibrary.Default.Get(id)?.Category != category || _palette.BlockAt(id) is not { } r) return top;
        return Math.Max(top, r.Bottom + 12 - _paletteScroll.Viewport.Height);
    }

    /// <summary>
    /// A block in the palette: its place while it can be seen, otherwise the button of its group, which scrolls to it and
    /// ends a search.
    /// </summary>
    public (Control Control, Rect? Part)? PalettePlace(string block)
    {
        if (_palette.BlockAt(block) is { } r && _paletteScroll.Viewport.Height > 0)
        {
            var top = r.Y - _paletteScroll.Offset.Y;
            if (top >= 0 && top + r.Height <= _paletteScroll.Viewport.Height) return (_palette, r);
        }
        return BlockLibrary.Default.Get(block) is { } def && _categoryButtons.TryGetValue(def.Category, out var group) && group.IsVisible ? (group, null) : null;
    }
}
