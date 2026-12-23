using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Tessera.EntityComponentSystem;

namespace Tessera.Editor.Hierarchy;

/// <summary>One line of the object list. It is only data: the controls for it exist while it can be seen.</summary>
internal sealed class HierarchyRow(GameObject obj)
{
    public GameObject Object { get; set; } = obj;
    /// <summary>How many parents it is shown under.</summary>
    public int Depth { get; set; }
    public bool HasChildren { get; set; }
    public bool IsOpen { get; set; }
    /// <summary>Its place in the list, or -1 while a closed parent or the search hides it.</summary>
    public int Index { get; set; } = -1;
    /// <summary>The controls that showed it last. They may show nothing any more.</summary>
    public HierarchyRowView? View { get; set; }
}

/// <summary>The controls of a row that can be seen: the arrow, the icon and the name.</summary>
internal sealed class HierarchyRowView : StackPanel
{
    private const double Indent = 16;
    private readonly ToggleButton _arrow = new() { Focusable = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _icon = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center };

    public HierarchyRowView(Action toggle)
    {
        Orientation = Orientation.Horizontal;
        Background = Brushes.Transparent; // the tooltip shows on the whole row
        // The arrow of the theme's own tree.
        if (Application.Current?.TryGetResource("FluentTreeViewExpandCollapseChevron", null, out var theme) == true) _arrow.Theme = theme as ControlTheme;
        _arrow.Click += (_, _) => toggle();
        Children.Add(new Panel { Width = 36, Children = { _arrow } });
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _icon, _name } });
    }

    public void Show(HierarchyRow row, string icon, IBrush iconColor, string about)
    {
        Margin = new Thickness(row.Depth * Indent, 0, 0, 0);
        _arrow.IsVisible = row.HasChildren;
        _arrow.IsChecked = row.IsOpen;
        Avalonia.Automation.AutomationProperties.SetName(_arrow, $"{(row.IsOpen ? "Close" : "Open")} {row.Object.Name}");
        _icon.Text = icon;
        _icon.Foreground = iconColor;
        _name.Text = row.Object.Name;
        _name.Opacity = row.Object.Active ? 1 : 0.45;
        if (!Equals(ToolTip.GetTip(this), about)) ToolTip.SetTip(this, about);
    }
}

internal static class RowList
{
    /// <summary>More single changes than this are slower than showing the list afresh.</summary>
    private const int ManyMoves = 100;

    /// <summary>
    /// Makes <paramref name="rows"/> the same as <paramref name="wanted"/>, changing only what is different, so that the rows that stay keep
    /// their controls, the focus and the place the list is scrolled to.
    /// </summary>
    public static void Arrange(AvaloniaList<HierarchyRow> rows, List<HierarchyRow> wanted)
    {
        var keep = wanted.ToHashSet();
        for (int end = rows.Count; end > 0;)
        {
            if (keep.Contains(rows[end - 1])) { end--; continue; }
            int start = end - 1;
            while (start > 0 && !keep.Contains(rows[start - 1])) start--;
            rows.RemoveRange(start, end - start);
            end = start;
        }
        var present = rows.ToHashSet();
        int moves = 0;
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < rows.Count && rows[i] == wanted[i]) continue;
            if (!present.Contains(wanted[i]))
            {
                int count = 1;
                while (i + count < wanted.Count && !present.Contains(wanted[i + count])) count++;
                rows.InsertRange(i, wanted.GetRange(i, count));
                i += count - 1;
                continue;
            }
            if (++moves > ManyMoves)
            {
                rows.Clear();
                rows.AddRange(wanted);
                return;
            }
            if (i + 1 < rows.Count && rows[i + 1] == wanted[i]) // the one in between comes later
            {
                present.Remove(rows[i]);
                rows.RemoveAt(i);
                continue;
            }
            rows.Remove(wanted[i]);
            rows.Insert(i, wanted[i]);
        }
    }
}
