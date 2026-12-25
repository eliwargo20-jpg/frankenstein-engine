using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.Rendering2D;
using Tessera.Validation;
using Color = Avalonia.Media.Color;

namespace Tessera.Editor.Debugger;

/// <summary>
/// Bottom panel: Console (engine + game output), Problems (validation), Debugger (block scripts of the running game),
/// Profiler (what takes the running game's time), Assets (the asset browser) and Build Output.
/// </summary>
public sealed class BottomPanel : UserControl
{
    private const int MaxLines = 3000;

    private readonly TabControl _tabs = new();
    private readonly ListBox _console = new() { FontFamily = Tokens.Mono, FontSize = 12 };
    private readonly ListBox _problems = new() { FontSize = 12 };
    private readonly TextBox _build = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = Tokens.Mono, FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TabItem _problemsTab;
    private readonly TabItem _debuggerTab, _profilerTab, _assetsTab, _buildTab;
    private readonly CheckBox _errorsOnly = new() { Content = "Errors only", FontSize = 12 };
    private readonly List<(string Text, LogLevel Level)> _lines = [];

    private static readonly IBrush InfoBrush = Tokens.Text;
    private static readonly IBrush WarnBrush = Tokens.Warning;
    private static readonly IBrush ErrorBrush = Tokens.Error;
    private static readonly IBrush DebugBrush = Tokens.Muted;

    public BottomPanel()
    {
        var clear = new Button { Content = "Clear", FontSize = 12, Padding = new Thickness(8, 2) };
        clear.Click += (_, _) => { _lines.Clear(); _console.Items.Clear(); };
        _errorsOnly.IsCheckedChanged += (_, _) => RefreshConsole();
        var consoleBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 4), Children = { clear, _errorsOnly } };
        var consoleDock = new DockPanel();
        DockPanel.SetDock(consoleBar, Dock.Top);
        consoleDock.Children.Add(consoleBar);
        consoleDock.Children.Add(_console);

        var validate = new Button { Content = "Validate Project", FontSize = 12, Padding = new Thickness(8, 2) };
        validate.Click += (_, _) => ValidateRequested?.Invoke();
        var problemsDock = new DockPanel();
        var problemsBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4), Children = { validate } };
        DockPanel.SetDock(problemsBar, Dock.Top);
        problemsDock.Children.Add(problemsBar);
        problemsDock.Children.Add(_problems);

        _problemsTab = new TabItem { Header = "Problems", Content = problemsDock };
        _tabs.Items.Add(new TabItem { Header = "Console", Content = consoleDock });
        _tabs.Items.Add(_problemsTab);
        _tabs.Items.Add(_debuggerTab = new TabItem { Header = "Debugger", Content = Debugger });
        _tabs.Items.Add(_profilerTab = new TabItem { Header = "Profiler", Content = Profiler });
        _tabs.Items.Add(_assetsTab = new TabItem { Header = "Assets", Content = Assets });
        _tabs.Items.Add(_buildTab = new TabItem { Header = "Build Output", Content = new ScrollViewer { Content = _build } });
        foreach (var t in _tabs.Items.OfType<TabItem>()) { t.FontSize = 12; t.MinHeight = 28; t.Padding = new Thickness(10, 0); }
        Content = _tabs;
        _tabs.SelectionChanged += (_, e) => { if (e.Source == _tabs) TabChanged?.Invoke(); };

        Log.Logged += e => Dispatcher.UIThread.Post(() => Append(e.ToString(), e.Level));
    }

    public event Action? ValidateRequested;

    /// <summary>The Debugger tab: pause, step and watch block scripts of the running game.</summary>
    public BlockDebuggerView Debugger { get; } = new();

    public void ShowDebugger() => _tabs.SelectedItem = _debuggerTab;

    /// <summary>The Profiler tab: what takes the running game's time.</summary>
    public ProfilerView Profiler { get; } = new();
    public bool IsProfilerOpen => _tabs.SelectedItem == _profilerTab;
    public void ShowProfiler() => _tabs.SelectedItem = _profilerTab;
    /// <summary>Another tab was opened.</summary>
    public event Action? TabChanged;

    /// <summary>The Assets tab: search, previews, prefabs and file actions.</summary>
    public AssetBrowser.AssetBrowserView Assets { get; } = new();

    public void Attach(EditorSession? session)
    {
        Assets.Attach(session);
        _problems.Items.Clear();
    }

    /// <summary>Appends a line (any thread → posts to UI thread).</summary>
    public void AppendFromAnyThread(string text, bool error) =>
        Dispatcher.UIThread.Post(() => Append(text, error ? LogLevel.Error : text.Contains("[warning]") ? LogLevel.Warning : LogLevel.Info));

    private void Append(string text, LogLevel level)
    {
        _lines.Add((text, level));
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        if (_errorsOnly.IsChecked == true && level < LogLevel.Warning) return;
        _console.Items.Add(Line(text, level));
        while (_console.Items.Count > MaxLines) _console.Items.RemoveAt(0);
        _console.ScrollIntoView(_console.Items.Count - 1);
    }

    private void RefreshConsole()
    {
        _console.Items.Clear();
        foreach (var (t, l) in _lines)
            if (_errorsOnly.IsChecked != true || l >= LogLevel.Warning) _console.Items.Add(Line(t, l));
    }

    private static TextBlock Line(string text, LogLevel level) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = level switch { LogLevel.Error => ErrorBrush, LogLevel.Warning => WarnBrush, LogLevel.Debug => DebugBrush, _ => InfoBrush },
    };

    public void ShowConsole() => _tabs.SelectedIndex = 0;

    /// <summary>A game starts: shows what it writes, unless the profiler is open to measure it.</summary>
    public void ShowForPlay() { if (!IsProfilerOpen) ShowConsole(); }
    public void ShowAssets() => _tabs.SelectedItem = _assetsTab;

    /// <summary>Shows validation results in the Problems tab.</summary>
    public void ShowProblems(IReadOnlyList<ValidationIssue> issues, bool focus)
    {
        _problems.Items.Clear();
        foreach (var i in issues.OrderByDescending(i => i.Severity))
        {
            var brush = i.Severity == IssueSeverity.Error ? ErrorBrush : i.Severity == IssueSeverity.Warning ? WarnBrush : InfoBrush;
            var where = string.Join(" ", new[] { i.File, i.JsonPath }.Where(x => !string.IsNullOrEmpty(x)));
            var panel = new StackPanel { Margin = new Thickness(2, 2) };
            panel.Children.Add(new TextBlock { Text = $"{i.Severity.ToString().ToUpperInvariant()} {i.Code}  {i.Message}", Foreground = brush, TextWrapping = TextWrapping.Wrap });
            if (where.Length > 0 || i.Hint is not null)
                panel.Children.Add(new TextBlock { Text = $"{where}{(i.Hint is null ? "" : "  →  " + i.Hint)}", Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            _problems.Items.Add(panel);
        }
        if (issues.Count == 0) _problems.Items.Add(new TextBlock { Text = "No problems found.", Classes = { "muted" } });
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        _problemsTab.Header = errors > 0 ? $"Problems ({errors})" : "Problems";
        if (focus) _tabs.SelectedItem = _problemsTab;
    }

    public void SetBuildOutput(string text, bool focus)
    {
        _build.Text = text;
        if (focus) _tabs.SelectedItem = _buildTab;
    }
}
