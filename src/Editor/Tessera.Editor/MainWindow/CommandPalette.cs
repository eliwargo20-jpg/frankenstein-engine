using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tessera.Editor.MainWindow;

/// <summary>One entry of the command palette.</summary>
public sealed record PaletteCommand(string Name, string Detail, Action Run);

/// <summary>Search box over everything the editor can do right now (Ctrl+K): commands, scenes and objects.</summary>
public sealed class CommandPalette : Border
{
    private const int MaxResults = 60;
    private readonly TextBox _search = new() { Watermark = "Search commands, scenes and objects…", BorderThickness = new Thickness(0), FontSize = 14, Padding = new Thickness(12, 10) };
    private readonly ListBox _list = new() { MaxHeight = 380, Background = Brushes.Transparent };
    private IReadOnlyList<PaletteCommand> _all = [];
    private List<PaletteCommand> _shown = [];
    private IInputElement? _returnFocus;

    public CommandPalette()
    {
        IsVisible = false;
        Width = 560;
        Margin = new Thickness(0, 60, 0, 0);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Background = Tokens.Panel;
        BorderBrush = Tokens.Border;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(4);
        BoxShadow = BoxShadows.Parse("0 12 40 0 #80000000");
        var dock = new DockPanel();
        DockPanel.SetDock(_search, Dock.Top);
        dock.Children.Add(_search);
        dock.Children.Add(_list);
        Child = dock;

        _search.TextChanged += (_, _) => Filter();
        _list.Tapped += (_, _) => RunSelected();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        LostFocus += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!IsKeyboardFocusWithin) Hide(); });
    }

    public void Show(IReadOnlyList<PaletteCommand> commands)
    {
        _returnFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        _all = commands;
        _search.Text = "";
        Filter();
        IsVisible = true;
        _search.Focus();
    }

    public void Hide() => IsVisible = false;

    /// <summary>Commands containing every typed word; names that start with the text come first.</summary>
    public static List<PaletteCommand> Search(IEnumerable<PaletteCommand> commands, string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return commands
            .Where(c => words.All(w => c.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Detail.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(c => c.Name.StartsWith(text.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(MaxResults).ToList();
    }

    private void Filter()
    {
        _shown = Search(_all, _search.Text ?? "");
        _list.ItemsSource = _shown.Select(Row).ToList();
        _list.SelectedIndex = _shown.Count > 0 ? 0 : -1;
    }

    private static Control Row(PaletteCommand c)
    {
        var detail = new TextBlock { Text = c.Detail, Foreground = Tokens.Muted, FontSize = 11, FontFamily = Tokens.Mono, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(detail, Dock.Right);
        return new DockPanel { Children = { detail, new TextBlock { Text = c.Name } } };
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Hide(); _returnFocus?.Focus(); break;
            case Key.Enter: RunSelected(); break;
            case Key.Down: Move(1); break;
            case Key.Up: Move(-1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Move(int by)
    {
        if (_shown.Count == 0) return;
        _list.SelectedIndex = (_list.SelectedIndex + by + _shown.Count) % _shown.Count;
        _list.ScrollIntoView(_list.SelectedIndex);
    }

    private void RunSelected()
    {
        if (_list.SelectedIndex < 0 || _list.SelectedIndex >= _shown.Count) return;
        var command = _shown[_list.SelectedIndex];
        Hide();
        _returnFocus?.Focus();
        command.Run();
    }
}
