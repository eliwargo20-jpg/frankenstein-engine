using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Scripting;
using Tessera.Projects;
using Tessera.Validation;
using Color = Avalonia.Media.Color;

namespace Tessera.Editor.CodeEditor;

/// <summary>
/// The Code workspace: C# scripts in Scripts/ with syntax highlighting, live compiler diagnostics (squiggles and a problems
/// list), Save &amp; Apply (recompiles and reloads the scripts into the editor when the project is trusted), new-script
/// templates, the trust banner, and a read-only view of the C# generated from the open block script.
/// </summary>
public sealed class CodeWorkspace : UserControl
{
    private sealed class OpenFile
    {
        public required string Relative;
        public string Text = "";
        public string Saved = "";
        public bool Dirty => Text != Saved;
    }

    private const string GeneratedEntry = "(blocks) generated C#";

    private readonly List<OpenFile> _files = new();
    private OpenFile? _current;
    private EditorSession? _session;
    private bool _loading;
    private IReadOnlyList<ValidationIssue> _issues = [];
    private int _compileVersion;

    private readonly TextEditor _editor = new()
    {
        ShowLineNumbers = true,
        FontFamily = Tokens.Mono,
        FontSize = 13,
        Background = Tokens.Background,
        Foreground = Tokens.Text,
        LineNumbersForeground = Tokens.Muted,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly ListBox _fileList = new() { MinWidth = 200, FontSize = 12 };
    private readonly ListBox _problemList = new() { MaxHeight = 140, FontSize = 12 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted, Margin = new Thickness(10, 0) };
    private readonly Border _trustBanner = new() { Background = Tokens.Tint(Tokens.WarningHex, 0.15), Padding = new Thickness(10, 6), IsVisible = false };
    private readonly TextBlock _trustText = new() { TextWrapping = TextWrapping.Wrap, Foreground = Tokens.Warning, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _compileTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DiagnosticRenderer _squiggles;
    private readonly Button _save, _apply;

    /// <summary>Supplies the generated C# of the open block script.</summary>
    public Func<string>? GeneratedCode { get; set; }

    /// <summary>Raised after scripts were reloaded into the editor (inspector, palette and scene must refresh).</summary>
    public event Action? ScriptsReloaded;
    public event Action? StateChanged;

    public CodeWorkspace()
    {
        _editor.SyntaxHighlighting = DarkCSharp();
        _editor.Options.ConvertTabsToSpaces = true;
        _editor.Options.IndentationSize = 4;
        _editor.Options.HighlightCurrentLine = true;
        _editor.TextArea.TextView.CurrentLineBackground = Tokens.BackgroundAlt;
        _editor.TextArea.SelectionBrush = Tokens.Tint(Tokens.AccentHex, 0.3);
        _squiggles = new DiagnosticRenderer(this);
        _editor.TextArea.TextView.BackgroundRenderers.Add(_squiggles);
        _editor.TextChanged += (_, _) =>
        {
            if (_loading || _current is null) return;
            _current.Text = _editor.Text;
            _compileTimer.Stop();
            _compileTimer.Start();
            UpdateState();
        };
        _compileTimer.Tick += (_, _) => { _compileTimer.Stop(); _ = CheckAsync(); };

        var newBtn = Tool("New Script", "Create a C# script from a template");
        newBtn.Click += async (_, _) => await NewScriptAsync();
        _save = Tool("Save", "Save changed scripts (Ctrl+S)");
        _save.Click += (_, _) => SaveAll(apply: false);
        _apply = Tool("Save & Apply", "Save, compile and reload the scripts into the editor (F7)");
        _apply.Click += (_, _) => SaveAll(apply: true);
        var folder = Tool("Show Folder", "Open the Scripts folder");
        folder.Click += (_, _) =>
        {
            if (_session is null) return;
            var dir = Path.Combine(_session.Project.RootPath, ScriptDeclarations.Folder);
            Directory.CreateDirectory(dir);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { Log.Warn("code", ex.Message); }
        };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6), Children = { newBtn, _save, _apply, folder, _status } };

        var trustBtn = new Button { Content = "Trust this project…", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        trustBtn.Click += async (_, _) => await AskTrustAsync();
        var bannerDock = new DockPanel();
        DockPanel.SetDock(trustBtn, Dock.Right);
        bannerDock.Children.Add(trustBtn);
        bannerDock.Children.Add(_trustText);
        _trustBanner.Child = bannerDock;

        _fileList.SelectionChanged += (_, _) =>
        {
            if (_fileList.SelectedItem is not string label) return;
            var rel = label.TrimStart('●', ' ');
            if (rel == GeneratedEntry) ShowGenerated();
            else if (_files.FirstOrDefault(f => f.Relative == rel) is { } f) Open(f);
        };
        _problemList.SelectionChanged += (_, _) =>
        {
            if (_problemList.SelectedIndex is var i && i >= 0 && i < _issues.Count) GoTo(_issues[i]);
        };

        var left = new DockPanel { Background = Tokens.BackgroundAlt };
        var leftTitle = new TextBlock { Text = "SCRIPTS", Classes = { "panelTitle" } };
        DockPanel.SetDock(leftTitle, Dock.Top);
        left.Children.Add(leftTitle);
        left.Children.Add(_fileList);

        var problemsTitle = new TextBlock { Text = "Compiler messages", Foreground = Tokens.Muted, FontSize = 11, Margin = new Thickness(8, 4, 8, 2) };
        var problems = new DockPanel { Background = Tokens.Background };
        DockPanel.SetDock(problemsTitle, Dock.Top);
        problems.Children.Add(problemsTitle);
        problems.Children.Add(_problemList);

        var center = new DockPanel();
        DockPanel.SetDock(_trustBanner, Dock.Top);
        DockPanel.SetDock(problems, Dock.Bottom);
        center.Children.Add(_trustBanner);
        center.Children.Add(problems);
        center.Children.Add(_editor);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("220,4,*") };
        Grid.SetColumn(left, 0);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(center, 2);
        body.Children.Add(left);
        body.Children.Add(splitter);
        body.Children.Add(center);

        var root = new DockPanel { Background = Tokens.Background };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(body);
        Content = root;

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F7) { SaveAll(apply: true); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        UpdateState();
    }

