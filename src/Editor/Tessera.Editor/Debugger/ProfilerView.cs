using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Debugging;

namespace Tessera.Editor.Debugger;

/// <summary>
/// The Profiler tab: where the time of a frame of the running game goes, what costs most by name, and what is in the scene.
/// The game measures only while this tab is open. Clicking a name shows the script, effect or object.
/// </summary>
public sealed class ProfilerView : UserControl
{
    /// <summary>Time for one frame at 60 frames a second.</summary>
    public const double Budget = 1000.0 / 60;
    private static readonly (string Name, string Tip)[] s_parts =
    [
        ("Scripts", "Running block scripts."),
        ("Physics", "Moving bodies and finding out what touches what."),
        ("Effects", "Moving particles and preparing them for drawing."),
        ("Drawing", "Drawing the picture: sprites, tilemaps, 3D models and the screen elements."),
        ("Everything else", "Animation, sound, other components and the engine's own work."),
        ("Waiting", "Waiting for the screen, the window and the graphics card. This is spare time, unless the graphics card is the slow part."),
    ];

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _hold = new() { Content = "Hold Numbers", FontSize = 12, Padding = new Thickness(8, 2) };
    private readonly ProgressBar[] _bars = new ProgressBar[s_parts.Length];
    private readonly TextBlock[] _times = new TextBlock[s_parts.Length];
    private readonly TextBlock _slowest = Note();
    private readonly TextBlock _counts = Note();
    private readonly TextBlock _touchTitle = Title("Touching the most");
    private readonly ListBox _items = new() { FontSize = 12 };
    private readonly ListBox _touching = new() { FontSize = 12 };
    private readonly DockPanel _touchColumn;
    private List<ProfileItem> _targets = [];
    private List<string> _touchTargets = [];
    private bool _running, _paused, _held, _filling;

