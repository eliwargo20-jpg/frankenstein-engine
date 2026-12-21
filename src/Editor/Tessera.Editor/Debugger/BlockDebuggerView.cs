using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.VisualScripting;

namespace Tessera.Editor.Debugger;

/// <summary>
/// The Debugger tab: where the game is paused, buttons to go on block by block or frame by frame, the variables of a
/// watched object, the script stacks that run now and the blocks that failed. Clicking a stack or a failed block shows it.
/// </summary>
public sealed class BlockDebuggerView : UserControl
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Button _continue = Small("Continue", "Let the game run on until the next breakpoint (F8).");
    private readonly Button _step = Small("Next Block", "Run the block the game is paused at, then pause before the next one of the same script (F10).");
    private readonly Button _frame = Small("Next Frame", "Run one frame of the game, then pause again (Shift+F10).");
    private readonly Button _show = Small("Show Block", "Show the block the game is paused at.");
    private readonly ComboBox _watch = new() { MinWidth = 180, FontSize = 12 };
    private readonly ListBox _variables = new() { FontSize = 12 };
    private readonly ListBox _threads = new() { FontSize = 12 };
    private readonly ListBox _errors = new() { FontSize = 12 };
    private readonly TextBlock _watchTitle = Title("Variables");
    private readonly TextBlock _threadsTitle = Title("Running scripts");
    private readonly TextBlock _errorsTitle = Title("Blocks that failed");
    private List<(string Id, string Name)> _objects = [];
    private bool _suppress;
    private BlockDebugState? _state;
    private List<(string Script, string Path)> _threadTargets = [];
    private List<(string Script, string Path)> _errorTargets = [];

    public BlockDebuggerView()
    {
        _continue.Click += (_, _) => ContinueRequested?.Invoke();
        _step.Click += (_, _) => StepRequested?.Invoke();
        _frame.Click += (_, _) => FrameRequested?.Invoke();
        _show.Click += (_, _) => { if (_state?.Paused is { } p) RevealRequested?.Invoke(p.Script, p.Path); };
        _watch.SelectionChanged += (_, _) =>
        {
            if (_suppress) return;
            var i = _watch.SelectedIndex;
            WatchChanged?.Invoke(i >= 0 && i < _objects.Count ? _objects[i].Id : "");
        };
        _threads.SelectionChanged += (_, _) => Reveal(_threads, _threadTargets);
        _errors.SelectionChanged += (_, _) => Reveal(_errors, _errorTargets);

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(6, 4),
            Children = { _continue, _step, _frame, _show },
        };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        DockPanel.SetDock(bar, Dock.Left);
        top.Children.Add(bar);
        top.Children.Add(_status);

        var watchHeader = new DockPanel();
        DockPanel.SetDock(_watch, Dock.Right);
        watchHeader.Children.Add(_watch);
        watchHeader.Children.Add(_watchTitle);
        ToolTip.SetTip(_watch, "Whose variables to show while the game runs. When the game pauses at a block, that object's variables are shown.");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,6,2*,6,2*") };
        void Column(int col, Control header, Control list)
        {
            var dock = new DockPanel { Margin = new Thickness(6, 0) };
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);
            dock.Children.Add(list);
            Grid.SetColumn(dock, col);
            grid.Children.Add(dock);
        }
        Column(0, watchHeader, _variables);
        Column(2, _threadsTitle, _threads);
        Column(4, _errorsTitle, _errors);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(grid);
        Content = root;
        Show(null, false);
    }

    public event Action? ContinueRequested;
    public event Action? StepRequested;
    public event Action? FrameRequested;
    /// <summary>The object to watch changed (its id, or empty for none).</summary>
    public event Action<string>? WatchChanged;
    /// <summary>Show a block: (script id, block path).</summary>
    public event Action<string, string>? RevealRequested;

    /// <summary>Gives the name of a script from its id.</summary>
    public Func<string, string> ScriptName { get; set; } = id => id;

    /// <summary>The scene's objects that run block scripts, for the watch list. Keeps the choice when it still exists.</summary>
    public void SetObjects(IEnumerable<(string Id, string Name)> objects)
    {
        var selected = _watch.SelectedIndex >= 0 && _watch.SelectedIndex < _objects.Count ? _objects[_watch.SelectedIndex].Id : null;
        _objects = objects.ToList();
        _suppress = true;
        _watch.ItemsSource = _objects.Select(o => o.Name).ToList();
        _watch.SelectedIndex = selected is null ? -1 : _objects.FindIndex(o => o.Id == selected);
        _watch.PlaceholderText = _objects.Count == 0 ? "No object runs a block script" : "Choose an object…";
        _suppress = false;
    }

    /// <summary>The watched object's id, or empty.</summary>
    public string WatchedId => _watch.SelectedIndex >= 0 && _watch.SelectedIndex < _objects.Count ? _objects[_watch.SelectedIndex].Id : "";

    /// <summary>Selects an object to watch (when it is in the list).</summary>
    public void WatchObject(string id)
    {
        var i = _objects.FindIndex(o => o.Id == id);
        if (i >= 0 && i != _watch.SelectedIndex) _watch.SelectedIndex = i;
    }

    /// <summary>Shows the debugger state. <paramref name="running"/>: a game is running (paused or not).</summary>
    public void Show(BlockDebugState? state, bool running, bool pausedFrame = false)
    {
        _state = state;
        var paused = state?.Paused;
        _continue.IsEnabled = paused is not null || pausedFrame;
        _step.IsEnabled = paused is not null;
        _frame.IsEnabled = running;
        _show.IsEnabled = paused is not null;
        _status.Text = !running ? "Play the game (F5) to debug it. Right-click a block and choose 'Pause here' to stop the game right before that block runs."
            : paused is not null ? BlockDebugState.Describe(paused) + " Nothing in the game moves until you go on."
            : pausedFrame ? "The game is paused. Next Frame runs one frame; Continue lets it run."
            : "The game is running. Highlighted blocks are the ones running now.";
        _status.Foreground = paused is not null ? Tokens.Warning : Tokens.Muted;

        var vars = paused?.Variables ?? state?.WatchVariables ?? [];
        _watchTitle.Text = paused is not null ? $"Variables of '{paused.ObjectName}'"
            : state?.WatchName is { Length: > 0 } n ? (state.WatchExists ? $"Variables of '{n}'" : "Variables (the object is gone)") : "Variables";
        _variables.ItemsSource = vars.Count == 0
            ? new List<string> { running ? "No variables to show yet." : "—" }
            : vars.Select(v => $"{v.Name} = {Shown(v)}    ({Scope(v.Scope)}{(v.Kind is "number" or "text" ? "" : ", " + v.Kind)})").ToList();

        var threads = state?.Threads ?? [];
        _threadTargets = threads.Select(t => (t.Script, t.At ?? t.Stack)).ToList();
        _threadsTitle.Text = threads.Count == 0 ? "Running scripts" : $"Running scripts ({threads.Count})";
        _threads.ItemsSource = threads.Count == 0
            ? new List<string> { running ? "No script is running right now." : "—" }
            : threads.Select(t => $"{t.ObjectName} · {ScriptName(t.Script)}{(t.Waiting ? " · waiting" : "")}").ToList();

        var errors = state?.Errors ?? [];
        _errorTargets = errors.Select(e => (e.Script, e.Path)).Reverse().ToList();
        _errorsTitle.Text = errors.Count == 0 ? "Blocks that failed" : $"Blocks that failed ({errors.Count})";
        _errors.ItemsSource = errors.Count == 0
            ? new List<string> { "None." }
            : errors.Reverse().Select(e => $"{e.ObjectName} · {ScriptName(e.Script)}: {e.Message}").ToList();
    }

    private static string Shown(DebugVariable v) => v.Kind == "text" ? "\"" + v.Value + "\"" : v.Value.Length == 0 ? "(empty)" : v.Value;

    private static string Scope(string scope) => scope switch { "object" => "this object", "scene" => "whole scene", "global" => "whole game", _ => scope };

    private void Reveal(ListBox list, List<(string Script, string Path)> targets)
    {
        var i = list.SelectedIndex;
        if (i >= 0 && i < targets.Count) RevealRequested?.Invoke(targets[i].Script, targets[i].Path);
    }

    private static Button Small(string text, string tip)
    {
        var b = new Button { Content = text, FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static TextBlock Title(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 2, 0, 4) };
}