    private static Button Tool(string text, string tip)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 3), FontSize = 12 };
        ToolTip.SetTip(b, tip);
        return b;
    }

    public bool IsDirty => _files.Any(f => f.Dirty);

    private readonly HashSet<string> _drafted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Autosaves unsaved scripts as drafts, and removes the drafts of scripts that no longer have unsaved changes.</summary>
    public void SaveDrafts(DraftStore drafts)
    {
        foreach (var f in _files)
        {
            if (f.Dirty) { drafts.Save(f.Relative, f.Text); _drafted.Add(f.Relative); }
            else if (_drafted.Remove(f.Relative)) drafts.Clear(f.Relative);
        }
    }

    /// <summary>Puts a recovered draft back as unsaved text. It is not loaded into the editor or run.</summary>
    public void RestoreDraft(Draft draft)
    {
        var f = _files.FirstOrDefault(x => string.Equals(x.Relative, draft.RelativePath, StringComparison.OrdinalIgnoreCase));
        if (f is null) _files.Add(f = new OpenFile { Relative = draft.RelativePath });
        f.Text = draft.Text;
        _drafted.Add(f.Relative);
        Reload(f);
    }

    /// <summary>Goes back to the saved text of every script (the user chose not to save).</summary>
    public void DiscardChanges()
    {
        foreach (var f in _files) f.Text = f.Saved;
        if (_current is { } open) Reload(open);
    }

    private void Reload(OpenFile f)
    {
        _current = null; // forces Open to show the new text
        Open(f);
        _ = CheckAsync();
    }
    public IEnumerable<string> FileNames => _files.Select(f => f.Relative);
    public string StatusText => _status.Text ?? "";

    /// <summary>Opens a script by project-relative path. Returns false if there is none.</summary>
    public bool OpenFileByPath(string relative)
    {
        var f = _files.FirstOrDefault(f => string.Equals(f.Relative, relative.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
        if (f is null) return false;
        Open(f);
        return true;
    }

    // ================================================================================================ session

    public void Attach(EditorSession? session)
    {
        _session = session;
        _files.Clear();
        _current = null;
        if (session is not null)
            foreach (var (rel, full) in ScriptDeclarations.Files(session.Project.RootPath))
            {
                string text;
                try { text = File.ReadAllText(full); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { text = $"// Cannot read {rel}: {ex.Message}"; }
                _files.Add(new OpenFile { Relative = rel, Text = text, Saved = text });
            }
        RefreshList();
        if (_files.Count > 0) Open(_files[0]); else ShowGenerated();
        _ = CheckAsync();
    }

    /// <summary>Shows the generated C# of the open block script (call when the workspace becomes visible).</summary>
    public void RefreshGenerated()
    {
        if (_current is null) ShowGenerated();
    }

    private void RefreshList()
    {
        var items = _files.Select(f => (f.Dirty ? "● " : "") + f.Relative).Append(GeneratedEntry).ToList();
        var selected = _current is null ? GeneratedEntry : (_current.Dirty ? "● " : "") + _current.Relative;
        _fileList.ItemsSource = items;
        _fileList.SelectedItem = selected;
    }

    private void Open(OpenFile f)
    {
        if (_current == f) return;
        _current = f;
        _loading = true;
        _editor.IsReadOnly = false;
        _editor.Text = f.Text;
        _editor.ScrollToHome();
        _loading = false;
        _squiggles.Refresh();
        RefreshList();
        UpdateState();
    }

    private void ShowGenerated()
    {
        _current = null;
        _loading = true;
        _editor.IsReadOnly = true;
        _editor.Text = "// Read-only: C# generated from the block script open in the Visual Scripts workspace.\n" +
                       "// Blocks are the source of truth; edit them there.\n\n" + (GeneratedCode?.Invoke() ?? "");
        _loading = false;
        _squiggles.Refresh();
        UpdateState();
    }

    // ================================================================================================ compile / save

    /// <summary>Compiles the in-memory texts (unsaved edits included) in the background and shows the diagnostics.</summary>
    private async Task CheckAsync()
    {
        if (_session is null) { _issues = []; ShowIssues(); return; }
        var version = ++_compileVersion;
        var sources = _files.Select(f => (f.Relative, f.Text)).ToList();
        var result = await Task.Run(() => ScriptCompiler.CompileSources(sources));
        if (version != _compileVersion) return; // a newer check started
        _issues = result.Issues;
        ShowIssues();
    }

    private void ShowIssues()
    {
        _problemList.ItemsSource = _issues.Count == 0
            ? new List<string> { _files.Count == 0 ? "No C# scripts yet. Press New Script." : "No compiler errors." }
            : _issues.Select(i => $"{(i.Severity == IssueSeverity.Error ? "✖" : "⚠")} {i.File} ({ScriptCompiler.ParseLocation(i.JsonPath).Line}): {i.Message}").ToList();
        _squiggles.Refresh();
        UpdateState();
    }

    private void GoTo(ValidationIssue issue)
    {
        if (_files.FirstOrDefault(f => f.Relative == issue.File) is not { } f) return;
        Open(f);
        var (line, col) = ScriptCompiler.ParseLocation(issue.JsonPath);
        if (line <= 0 || line > _editor.Document.LineCount) return;
        var docLine = _editor.Document.GetLineByNumber(line);
        _editor.CaretOffset = Math.Min(docLine.Offset + Math.Max(col - 1, 0), docLine.EndOffset);
        _editor.ScrollToLine(line);
        _editor.TextArea.Focus();
    }

    /// <summary>Saves changed scripts; with <paramref name="apply"/>, also compiles and reloads them into the editor.</summary>
    public void SaveAll(bool apply)
    {
        if (_session is null) return;
        foreach (var f in _files.Where(f => f.Dirty))
        {
            try
            {
                SafeFile.WriteAllText(_session.Project.FullPath(f.Relative), f.Text, _session.Project.BackupPath);
                f.Saved = f.Text;
                Log.Info("code", $"Saved {f.Relative}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log.Error("code", $"Could not save {f.Relative}: {ex.Message}");
            }
        }
        _session.Project.RefreshScriptDeclarations();
        RefreshList();
        if (apply) Apply();
        UpdateState();
    }

    /// <summary>Compiles the saved scripts and, for a trusted project, reloads them into the editor.</summary>
    public void Apply()
    {
        if (_session is null) return;
        var root = _session.Project.RootPath;
        var compilation = ScriptCompiler.Compile(root);
        _issues = compilation.Issues;
        ShowIssues();
        if (!compilation.HasScripts) { ScriptHost.Unload(); ScriptsReloaded?.Invoke(); return; }
        if (!compilation.Success)
        {
            Log.Error("code", $"The scripts have {compilation.Issues.Count(i => i.Severity == IssueSeverity.Error)} compiler error(s); the previous version stays loaded. See the compiler messages under the code.");
            return;
        }
        if (!ScriptTrust.IsTrusted(root))
        {
            Log.Warn("code", "Scripts compile, but this project is not trusted, so they are not loaded. Use 'Trust this project' above the code to run them.");
            return;
        }
        if (ScriptHost.Current?.SourceHash == compilation.SourceHash) { Log.Info("code", "Scripts are up to date."); return; }
        var issues = new IssueList();
        if (ScriptHost.Load(compilation, issues))
        {
            foreach (var i in issues.Items) Log.Write(i.Severity == IssueSeverity.Error ? LogLevel.Error : LogLevel.Warning, "code", i.ToString());
            Log.Info("code", $"Scripts applied: {ScriptHost.Current!.Components.Count} component(s), {ScriptHost.Current.Blocks.Count} C# block(s).");
            ScriptsReloaded?.Invoke();
        }
    }

    private async Task NewScriptAsync()
    {
        if (_session is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var kind = await MainWindow.Dialogs.Ask(owner, "New C# script",
            "Component: a behaviour you add to objects (with properties shown in the inspector).\nBlocks: C# methods that appear as blocks in the Visual Scripts palette.",
            "Component", "Blocks", "Cancel");
        if (kind is null or "Cancel") return;
        var name = (await MainWindow.Dialogs.Prompt(owner, "New C# script", "Class name", kind == "Component" ? "Spinner" : "MyBlocks"))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var cls = new string(name.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (cls.Length == 0 || char.IsDigit(cls[0])) cls = "Script" + cls;
        var rel = $"{ScriptDeclarations.Folder}/{cls}.cs";
        if (_files.Any(f => string.Equals(f.Relative, rel, StringComparison.OrdinalIgnoreCase)) || File.Exists(_session.Project.FullPath(rel)))
        {
            await MainWindow.Dialogs.Ask(owner, "New C# script", $"{rel} already exists.", "OK");
            return;
        }
        var text = kind == "Component" ? ComponentTemplate(cls) : BlocksTemplate(cls);
        var f = new OpenFile { Relative = rel, Text = text, Saved = "" };
        _files.Add(f);
        _files.Sort((a, b) => string.CompareOrdinal(a.Relative, b.Relative));
        Open(f);
        SaveAll(apply: false);
        _ = CheckAsync();
    }

    private static string ComponentTemplate(string cls) => $$"""
        // A component: add it to objects in the inspector (Add Component ▸ Scripts) or in a scene file as { "type": "{{cls}}" }.
        // Properties marked [Property] are saved in the scene and shown in the inspector.

        [ComponentInfo("{{cls}}", Category = "Scripts", Description = "Describe what {{cls}} does.")]
        public class {{cls}} : Component
        {
            [Property("Degrees per second.")]
            public float Speed { get; set; } = 90;

            public override void OnStart()
            {
                Log.Info("script", $"{GameObject!.Name} started");
            }

            public override void OnUpdate(float deltaTime)
            {
                var t = GameObject!.Transform!;
                t.Rotation += new Vector3(0, 0, Speed * deltaTime);
            }
        }

        """;

    private static string BlocksTemplate(string cls) => $$"""
        // Public static methods marked [Block] appear in the Visual Scripts palette under "C# Blocks".
        // Name the inputs in the label with {braces}. A first parameter 'GameObject self' receives the object running the script.

        public static class {{cls}}
        {
            [Block("distance to {other}", Description = "Distance from this object to another one.")]
            public static float DistanceTo(GameObject self, GameObject other)
            {
                if (self.Transform is null || other?.Transform is null) return 0;
                return Vector3.Distance(self.Transform.Position, other.Transform.Position);
            }

            [Block("say {text} in the console")]
            public static void Say(GameObject self, string text) => Log.Info("script", $"{self.Name} says: {text}");
        }

        """;

    // ================================================================================================ trust

    private async Task AskTrustAsync()
    {
        if (_session is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var answer = await MainWindow.Dialogs.Ask(owner, "Trust this project?",
            $"'{_session.Project.Name}' has C# scripts.\n\n{ScriptTrust.Explanation}\n\nTrust and run its scripts?", "Trust", "Cancel");
        if (answer != "Trust") return;
        ScriptTrust.Trust(_session.Project.RootPath);
        Log.Info("code", $"'{_session.Project.Name}' is trusted; its C# scripts will run.");
        Apply();
        UpdateState();
    }

    private void UpdateState()
    {
        bool trusted = _session is not null && ScriptTrust.IsTrusted(_session.Project.RootPath);
        _trustBanner.IsVisible = _session is not null && !trusted && _files.Count > 0;
        _trustText.Text = "This project's C# scripts are not trusted, so they don't run in the editor or Play. They still compile and show errors here.";
        _save.IsEnabled = IsDirty;
        _apply.IsEnabled = _session is not null && _files.Count > 0;
        int errors = _issues.Count(i => i.Severity == IssueSeverity.Error);
        _status.Text = _session is null ? "" :
            $"{_files.Count} script(s) · {errors} error(s) · {(ScriptHost.Current is { } c ? $"loaded: {c.Components.Count} component(s), {c.Blocks.Count} block(s)" : "not loaded")}{(IsDirty ? " · unsaved" : "")}";
        StateChanged?.Invoke();
    }

    // ================================================================================================ highlighting

    private static IHighlightingDefinition? DarkCSharp()
    {
        var def = HighlightingManager.Instance.GetDefinition("C#");
        if (def is null) return null;
        var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Comment"] = "#6A9955", ["String"] = "#CE9178", ["Char"] = "#CE9178", ["Preprocessor"] = "#9B9B9B",
            ["NumberLiteral"] = "#B5CEA8", ["MethodCall"] = "#DCDCAA", ["Punctuation"] = "#D4D4D4",
            ["ValueTypeKeywords"] = "#4EC9B0", ["ReferenceTypeKeywords"] = "#4EC9B0", ["TypeKeywords"] = "#4EC9B0",
            ["ThisOrBaseReference"] = "#569CD6", ["NullOrValueKeywords"] = "#569CD6", ["TrueFalse"] = "#569CD6",
            ["Keywords"] = "#C586C0", ["GotoKeywords"] = "#C586C0", ["ContextKeywords"] = "#569CD6", ["ExceptionKeywords"] = "#C586C0",
            ["CheckedKeyword"] = "#569CD6", ["UnsafeKeywords"] = "#569CD6", ["OperatorKeywords"] = "#569CD6", ["ParameterModifiers"] = "#569CD6",
            ["Modifiers"] = "#569CD6", ["Visibility"] = "#569CD6", ["NamespaceKeywords"] = "#569CD6", ["GetSetAddRemove"] = "#569CD6",
            ["SemanticKeywords"] = "#C586C0",
        };
        foreach (var c in def.NamedHighlightingColors)
        {
            try
            {
                var hex = c.Name is { } n && colors.TryGetValue(n, out var h) ? h : "#9CDCFE";
                c.Foreground = new SimpleHighlightingBrush(Color.Parse(hex));
            }
            catch (InvalidOperationException) { /* frozen definition: keep its colors */ }
        }
        return def;
    }

    /// <summary>Wavy underlines for compiler errors (red) and warnings (yellow) in the open file.</summary>
    private sealed class DiagnosticRenderer(CodeWorkspace owner) : IBackgroundRenderer
    {
        private static readonly IPen ErrorPen = new Pen(Tokens.Error, 1.2);
        private static readonly IPen WarningPen = new Pen(Tokens.Warning, 1.2);

        public KnownLayer Layer => KnownLayer.Selection;

        public void Refresh() => owner._editor.TextArea.TextView.InvalidateLayer(Layer);

        public void Draw(TextView textView, DrawingContext ctx)
        {
            if (owner._current is not { } file || !textView.VisualLinesValid) return;
            var doc = owner._editor.Document;
            foreach (var issue in owner._issues)
            {
                if (issue.File != file.Relative) continue;
                var (line, col) = ScriptCompiler.ParseLocation(issue.JsonPath);
                if (line <= 0 || line > doc.LineCount) continue;
                var dl = doc.GetLineByNumber(line);
                int start = Math.Min(dl.Offset + Math.Max(col - 1, 0), dl.EndOffset);
                int end = start;
                while (end < dl.EndOffset && (char.IsLetterOrDigit(doc.GetCharAt(end)) || doc.GetCharAt(end) == '_')) end++;
                if (end == start) end = Math.Min(start + 1, dl.EndOffset);
                if (end == start && start > dl.Offset) start--;
                var segment = new TextSegment { StartOffset = start, EndOffset = Math.Max(end, start + 1) };
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    DrawWave(ctx, issue.Severity == IssueSeverity.Error ? ErrorPen : WarningPen, r.BottomLeft, r.Right);
            }
        }

        private static void DrawWave(DrawingContext ctx, IPen pen, Point start, double right)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(start.X, start.Y - 1), false);
                bool up = true;
                for (double x = start.X + 2; x <= Math.Max(right, start.X + 4); x += 2, up = !up)
                    c.LineTo(new Point(x, start.Y + (up ? -3 : -1)));
                c.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, g);
        }
    }
}