    public ProfilerView()
    {
        ToolTip.SetTip(_hold, "Stop changing the numbers, so you can read them. The game goes on.");
        _hold.Click += (_, _) => { _held = !_held; ShowState(); };
        var top = new DockPanel { Margin = new Thickness(6, 4) };
        DockPanel.SetDock(_hold, Dock.Left);
        _status.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(_hold);
        top.Children.Add(_status);

        var frame = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions(string.Join(",", s_parts.Select(_ => "Auto"))) };
        for (int i = 0; i < s_parts.Length; i++)
        {
            var name = new TextBlock { Text = s_parts[i].Name, FontSize = 12, Margin = new Thickness(0, 2, 8, 2) };
            _bars[i] = new ProgressBar { Maximum = 100, MinWidth = 40, Height = 8, VerticalAlignment = VerticalAlignment.Center, Foreground = i == s_parts.Length - 1 ? Tokens.Border : Tokens.Accent };
            _times[i] = new TextBlock { FontFamily = Tokens.Mono, FontSize = 12, MinWidth = 74, TextAlignment = TextAlignment.Right, Margin = new Thickness(8, 2, 0, 2) };
            AutomationProperties.SetName(_bars[i], s_parts[i].Name);
            foreach (var (c, column) in new (Control, int)[] { (name, 0), (_bars[i], 1), (_times[i], 2) })
            {
                ToolTip.SetTip(c, s_parts[i].Tip);
                Grid.SetRow(c, i);
                Grid.SetColumn(c, column);
                frame.Children.Add(c);
            }
        }
        var left = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Children = { Title("One frame, on average"), frame, _slowest } } };

        var header = Row("Name", "Kind", "Objects", "Each frame", "Slowest", Tokens.Muted);
        header.Margin = new Thickness(4, 0, 4, 2);
        var middle = Docked(new StackPanel { Children = { Title("What costs most"), header } }, _items);
        ToolTip.SetTip(_touchTitle, "Things that touch many others are the most work for the physics. How long one single object takes can only be measured in 3D games made before version 0.17.");
        var counts = Docked(Title("In the scene now"), new ScrollViewer { Content = _counts });
        _touchColumn = Docked(_touchTitle, _touching);
        _touchColumn.Width = 150;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("5*,8*,190,Auto"), Margin = new Thickness(6, 0) };
        foreach (var (c, column) in new (Control, int)[] { (left, 0), (middle, 1), (counts, 2), (_touchColumn, 3) })
        {
            c.Margin = new Thickness(column == 0 ? 0 : 14, 0, 0, 0);
            Grid.SetColumn(c, column);
            grid.Children.Add(c);
        }

        _items.SelectionChanged += (_, _) => Clicked(_items, i => { if (i < _targets.Count) RevealRequested?.Invoke(_targets[i]); });
        _touching.SelectionChanged += (_, _) => Clicked(_touching, i => { if (i < _touchTargets.Count) ObjectRequested?.Invoke(_touchTargets[i]); });
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(grid);
        Content = root;
        Clear();
    }

    /// <summary>Show this script, effect or object.</summary>
    public event Action<ProfileItem>? RevealRequested;
    /// <summary>Show the object with this id.</summary>
    public event Action<string>? ObjectRequested;

    /// <summary>The last report that is shown, or null.</summary>
    public ProfileReport? Report { get; private set; }
    /// <summary>The line above the numbers.</summary>
    public string Status => _status.Text ?? "";

    /// <summary>Whether a game runs. The last numbers stay after it stopped.</summary>
    public void SetRunning(bool running, bool paused)
    {
        if (running && !_running) { _held = false; Clear(); }
        (_running, _paused) = (running, paused);
        ShowState();
    }

    private void Clear()
    {
        Report = null;
        for (int i = 0; i < s_parts.Length; i++) (_bars[i].Value, _times[i].Text) = (0, "—");
        (_slowest.Text, _counts.Text) = ("", "—");
        (_targets, _touchTargets) = ([], []);
        Fill(_items, []);
        Fill(_touching, []);
        _touchColumn.IsVisible = false;
        ShowState();
    }

    /// <summary>Shows a report of the game, unless the numbers are held.</summary>
    public void Show(ProfileReport report, ProfileCounts counts)
    {
        if (_held) return;
        Report = report;
        double[] parts = [report.Scripts, report.Physics, report.Effects, report.Drawing, report.Other, report.WaitingMs];
        double whole = Math.Max(report.FrameMs, 1e-6);
        for (int i = 0; i < parts.Length; i++) (_bars[i].Value, _times[i].Text) = (Math.Clamp(parts[i] / whole * 100, 0, 100), Ms(parts[i]));
        _slowest.Text = $"The slowest of these {report.Frames} frames needed {Ms(report.MaxWorkMs)}." + (report.MaxItem is { } m ? $" Most of it by name: {m}, {Ms(report.MaxItemMs)}." : "");
        _counts.Text = Join(
            (counts.Objects, "object", "objects"), (counts.Scripts, "script running on an object", "scripts running on objects"), (counts.Particles, "particle", "particles"),
            (counts.Bodies, "physics body", "physics bodies"), (counts.Contacts, "contact", "contacts"), (counts.Sprites, "picture drawn", "pictures drawn"),
            (counts.DrawCalls, "draw call", "draw calls")) + $"\n{counts.MemoryMb.ToString("0", CultureInfo.InvariantCulture)} MB used by the engine's own data";
        _targets = report.Items.ToList();
        Fill(_items, _targets.Select(i => (Control)Row(i.Name, KindName(i.Kind), i.Objects.ToString(CultureInfo.InvariantCulture), Ms(i.Ms), Ms(i.MaxMs), Tokens.Text,
            i.Objects > 1 ? $"Took the longest on '{i.TopObject}'." : i.TopObject.Length > 0 ? $"On '{i.TopObject}'." : null)));
        _touchTargets = counts.Touching.Select(t => t.Id).ToList();
        _touchColumn.IsVisible = _touchTargets.Count > 0;
        Fill(_touching, counts.Touching.Select(t => (Control)new TextBlock { Text = $"{t.Name}: {t.Touches}", TextTrimming = TextTrimming.CharacterEllipsis }));
        ShowState();
    }

    private void ShowState()
    {
        _hold.Content = _held ? "Go On" : "Hold Numbers";
        _hold.IsEnabled = _held || (_running && Report is not null);
        var numbers = Report is { } r ? Summary(r) : "";
        _status.Text = _held ? "On hold. " + numbers
            : !_running ? Report is null ? "Play the game (F5) with this tab open to see what takes its time." : "The game has stopped. The last numbers: " + numbers
            : _paused ? "The game is paused. " + numbers
            : Report is null ? "Measuring…" : numbers;
        _status.Foreground = Report is { } now && TooSlow(now) ? Tokens.Warning : Tokens.Muted;
    }

    /// <summary>The game's own work is what makes the frames long. Slow frames that mostly wait have another cause.</summary>
    private static bool TooSlow(ProfileReport r) => r.WorkMs > Budget && r.WorkMs > r.FrameMs * 0.75;

    private static string Summary(ProfileReport r)
    {
        static string Number(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        var text = $"{Number(r.FrameMs > 0 ? 1000 / r.FrameMs : 0, "0")} frames a second. The game works {Ms(r.WorkMs)} for each frame";
        if (TooSlow(r)) text += $": more than the {Ms(Budget)} it has at 60 frames a second, so it can't run smoothly.";
        else if (r.FrameMs > Budget * 1.5) text += $" and waits {Ms(r.WaitingMs)}: for the graphics card, or because other programs keep the computer busy.";
        else text += $" and has {Ms(Budget)} for that at 60 frames a second.";
        if (r.PhysicsSteps >= 1.5) text += $" The physics runs {Number(r.PhysicsSteps, "0.0")} times in each frame to catch up, so it costs that much more.";
        return text;
    }

    private void Clicked(ListBox list, Action<int> show)
    {
        if (_filling || list.SelectedIndex < 0) return;
        show(list.SelectedIndex);
        Dispatcher.UIThread.Post(() => list.SelectedIndex = -1); // so that the same one can be clicked again
    }

    private void Fill(ListBox list, IEnumerable<Control> rows)
    {
        _filling = true;
        list.ItemsSource = rows.ToList();
        _filling = false;
    }

    private static string Join(params (int Count, string One, string Many)[] counts) =>
        string.Join("\n", counts.Where((c, i) => i == 0 || c.Count > 0).Select(c => $"{c.Count.ToString("N0", CultureInfo.InvariantCulture)} {(c.Count == 1 ? c.One : c.Many)}"));

    private static string KindName(ProfileKind kind) => kind switch { ProfileKind.Script => "Script", ProfileKind.Effect => "Effect", ProfileKind.Body => "Body", _ => "Component" };

    private static string Ms(double ms) => ms.ToString(ms is > 0 and < 0.1 ? "0.000" : "0.00", CultureInfo.InvariantCulture) + " ms";

    private static Grid Row(string name, string kind, string objects, string ms, string max, IBrush brush, string? tip = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,76,56,78,78") };
        var texts = new[] { name, kind, objects, ms, max };
        for (int i = 0; i < texts.Length; i++)
        {
            var t = new TextBlock { Text = texts[i], FontSize = 12, Foreground = brush, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = i > 1 ? TextAlignment.Right : TextAlignment.Left };
            if (i > 1 && brush != Tokens.Muted) t.FontFamily = Tokens.Mono; // numbers, not the heading
            Grid.SetColumn(t, i);
            grid.Children.Add(t);
        }
        AutomationProperties.SetName(grid, $"{name}, {kind}, {ms} each frame");
        if (tip is not null) ToolTip.SetTip(grid, tip);
        return grid;
    }

    private static DockPanel Docked(Control top, Control rest)
    {
        DockPanel.SetDock(top, Dock.Top);
        return new DockPanel { Children = { top, rest } };
    }

    private static TextBlock Note() => new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Tokens.Muted, Margin = new Thickness(0, 4, 0, 4) };
    private static TextBlock Title(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 2, 0, 4) };
}
