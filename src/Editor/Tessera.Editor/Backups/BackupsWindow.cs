using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Projects;

namespace Tessera.Editor.Backups;

/// <summary>Lists older versions of the project's files and what was deleted, and lets the user choose one to restore. It changes nothing itself.</summary>
public sealed class BackupsWindow : Window
{
    private readonly GameProject _project;
    private readonly IReadOnlyList<BackupItem> _all;
    private readonly TextBox _search = new() { Watermark = "Search…", Classes = { "field" } };
    private readonly ListBox _items = new() { Background = Brushes.Transparent };
    private readonly ListBox _copies = new() { Background = Brushes.Transparent };
    private readonly TextBlock _about = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, MinHeight = 66 };
    private readonly Button _restore = new() { Content = "Restore", Classes = { "accent" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsEnabled = false };

    /// <summary>What the user chose, or null when the window was closed.</summary>
    public (BackupItem Item, BackupCopy Copy)? Chosen { get; private set; }

    /// <param name="file">What to select first, relative to the project: a file that is damaged.</param>
    public BackupsWindow(GameProject project, IReadOnlyList<BackupItem> items, int unmatched, string? file = null)
    {
        _project = project;
        _all = items;
        _file = file;
        Title = "Restore a Backup";
        Width = 720;
        Height = 520;
        MinWidth = 520;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _search.TextChanged += (_, _) => Fill();
        _items.SelectionChanged += (_, _) => ShowCopies();
        _copies.SelectionChanged += (_, _) => ShowAbout();
        _restore.Click += (_, _) =>
        {
            if (Item is not { } item || Copy is not { } copy) return;
            Chosen = (item, copy);
            Close();
        };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        cancel.Click += (_, _) => Close();

        var intro = new TextBlock
        {
            Text = "Saving keeps the last 10 versions of each file, and what you delete is kept too. Restoring keeps the version you have now in this list, so you can go back.",
            Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
        };
        var left = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(_search, Dock.Top);
        _search.Margin = new Thickness(0, 0, 0, 6);
        left.Children.Add(_search);
        left.Children.Add(Framed(_items));
        var right = new DockPanel();
        var heading = new TextBlock { Text = "Versions, newest first", Classes = { "muted" }, FontSize = 12, Margin = new Thickness(0, 6, 0, 10) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(_about, Dock.Bottom);
        _about.Margin = new Thickness(0, 8, 0, 0);
        right.Children.Add(heading);
        right.Children.Add(_about);
        right.Children.Add(Framed(_copies));
        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { left, right } };
        Grid.SetColumn(right, 1);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _restore, cancel } };
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(new TextBlock
        {
            Text = unmatched == 0 ? "" : $"{unmatched} older cop{(unmatched == 1 ? "y is" : "ies are")} not shown, because it isn't clear which file they belong to.",
            Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        });

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(intro);
        root.Children.Add(bottom);
        root.Children.Add(lists);
        Content = root;
        Fill();
    }

    private static Border Framed(Control c) => new() { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Child = c };

    private BackupItem? Item => (_items.SelectedItem as Control)?.Tag as BackupItem;
    private BackupCopy? Copy => (_copies.SelectedItem as Control)?.Tag as BackupCopy;

    private readonly string? _file;

    private void Fill()
    {
        var query = (_search.Text ?? "").Trim();
        var kept = Item;
        _items.Items.Clear();
        foreach (var item in _all.Where(i => query.Length == 0 || i.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || i.Kind.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        {
            var row = Row(item, item.Name, item.Deleted ? item.Kind + ", deleted" : item.Kind);
            ToolTip.SetTip(row, item.Target);
            _items.Items.Add(row);
            if (kept is null ? item.Target == _file && !item.Deleted : ReferenceEquals(item, kept)) _items.SelectedItem = row;
        }
        if (_items.Items.Count == 0) _items.Items.Add(new TextBlock { Text = _all.Count == 0 ? "No older versions yet. They appear here after you save changes or delete something." : "Nothing matches the search.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
        if (_items.SelectedItem is null) _items.SelectedIndex = 0;
    }

    private static StackPanel Row(object tag, string text, string more)
    {
        var row = new StackPanel { Tag = tag, Spacing = 1 };
        row.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        row.Children.Add(new TextBlock { Text = more, Classes = { "muted" }, FontSize = 11 });
        return row;
    }

    private void ShowCopies()
    {
        _copies.Items.Clear();
        if (Item is { } item)
            foreach (var copy in item.Copies) _copies.Items.Add(Row(copy, TimeText(copy.SavedUtc, DateTime.Now), copy.FromTrash ? "when it was deleted" : "replaced by a newer version"));
        if (_copies.Items.Count > 0) _copies.SelectedIndex = 0;
        ShowAbout();
    }

    private void ShowAbout()
    {
        _about.Text = Item is { } item && Copy is { } copy ? ProjectBackups.Describe(_project, item, copy) : "";
        _restore.IsEnabled = Copy is not null;
    }

    /// <summary>A time as people say it: "Today, 14:32:05".</summary>
    public static string TimeText(DateTime utc, DateTime now)
    {
        var t = utc.ToLocalTime();
        var day = t.Date == now.Date ? "Today" : t.Date == now.Date.AddDays(-1) ? "Yesterday" : t.ToString("D", CultureInfo.CurrentCulture);
        return $"{day}, {t.ToString("T", CultureInfo.CurrentCulture)}";
    }
}
