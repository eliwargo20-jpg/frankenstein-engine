using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.Copying;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;
using AvCanvas = Avalonia.Controls.Canvas;
using Color = Avalonia.Media.Color;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// The Visual Scripts workspace: script picker, block palette with search, the block canvas, variables and custom blocks,
/// per-script undo/redo, live validation with problems mapped onto blocks, and saving to VisualScripts/*.blocks.json.
/// Programs are made only with blocks; the <see cref="BlockScriptDocument"/> is the program.
/// </summary>
public sealed partial class BlockWorkspace : UserControl
{
    private sealed class OpenScript
    {
        public required BlockScriptDocument Doc;
        public UndoStack<string> Undo = new() { Capacity = 300 };
        /// <summary>The program differs from the saved file.</summary>
        public bool Changed;
        public string Saved = "";
        /// <summary>The name in the saved file, or null when there is no file yet. The file is renamed when a script with another name is saved.</summary>
        public string? SavedName;
        public bool Dirty => Changed;
        /// <summary>Blocks the game pauses at (kept with the blocks while they are moved; not saved in the file).</summary>
        public readonly HashSet<BlockNode> Breakpoints = new(ReferenceEqualityComparer.Instance);
        /// <summary>Where the breakpoints were in each undo snapshot, so undo and redo put them back on the same blocks.</summary>
        public readonly Dictionary<string, string[]> BreakpointsAt = new();
    }

    private readonly List<OpenScript> _scripts = new();
    private OpenScript? _current;
    private EditorSession? _session;
    private string? _before;
    private bool _suppressCombo;
    private List<(ValidationIssue Issue, BlockNode? Node)> _problems = new();

    private readonly ComboBox _scriptBox = new() { MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { Watermark = "Search blocks…", Margin = new Thickness(8, 8, 8, 4) };
    private readonly BlockPalette _palette = new();
    private readonly ScrollViewer _paletteScroll;
    private readonly TextBlock _help = new() { TextWrapping = TextWrapping.Wrap, Foreground = Tokens.Muted, FontSize = 11, Margin = new Thickness(8, 4), MinHeight = 46 };
    private readonly ListBox _problemList = new() { MaxHeight = 110, FontSize = 12 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted, Margin = new Thickness(10, 0) };
    private readonly TextBox _fieldEditor = new() { IsVisible = false, FontSize = 12, Padding = new Thickness(4, 1), MinHeight = 0, MinWidth = 40 };
    private readonly AvCanvas _overlay = new();
    private LInput? _editing;
    private readonly Button _attach, _save, _removeDamage, _delete;
    private readonly DockPanel _paletteDock;
    private readonly Panel _canvasHost;

    public BlockCanvas Canvas { get; } = new();

    /// <summary>Raised when dirty state, the open script or its content changes.</summary>
    public event Action? StateChanged;
    /// <summary>Raised after scripts were written to disk (the asset database was refreshed).</summary>
    public event Action? Saved;

    private readonly Dictionary<string, Button> _categoryButtons = new();
    private readonly HashSet<string> _drafted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows or hides the advanced block categories in the palette.</summary>
    public void SetAdvanced(bool advanced)
    {
        _palette.ShowAdvanced = advanced;
        foreach (var (category, button) in _categoryButtons) button.IsVisible = advanced || !BlockPalette.AdvancedCategories.Contains(category);
    }

    /// <summary>Autosaves unsaved scripts as drafts, and removes the drafts of scripts that no longer have unsaved changes.</summary>
    public void SaveDrafts(DraftStore drafts)
    {
        foreach (var s in _scripts) Draft(s.Doc.RelativePath!, s.Changed ? s.Doc.Serialize() : null);

        void Draft(string path, string? text)
        {
            if (text is not null) { drafts.Save(path, text); _drafted.Add(path); }
            else if (_drafted.Remove(path)) drafts.Clear(path);
        }
        // Scripts that were deleted or got another file.
        foreach (var gone in _drafted.Where(d => !_scripts.Any(s => string.Equals(s.Doc.RelativePath, d, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _drafted.Remove(gone);
            drafts.Clear(gone);
        }
    }

    /// <summary>Ending of drafts that older versions wrote for scripts edited as text.</summary>
    private const string CodeDraft = ".code";

    /// <summary>Puts a recovered draft back as an unsaved, undoable edit. Returns false if it cannot be read.</summary>
    public bool RestoreDraft(Draft draft)
    {
        if (draft.RelativePath.EndsWith(CodeDraft, StringComparison.OrdinalIgnoreCase))
        {
            // Scripts are no longer edited as text. Text that still reads as a program comes back as blocks; text with a
            // mistake in it can't, so the caller leaves the draft file where it is.
            var of = _scripts.FirstOrDefault(s => string.Equals(s.Doc.RelativePath + CodeDraft, draft.RelativePath, StringComparison.OrdinalIgnoreCase));
            if (of is null || BlockCode.Parse(draft.Text, of.Doc) is not { HasErrors: false, Document: { } parsed }) return false;
            parsed.RelativePath = of.Doc.RelativePath;
            of.Undo.Push(new UndoStep<string>("Recover autosave", of.Doc.Serialize(), parsed.Serialize(), null), null);
            of.Doc = parsed;
            of.Changed = true;
            _drafted.Add(of.Doc.RelativePath!);
            Open(of);
            return true;
        }
        var doc = BlockScriptDocument.Deserialize(draft.Text, new IssueList());
        if (doc is null) return false;
        doc.RelativePath = draft.RelativePath;
        var script = _scripts.FirstOrDefault(s => string.Equals(s.Doc.RelativePath, draft.RelativePath, StringComparison.OrdinalIgnoreCase));
        if (script is null) _scripts.Add(script = new OpenScript { Doc = doc });
        else
        {
            script.Undo.Push(new UndoStep<string>("Recover autosave", script.Doc.Serialize(), doc.Serialize(), null), null);
            script.Doc = doc;
        }
        script.Changed = true;
        _drafted.Add(draft.RelativePath);
        Open(script);
        return true;
    }

    public BlockWorkspace()
    {
        // ---------- toolbar
        var newBtn = _new = ToolButton("New Script", "Create a new block script in VisualScripts/");
        newBtn.Click += async (_, _) => await NewScriptAsync();
        var rename = ToolButton("Rename", "Gives the open script and its file another name. Objects that use it keep working.");
        rename.Click += async (_, _) => await RenameAsync();
        _delete = ToolButton("Delete…", "Deletes the open script. File > Restore a Backup brings it back.");
        _delete.Click += async (_, _) => await DeleteAsync();
        _attach = ToolButton("Attach to Selection", "Adds a VisualScript component running this script to the objects selected in the hierarchy");
        _attach.Click += (_, _) => AttachToSelected();
        _save = ToolButton("Save Scripts", "Save all changed block scripts (Ctrl+S saves the scene and scripts)");
        _save.Click += (_, _) => SaveAll();
        var comment = ToolButton("Add Comment", "Add a note to the canvas");
        comment.Click += async (_, _) => await AddCommentAsync(null, Canvas.FreeSpot());
        var cleanUp = ToolButton("Clean Up", "Line the scripts up in a column");
        cleanUp.Click += (_, _) => CleanUp();
        _removeDamage = ToolButton("Remove Damaged Parts", "Takes everything away that could not be read from this script's file. You can undo this.");
        _removeDamage.IsVisible = false;
        _removeDamage.Click += (_, _) => RemoveDamage();
        var resetView = ToolButton("100%", "Reset zoom and scroll");
        resetView.Click += (_, _) => Canvas.ResetView();
        _scriptBox.SelectionChanged += (_, _) =>
        {
            if (_suppressCombo) return;
            if (_scriptBox.SelectedIndex >= 0 && _scriptBox.SelectedIndex < _scripts.Count) Open(_scripts[_scriptBox.SelectedIndex]);
        };
        var toolbar = new WrapPanel // wraps on narrow windows, so no button is ever cut off
        {
            Margin = new Thickness(8, 6, 2, 2),
            Children = { new TextBlock { Text = "Script", VerticalAlignment = VerticalAlignment.Center, Foreground = Tokens.Muted }, _scriptBox, newBtn, rename, _delete, _attach, _save, comment, cleanUp, resetView, _removeDamage, _status },
        };
        foreach (var c in toolbar.Children) c.Margin = new Thickness(0, 0, 6, 4);

        // ---------- palette
        var makeVar = _makeVariable = ToolButton("Make a Variable", "Create a variable (per object, per scene, or shared by the whole game)");
        makeVar.Click += async (_, _) => await MakeVariableAsync(BlockType.None);
        var makeList = ToolButton("Make a List", "Create a list: a variable that holds many values, such as an inventory or high scores");
        makeList.Click += async (_, _) => await MakeVariableAsync(BlockType.List);
        var makeDict = ToolButton("Make a Dictionary", "Create a dictionary: values found by a name, such as how many of each item the player has");
        makeDict.Click += async (_, _) => await MakeVariableAsync(BlockType.Dictionary);
        var makeBlock = ToolButton("Make a Block", "Create a custom block with parameters and an optional result");
        makeBlock.Click += async (_, _) => await MakeBlockAsync();
        foreach (var b in new[] { makeVar, makeList, makeDict, makeBlock }) b.Margin = new Thickness(0, 0, 6, 4);
        var categories = new WrapPanel { Margin = new Thickness(6, 0, 6, 4) };
        foreach (var c in BlockCategories.Order)
        {
            var b = new Button
            {
                Content = c,
                FontSize = 11,
                Padding = new Thickness(6, 2),
                Margin = new Thickness(2),
                Background = Tokens.Background,
                BorderBrush = new SolidColorBrush(BlockLayout.ColorOf(c)),
                BorderThickness = new Thickness(1.5),
                Foreground = Tokens.Text,
            };
            b.Click += (_, _) => { _search.Text = ""; _paletteScroll!.Offset = new Vector(0, OffsetFor(c)); };
            _categoryButtons[c] = b;
            categories.Children.Add(b);
        }
        _paletteScroll = new ScrollViewer { Content = _palette, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        _search.TextChanged += (_, _) => _palette.SetFilter(_search.Text ?? "");
        _palette.HelpChanged += h => _help.Text = h ?? "Drag blocks onto the canvas. Drop blocks back here to delete them. Right-click blocks for more.";
        _palette.DragStarted += (template, e) => Canvas.StartPaletteDrag(template, e);
        _palette.ShowToggled += name => { if (FindVariable(name) is { } v) ToggleShown(v); };
        _palette.VariableMenuRequested += ShowVariableMenu;
        _help.Text = "Drag blocks onto the canvas. Drop blocks back here to delete them. Right-click blocks for more.";
        var paletteDock = _paletteDock = new DockPanel { Width = 290, Background = Tokens.BackgroundAlt };
        var top = new StackPanel
        {
            Children =
            {
                _search,
                new WrapPanel { Margin = new Thickness(8, 0, 2, 0), Children = { makeVar, makeList, makeDict, makeBlock } }, // wraps in a narrow palette
                categories,
            },
        };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_help, Dock.Bottom);
        paletteDock.Children.Add(top);
        paletteDock.Children.Add(_help);
        paletteDock.Children.Add(_paletteScroll);

        // ---------- canvas + overlay + problems
        _overlay.Children.Add(_fieldEditor);
        _fieldEditor.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitField(); e.Handled = true; }
            else if (e.Key == Key.Escape) { CancelField(); e.Handled = true; }
        };
        _fieldEditor.LostFocus += (_, _) => CommitField();
        var canvasHost = _canvasHost = new Panel { Children = { Canvas, _overlay } };
        _problemList.SelectionChanged += (_, _) =>
        {
            if (_problemList.SelectedIndex is not (>= 0 and var i)) return;
            if (i < _problems.Count && _problems[i].Node is { } n) Canvas.Reveal(n);
        };
        var problemsHeader = new TextBlock { Text = "Problems in this script", Foreground = Tokens.Muted, FontSize = 11, Margin = new Thickness(8, 4, 8, 2) };
        var problemsPanel = new DockPanel { Background = Tokens.Background };
        DockPanel.SetDock(problemsHeader, Dock.Top);
        problemsPanel.Children.Add(problemsHeader);
        problemsPanel.Children.Add(_problemList);
        var center = new DockPanel();
        DockPanel.SetDock(problemsPanel, Dock.Bottom);
        center.Children.Add(problemsPanel);
        center.Children.Add(canvasHost);

        var body = new DockPanel();
        DockPanel.SetDock(paletteDock, Dock.Left);
        body.Children.Add(paletteDock);
        body.Children.Add(center);
        var root = new DockPanel { Background = Tokens.Background };
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);
        root.Children.Add(body);
        Content = root;

        // ---------- canvas wiring
        Canvas.BeforeChange = () => _before ??= _current?.Doc.Serialize();
        Canvas.AfterChange = Changed;
        Canvas.EditFieldRequested += BeginFieldEdit;
        Canvas.ChoiceRequested += ShowChoices;
        Canvas.SuggestionsRequested += ShowSuggestions;
        Canvas.ContextRequested += ShowContextMenu;
        Canvas.SelectionChanged += l => _help.Text = l?.Definition?.Description is { Length: > 0 } d ? d : _help.Text;
        Canvas.IsBreakpoint = n => _current?.Breakpoints.Contains(n) == true;
        UpdateState();
    }

    // ================================================================================================ debugger

    /// <summary>Raised when a breakpoint is added or removed.</summary>
    public event Action? BreakpointsChanged;

    private Debugger.BlockDebugState? _debugState;

    /// <summary>True when the block can have a breakpoint: a statement in a script or custom block (not a hat or a value).</summary>
    public static bool CanBreak(LNode? l) => l?.Node is not null && l.IsStatement && l.ContainingList is not null;

    /// <summary>Adds or removes the breakpoint on a block.</summary>
    public void ToggleBreakpoint(LNode? l)
    {
        if (_current is null || !CanBreak(l)) return;
        var n = l!.Node!;
        if (!_current.Breakpoints.Remove(n)) _current.Breakpoints.Add(n);
        _current.BreakpointsAt.Clear(); // older undo snapshots don't know this change: undo then keeps them by place
        Log.Info("debug", _current.Breakpoints.Contains(n) ? "Breakpoint added: the game will pause right before this block runs." : "Breakpoint removed.");
        Canvas.InvalidateVisual();
        BreakpointsChanged?.Invoke();
    }

    /// <summary>Adds or removes the breakpoint on the selected block (F9).</summary>
    public void ToggleBreakpointOnSelected() => ToggleBreakpoint(Canvas.Selected);

    public void ClearBreakpoints()
    {
        foreach (var s in _scripts) { s.Breakpoints.Clear(); s.BreakpointsAt.Clear(); }
        Canvas.InvalidateVisual();
        BreakpointsChanged?.Invoke();
    }

    /// <summary>Every breakpoint, as the game finds it: script id and block path (paths of the saved scripts).</summary>
    public IReadOnlyList<BlockLocation> Breakpoints()
    {
        var list = new List<BlockLocation>();
        foreach (var s in _scripts)
        {
            if (s.Breakpoints.Count == 0) continue;
            s.Doc.AssignPaths();
            var alive = s.Doc.AllNodes().Where(s.Breakpoints.Contains).ToList();
            s.Breakpoints.IntersectWith(alive); // forget deleted blocks
            list.AddRange(alive.Select(n => new BlockLocation(s.Doc.Id, n.Path)));
        }
        return list;
    }

    /// <summary>Shows what the running game reports (null: no game) on the open script.</summary>
    public void ShowDebugState(Debugger.BlockDebugState? state)
    {
        _debugState = state;
        if (_current is null || state is null) { Canvas.DebugOverlay = null; return; }
        var id = _current.Doc.Id;
        var paused = state.Paused is { } p && p.Script == id ? p.Path : null;
        var errors = new Dictionary<string, string>();
        foreach (var e in state.Errors.Where(e => e.Script == id)) errors[e.Path] = e.Message;
        Canvas.DebugOverlay = new BlockDebugOverlay(state.RunningPaths(id).ToHashSet(), paused, errors);
    }

    /// <summary>Opens a script and selects the block at a path. Returns false when either is missing.</summary>
    public bool RevealBlock(string scriptId, string path)
    {
        if (!OpenScriptById(scriptId)) return false;
        // Errors can point inside a block ("...body[0].inputs.x"): use the nearest block.
        for (var p = path; !string.IsNullOrEmpty(p);)
        {
            if (Canvas.FindByPath(p) is { } n) { Canvas.Reveal(n); return true; }
            int cut = Math.Max(p.LastIndexOf('.'), p.LastIndexOf('['));
            p = cut > 0 ? p[..cut] : null;
        }
        return false;
    }

    /// <summary>The name of a script by id (the id itself when it isn't open).</summary>
    public string ScriptName(string id) => _scripts.FirstOrDefault(s => s.Doc.Id == id)?.Doc.Name ?? id;

    private static Button ToolButton(string text, string tip)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 3), FontSize = 12 };
        ToolTip.SetTip(b, tip);
        return b;
    }

    // ================================================================================================ session / files

    public bool IsDirty => _scripts.Any(s => s.Dirty);
    public BlockScriptDocument? Current => _current?.Doc;
    public bool CanUndo => _current?.Undo.CanUndo == true;
    public bool CanRedo => _current?.Undo.CanRedo == true;

    public void Attach(EditorSession? session)
    {
        _session = session;
        _scripts.Clear();
        _current = null;
        if (session is not null)
        {
            var issues = new IssueList();
            var lib = VisualScriptLibrary.Load(session.Project.RootPath, issues);
            foreach (var doc in lib.All.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                _scripts.Add(new OpenScript { Doc = doc, Saved = doc.Serialize(), SavedName = doc.Name });
            foreach (var i in issues.Items.Where(i => i.Severity == IssueSeverity.Error)) Log.Warn("blocks", i.ToString());
            foreach (var s in _scripts.Where(s => s.Doc.HasDamage))
                Log.Warn("blocks", $"Parts of the script '{s.Doc.Name}' are damaged and can't run. Saving keeps them in the file as they are. The Blocks page shows where they are.");
        }
        RefreshCombo();
        Open(_scripts.FirstOrDefault());
    }

    private void RefreshCombo()
    {
        _suppressCombo = true;
        _scriptBox.ItemsSource = _scripts.Select(s => (s.Dirty ? "● " : "") + s.Doc.Name + "   " + s.Doc.RelativePath).ToList();
        _scriptBox.SelectedIndex = _current is null ? -1 : _scripts.IndexOf(_current);
        _suppressCombo = false;
    }

    private void Open(OpenScript? script)
    {
        CancelField();
        _current = script;
        _before = null;
        Canvas.SetDocument(script?.Doc);
        _palette.SetDocument(script?.Doc);
        RefreshCombo();
        Revalidate();
        ShowDebugState(_debugState);
        UpdateState();
    }

    public IEnumerable<string> ScriptIds => _scripts.Select(s => s.Doc.Id);
    public string StatusText => _status.Text ?? "";

    /// <summary>Opens a script by id. Returns false if there is none.</summary>
    public bool OpenScriptById(string id)
    {
        var s = _scripts.FirstOrDefault(s => s.Doc.Id == id);
        if (s is null) return false;
        Open(s);
        return true;
    }

    /// <summary>Opens the script used by an object's first VisualScript component, if any.</summary>
    public void ShowScriptOf(GameObject? obj)
    {
        var id = obj?.GetComponents<VisualScript>().FirstOrDefault()?.Script.Id;
        if (id is null) return;
        var s = _scripts.FirstOrDefault(s => s.Doc.Id == id);
        if (s is not null && s != _current) Open(s);
    }

    /// <summary>Saves every changed script. Returns false if any write failed.</summary>
    public bool SaveAll()
    {
        if (_session is null) return true;
        CommitField();
        bool ok = true, wrote = false;
        foreach (var s in _scripts.Where(s => s.Changed))
        {
            if (Write(s)) wrote = true;
            else ok = false;
        }
        if (wrote)
        {
            _session.Project.Assets.Refresh(new IssueList(), createMissingMeta: false);
            Saved?.Invoke();
        }
        RefreshCombo();
        UpdateState();
        return ok;
    }

    private bool Write(OpenScript s)
    {
        try
        {
            var project = _session!.Project;
            if (s.SavedName is { } was && was != s.Doc.Name)
            {
                var to = FreePath(s.Doc.Name, s.Doc.RelativePath);
                if (!string.Equals(to, s.Doc.RelativePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(project.FullPath(s.Doc.RelativePath!))) File.Move(project.FullPath(s.Doc.RelativePath!), project.FullPath(to));
                    Log.Info("blocks", $"Renamed {s.Doc.RelativePath} to {to}");
                    s.Doc.RelativePath = to;
                }
            }
            var text = s.Doc.Serialize();
            SafeFile.WriteAllText(project.FullPath(s.Doc.RelativePath!), text, project.BackupPath);
            s.Saved = text;
            s.SavedName = s.Doc.Name;
            s.Changed = false;
            Log.Info("blocks", $"Saved {s.Doc.RelativePath}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Log.Error("blocks", $"Could not save {s.Doc.RelativePath}: {ex.Message}. The script stays open with its changes.");
            return false;
        }
    }

    /// <summary>A file for a script with this name that no other script has. <paramref name="current"/> is the file it has now, which it may keep.</summary>
    private string FreePath(string name, string? current = null)
    {
        var stem = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        if (stem.Length == 0) stem = "Script";
        if (stem.Length > 60) stem = stem[..60];
        var folder = current is not null && Path.GetDirectoryName(current)?.Replace('\\', '/') is { Length: > 0 } f ? f : BlockScriptDocument.Folder;
        for (int n = 1; ; n++)
        {
            var path = $"{folder}/{stem}{(n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture))}{BlockScriptDocument.FileExtension}";
            if (string.Equals(path, current, StringComparison.OrdinalIgnoreCase)) return path;
            if (!_scripts.Any(s => string.Equals(s.Doc.RelativePath, path, StringComparison.OrdinalIgnoreCase)) && !File.Exists(_session!.Project.FullPath(path))) return path;
        }
    }

    /// <summary>Reads the files again after some were added, renamed, changed or removed elsewhere. Scripts with unsaved changes stay as they are.</summary>
    public void Refresh()
    {
        if (_session is null) return;
        var files = VisualScriptLibrary.Load(_session.Project.RootPath, new IssueList()).All.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var current = _current;
        bool changed = _scripts.RemoveAll(s => !s.Changed && !files.ContainsKey(s.Doc.Id)) > 0, reopen = false;
        foreach (var s in _scripts)
        {
            if (!files.Remove(s.Doc.Id, out var file)) continue;
            if (s.Doc.RelativePath != file.RelativePath) { s.Doc.RelativePath = file.RelativePath; changed = true; }
            if (s.Changed || file.Serialize() is var text && text == s.Saved) continue;
            s.Doc = file;
            s.Saved = text;
            s.SavedName = file.Name;
            s.Undo = new() { Capacity = 300 };
            s.Breakpoints.Clear();
            s.BreakpointsAt.Clear();
            changed = true;
            reopen |= s == current;
        }
        foreach (var file in files.Values) { _scripts.Add(new OpenScript { Doc = file, Saved = file.Serialize(), SavedName = file.Name }); changed = true; }
        if (!changed) return;
        _scripts.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Doc.Name, b.Doc.Name));
        if (reopen || current is null || !_scripts.Contains(current)) Open(current is not null && _scripts.Contains(current) ? current : _scripts.FirstOrDefault());
        else { RefreshCombo(); UpdateState(); }
    }

    /// <summary>Asks before a script is deleted. Without it nothing is deleted.</summary>
    public Func<BlockScriptDocument, Task<bool>>? AskDelete;

    /// <summary>What runs a script, in plain words: objects of the open scene as they are now, and the other files of the project.</summary>
    public IReadOnlyList<string> UsersOf(BlockScriptDocument script)
    {
        if (_session is null) return [];
        var scene = _session.Project.FindScene(_session.Scene.Id)?.RelativePath;
        var here = _session.Scene.Objects.Where(o => o.GetComponents<VisualScript>().Any(v => v.Script.Id == script.Id)).Select(o => $"'{o.Name}' in this scene");
        var elsewhere = AssetFiles.FindUsages(_session.Project, script.Id).Where(u => u.File != scene && u.File != script.RelativePath)
            .Select(u => AssetFiles.SplitName(Path.GetFileName(u.File)).Name is var file && u.Objects.Count > 0 ? $"{string.Join(", ", u.Objects.Take(4).Select(o => $"'{o}'"))}{(u.Objects.Count > 4 ? ", …" : "")} in {file}" : file);
        return [.. here, .. elsewhere];
    }

    /// <summary>Deletes the open script after asking. Its file, with the latest changes, moves to the project's trash.</summary>
    public async Task DeleteAsync()
    {
        CommitField();
        if (_session is not { } session || _current is not { } script || AskDelete is not { } ask || !await ask(script.Doc) || _session != session || !_scripts.Contains(script)) return;
        if (script.Changed && !Write(script)) return;
        try
        {
            var path = session.Project.FullPath(script.Doc.RelativePath!);
            if (File.Exists(path)) AssetFiles.MoveToTrash(session.Project, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("blocks", $"Could not delete {script.Doc.RelativePath}: {ex.Message}");
            return;
        }
        int at = _scripts.IndexOf(script);
        _scripts.RemoveAt(at);
        session.Project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Log.Info("blocks", $"Deleted the script '{script.Doc.Name}'. File > Restore a Backup brings it back.");
        if (_current == script) Open(_scripts.Count == 0 ? null : _scripts[Math.Min(at, _scripts.Count - 1)]);
        else RefreshCombo();
        if (script.Breakpoints.Count > 0) BreakpointsChanged?.Invoke();
        Saved?.Invoke();
        UpdateState();
    }

    public void DiscardChanges()
    {
        foreach (var s in _scripts.Where(s => s.Dirty).ToList())
        {
            var doc = BlockScriptDocument.Deserialize(s.Saved, new IssueList());
            if (doc is null) continue;
            doc.RelativePath = s.Doc.RelativePath;
            s.Doc = doc;
            s.Changed = false;
        }
        Open(_current);
    }

    private async Task NewScriptAsync()
    {
        if (_session is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = await MainWindow.Dialogs.Prompt(owner, "New block script", "Script name", "Player Controls");
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var doc = Create(name, new BlockNode("events.whenGameStarts"));
        Log.Info("blocks", $"Created block script '{name}' ({doc.RelativePath}, id '{doc.Id}'). Select an object and press 'Attach to Selection' to run it.");
    }

    /// <summary>Makes a new script file with one event and opens it.</summary>
    private BlockScriptDocument Create(string name, BlockNode hat)
    {
        var rel = FreePath(name);
        var id = string.Join('-', name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray())).Where(w => w.Length > 0));
        if (id.Length == 0) id = "script";
        var baseId = id;
        for (int n = 2; _scripts.Any(s => s.Doc.Id == id) || _session!.Project.Assets.Assets.Any(a => a.Id == id); n++) id = $"{baseId}-{n}";

        var doc = new BlockScriptDocument { Id = id, Name = name, RelativePath = rel };
        doc.Scripts.Add(new BlockStack { Event = hat, Position = new System.Numerics.Vector2(40, 40) });
        var script = new OpenScript { Doc = doc, Changed = true };
        _scripts.Add(script);
        Open(script);
        SaveAll();
        return doc;
    }

    /// <summary>
    /// Opens the blocks that run when something happens to an object, such as a click. An object without a script gets one, and a
    /// script without this event gets the event. Both can be undone.
    /// </summary>
    public void ShowEventOf(GameObject obj, string hat)
    {
        if (_session is null) return;
        BlockNode Hat() => new(hat) { Inputs = { ["element"] = new BlockArg(BlockValue.EmptyText) } }; // empty = the object itself
        if (obj.GetComponents<VisualScript>().Select(v => _scripts.FirstOrDefault(s => s.Doc.Id == v.Script.Id)).FirstOrDefault(s => s is not null) is not { } script)
        {
            var doc = Create(obj.Name, Hat());
            _session.Execute($"Attach script {doc.Name}", () => obj.AddComponent(new VisualScript { Script = new AssetRef(doc.Id) }), structural: true);
            Log.Info("blocks", $"'{obj.Name}' now runs the new block script '{doc.Name}'. Save the scene to keep it.");
            return;
        }
        if (script != _current) Open(script);
        bool Fits(BlockNode? e) => e?.Block == hat && (!e.Inputs.TryGetValue("element", out var a) || a.Literal is { } v && (v.AsText().Length == 0 || v.AsText() == obj.Name || v.AsText() == obj.Id));
        if (script.Doc.Scripts.Any(s => Fits(s.Event))) return;
        // Below the other blocks, so it covers none of them.
        var spot = Canvas.Stacks.Any() ? new Avalonia.Point(40, Canvas.Stacks.Max(s => s.Bounds.Bottom) + 60) : Canvas.FreeSpot();
        Edit("Add event", () => script.Doc.Scripts.Add(new BlockStack { Event = Hat(), Position = new System.Numerics.Vector2((float)spot.X, (float)spot.Y) }));
    }

    private async Task RenameAsync()
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = (await MainWindow.Dialogs.Prompt(owner, "Rename script", "Script name", _current.Doc.Name))?.Trim();
        if (string.IsNullOrEmpty(name) || name == _current.Doc.Name) return;
        Edit("Rename script", () => _current.Doc.Name = name);
    }

    private void AttachToSelected()
    {
        if (_session is not { Selection: { Count: > 0 } selection } || _current is null)
        {
            Log.Warn("blocks", "Select an object in the hierarchy (Scene workspace) first, then press 'Attach to Selection'.");
            return;
        }
        if (_current.Dirty) SaveAll();
        var id = _current.Doc.Id;
        string Names(IReadOnlyList<GameObject> objects) => objects.Count == 1 ? $"'{objects[0].Name}'" : $"{objects.Count} objects";
        var missing = selection.Where(o => o.GetComponents<VisualScript>().All(v => v.Script.Id != id)).ToList();
        if (missing.Count == 0)
        {
            Log.Info("blocks", $"{Names(selection)} already {(selection.Count == 1 ? "runs" : "run")} '{_current.Doc.Name}'.");
            return;
        }
        _session.Execute($"Attach script {_current.Doc.Name}", () =>
        {
            foreach (var o in missing) o.AddComponent(new VisualScript { Script = new AssetRef(id) });
        }, structural: true);
        Log.Info("blocks", $"{Names(missing)} now {(missing.Count == 1 ? "runs" : "run")} block script '{_current.Doc.Name}'. Save the scene to keep it.");
    }

    // ================================================================================================ editing

    /// <summary>True when the open script's file has parts that could not be read. Saving keeps them.</summary>
    public bool HasDamage => _current?.Doc.HasDamage == true;

    /// <summary>Takes the parts away that could not be read. Can be undone.</summary>
    public void RemoveDamage()
    {
        if (HasDamage) Edit("Remove damaged parts", () => _current!.Doc.RemoveDamage());
    }

    /// <summary>Runs an edit of the open document with undo support.</summary>
    private void Edit(string description, Action edit)
    {
        if (_current is null) return;
        _before ??= _current.Doc.Serialize();
        edit();
        Changed(description);
    }

    private void Changed(string description)
    {
        if (_current is null) { _before = null; return; }
        var after = _current.Doc.Serialize();
        if (_before is not null && _before != after)
        {
            if (_current.Breakpoints.Count > 0)
            {
                // Block paths are still those of the last check, i.e. of the document before this change.
                if (_current.BreakpointsAt.Count > 2 * _current.Undo.Capacity) _current.BreakpointsAt.Clear();
                _current.BreakpointsAt[_before] = _current.Breakpoints.Select(n => n.Path).ToArray();
                _current.Doc.AssignPaths();
                _current.BreakpointsAt[after] = _current.Breakpoints.Select(n => n.Path).ToArray();
            }
            _current.Undo.Push(new UndoStep<string>(description, _before, after, null), null);
            _current.Changed = after != _current.Saved;
            RefreshCombo();
        }
        _before = null;
        Canvas.Relayout();
        _palette.SetDocument(_current.Doc);
        Revalidate();
        UpdateState();
    }

    public void Undo()
    {
        Restore(_current?.Undo.Undo(), before: true);
    }

    public void Redo()
    {
        Restore(_current?.Undo.Redo(), before: false);
    }

    private void Restore(UndoStep<string>? step, bool before)
    {
        if (step is null || _current is null) return;
        var doc = BlockScriptDocument.Deserialize(before ? step.Before : step.After, new IssueList());
        if (doc is null) return;
        doc.RelativePath = _current.Doc.RelativePath;
        // Undo makes new blocks from the saved text: put breakpoints back on the same blocks.
        var text = before ? step.Before : step.After;
        _current.Doc.AssignPaths();
        var breakPaths = (_current.BreakpointsAt.TryGetValue(text, out var known) ? known : _current.Breakpoints.Select(n => n.Path)).ToHashSet();
        _current.Breakpoints.Clear();
        if (breakPaths.Count > 0)
        {
            doc.AssignPaths();
            foreach (var n in doc.AllNodes()) if (breakPaths.Contains(n.Path)) _current.Breakpoints.Add(n);
        }
        _current.Doc = doc;
        _current.Changed = doc.Serialize() != _current.Saved;
        Canvas.SetDocument(doc);
        _palette.SetDocument(doc);
        RefreshCombo();
        Revalidate();
        UpdateState();
        Log.Info("blocks", $"{(before ? "Undo" : "Redo")} {step.Description}");
    }

    public void DeleteSelected() => Canvas.DeleteSelected();
    public void DuplicateSelected() => Canvas.DuplicateSelected();

    public bool HasSelection => Canvas.Selected is not null;

    /// <summary>What copying or pasting did, in words for the status bar.</summary>
    public event Action<string>? Notice;

    /// <summary>Runs a copy or paste of the context menu. The window sets it, to run them one after another and report errors.</summary>
    public Action<Func<Task>> RunCopying { get; set; } = work => _ = work();

    public async Task CopyAsync(bool cut)
    {
        if (cut && Canvas.SelectionHasDamage) { Notice?.Invoke(SystemClipboard.CutWouldLose); return; }
        if (_current is not { } script || Canvas.Selected is not { } selected || Canvas.CopyText() is not { } text) return;
        if (!await SystemClipboard.WriteAsync(this, text)) { Notice?.Invoke(SystemClipboard.Busy); return; } // and nothing is cut
        if (cut && _current == script && Canvas.Selected == selected) Canvas.CutSelected();
        Notice?.Invoke($"{(cut ? "Cut" : "Copied")} the blocks. Ctrl+V pastes them, also in another script.");
    }

    /// <summary>Pastes copied blocks into the open script, at a place of the canvas or where the mouse is.</summary>
    public async Task PasteAsync(Point? place = null)
    {
        if (_current is not { } script) return;
        var text = await SystemClipboard.ReadAsync(this);
        if (_current != script || Canvas.IsDragging) return;
        if (BlockClip.Read(text) is not { } clip) { Notice?.Invoke(SystemClipboard.WhyNot(text, ClipKind.Blocks)); return; }
        if (clip.WhyNot(script.Doc) is { } full) { Notice?.Invoke(full); return; }
        var added = Canvas.Paste(clip, place);
        Notice?.Invoke($"Pasted the blocks.{(added.Count > 0 ? $" Also added what they use: {string.Join(", ", added)}." : "")}");
    }

    private void Revalidate()
    {
        _problems = new();
        var map = new Dictionary<BlockNode, string>();
        if (_current is not null)
        {
            var doc = _current.Doc;
            doc.AssignPaths();
            var byPath = doc.AllNodes().Where(n => n.Path.Length > 0).GroupBy(n => n.Path).ToDictionary(g => g.Key, g => g.First());
            var issues = BlockCompiler.Compile(doc, new IssueList()).Issues;
            if (doc.HasDamage)
            {
                // Only reading the file says what is wrong with it. The text is that of the blocks as they are now, so the places are right.
                var read = new IssueList();
                BlockScriptDocument.Deserialize(doc.Serialize(), read);
                issues = [.. read.Items, .. issues.Where(i => i.Code != VisualScriptIssueCodes.DamagedBlock)];
            }
            foreach (var issue in issues)
            {
                var node = NodeFor(issue.JsonPath, byPath);
                _problems.Add((issue, node));
                if (node is not null && issue.Severity == IssueSeverity.Error) map.TryAdd(node, issue.Message);
            }
        }
        Canvas.SetErrors(map);
        _problemList.ItemsSource = _problems.Count == 0
            ? new List<string> { "No problems found." }
            : _problems.Select(p => $"{(p.Issue.Severity == IssueSeverity.Error ? "✖" : "⚠")} {p.Issue.Code}  {p.Issue.Message}{(p.Issue.Hint is { } h ? "  — " + h : "")}").ToList();
    }

    private static BlockNode? NodeFor(string? path, Dictionary<string, BlockNode> byPath)
    {
        // The deepest block whose path is a prefix of the issue path ("scripts[0].body[2].inputs.x" -> block "scripts[0].body[2]").
        for (var p = path; !string.IsNullOrEmpty(p);)
        {
            if (byPath.TryGetValue(p, out var n)) return n;
            int cut = Math.Max(p.LastIndexOf('.'), p.LastIndexOf('['));
            p = cut > 0 ? p[..cut] : null;
        }
        return null;
    }

    private void UpdateState()
    {
        bool has = _current is not null;
        _delete.IsEnabled = has;
        _attach.IsEnabled = has && _session?.Selected is not null;
        _save.IsEnabled = IsDirty;
        _removeDamage.IsVisible = HasDamage;
        int errors = _problems.Count(p => p.Issue.Severity == IssueSeverity.Error);
        int warnings = _problems.Count - errors;
        _status.Text = !has ? (_session is null ? "" : "No block scripts yet: press New Script.")
            : $"{Count(_current!.Doc.AllNodes().Count(), "block")} · {Count(errors, "error")} · {Count(warnings, "warning")}{(HasDamage ? " · damaged parts are kept in the file" : "")}{(_current.Dirty ? " · unsaved" : "")}";
        StateChanged?.Invoke();
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    public void RefreshSelectionState() => UpdateState();

    /// <summary>Rebuilds palette and validation after the block catalog changed (C# blocks reloaded).</summary>
    public void RefreshBlocks()
    {
        _palette.Rebuild();
        Canvas.Relayout();
        Revalidate();
        UpdateState();
    }

    // ================================================================================================ fields

    private void BeginFieldEdit(LInput field, Rect rect)
    {
        CancelField();
        _editing = field;
        _fieldEditor.Text = field.Text;
        _fieldEditor.Width = Math.Max(rect.Width + 30, 60);
        _fieldEditor.Height = Math.Max(rect.Height, 22);
        AvCanvas.SetLeft(_fieldEditor, rect.X);
        AvCanvas.SetTop(_fieldEditor, rect.Y);
        _fieldEditor.IsVisible = true;
        Dispatcher.UIThread.Post(() => { _fieldEditor.Focus(); _fieldEditor.SelectAll(); });
    }

    private void CommitField()
    {
        if (_editing is not { } field) return;
        _editing = null;
        _fieldEditor.IsVisible = false;
        var text = _fieldEditor.Text ?? "";
        if (text != field.Text) Canvas.SetField(field, text);
        Canvas.Focus();
    }

    private void CancelField()
    {
        _editing = null;
        _fieldEditor.IsVisible = false;
    }

    /// <summary>What the project has for a kind of field: the words to show and the text to put into the block.</summary>
    public Func<BlockSuggestion, IReadOnlyList<(string Label, string Value)>>? Suggestions { get; set; }

    /// <summary>The menu of a field that names something in the project. Any other text can be typed too.</summary>
    public MenuFlyout? SuggestionMenu(LInput field, Rect rect)
    {
        if (field.Definition is not { } input || Suggestions?.Invoke(input.Suggest) is not { Count: > 0 } found) return null;
        var menu = new MenuFlyout();
        foreach (var (label, value) in found)
        {
            var item = new MenuItem { Header = label, FontWeight = value == field.Text ? FontWeight.SemiBold : FontWeight.Normal };
            item.Click += (_, _) => { if (value != field.Text) Canvas.SetField(field, value); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var type = new MenuItem { Header = "Type It…" };
        type.Click += (_, _) => BeginFieldEdit(field, rect);
        menu.Items.Add(type);
        return menu;
    }

    private void ShowSuggestions(LInput field, Rect rect)
    {
        if (SuggestionMenu(field, rect) is { } menu) menu.ShowAt(Canvas, true);
        else BeginFieldEdit(field, rect);
    }

    private void ShowChoices(LInput field, IReadOnlyList<string> options, Point screen)
    {
        var list = new ListBox { ItemsSource = options, MaxHeight = 320, MinWidth = 160, FontSize = 12 };
        var flyout = new Flyout { Content = list, Placement = PlacementMode.Pointer };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is string s) { flyout.Hide(); Canvas.SetField(field, s); }
        };
        if (field.IsVariable && options.Count == 0)
        {
            Log.Info("blocks", field.Container switch
            {
                BlockType.List => "This script has no lists yet: press 'Make a List' in the palette.",
                BlockType.Dictionary => "This script has no dictionaries yet: press 'Make a Dictionary' in the palette.",
                _ => "This script has no variables yet: press 'Make a Variable' in the palette.",
            });
            return;
        }
        flyout.ShowAt(Canvas, true);
    }

    // ================================================================================================ context menu

    private void ShowContextMenu(LNode? node, LStack? stack, Point world, Point screen)
    {
        if (_current is null) return;
        var menu = new MenuFlyout();
        void Add(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        if (node is not null)
        {
            bool isHeader = stack?.Header == node;
            Add("Cut  (Ctrl+X)", () => RunCopying(() => CopyAsync(cut: true)));
            Add("Copy  (Ctrl+C)", () => RunCopying(() => CopyAsync(cut: false)));
            Add("Duplicate  (Ctrl+D)", Canvas.DuplicateSelected);
            Add(isHeader ? "Delete script  (Del)" : "Delete block  (Del)", Canvas.DeleteSelected);
            if (node.Node is { } n)
                Add(string.IsNullOrEmpty(n.Comment) ? "Add comment…" : "Edit comment…", () => _ = EditBlockCommentAsync(n));
            if (CanBreak(node))
                Add(_current.Breakpoints.Contains(node.Node!) ? "Remove breakpoint  (F9)" : "Pause here when the game runs (breakpoint)  (F9)", () => ToggleBreakpoint(node));
            if (isHeader && stack is not null)
            {
                bool collapsed = stack.Script?.Collapsed == true || stack.Function?.Collapsed == true;
                Add(collapsed ? "Expand" : "Collapse", () => Edit(collapsed ? "Expand script" : "Collapse script", () =>
                {
                    if (stack.Script is { } s) s.Collapsed = !collapsed;
                    if (stack.Function is { } f) f.Collapsed = !collapsed;
                }));
                if (stack.Function is { } fn)
                {
                    Add("Edit custom block…", () => _ = EditBlockAsync(fn));
                    Add(fn.Instant ? "Run with screen refresh" : "Run without screen refresh (instant)",
                        () => Edit("Toggle instant", () => fn.Instant = !fn.Instant));
                }
            }
            if (node.Node?.Inputs.Values.Select(a => a.Literal).OfType<BlockValue>().Select(l => FindVariable(l.AsText())).FirstOrDefault(v => v is not null) is { } used
                && VariableTools.Uses(_current.Doc, used.Name).Any(u => u.Node == node.Node))
                foreach (var item in VariableMenuItems(used)) menu.Items.Add(item);
            if (node.Definition?.Description is { Length: > 0 } d) Add("Help: " + (d.Length > 60 ? d[..60] + "…" : d), () => _help.Text = d);
        }
        else
        {
            Add("Paste here", () => RunCopying(() => PasteAsync(world)));
            Add("Add comment here…", () => _ = AddCommentAsync(null, world));
            Add("Clean up blocks", CleanUp);
            Add("Reset zoom", Canvas.ResetView);
            if (_scripts.Any(s => s.Breakpoints.Count > 0)) Add("Remove all breakpoints", ClearBreakpoints);
        }
        menu.ShowAt(Canvas, true);
    }

    private async Task EditBlockCommentAsync(BlockNode node)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var text = await MainWindow.Dialogs.Prompt(owner, "Block comment", "Comment (empty removes it)", node.Comment ?? "");
        if (text is null) return;
        Edit("Edit comment", () => node.Comment = string.IsNullOrWhiteSpace(text) ? null : text.Trim());
    }

    private async Task AddCommentAsync(BlockNode? _, Point at)
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var text = await MainWindow.Dialogs.Prompt(owner, "Comment", "Note text", "");
        if (string.IsNullOrWhiteSpace(text)) return;
        Edit("Add comment", () => _current.Doc.Comments.Add(new BlockComment { Text = text.Trim(), Position = new System.Numerics.Vector2((float)at.X, (float)at.Y) }));
    }

    private void CleanUp()
    {
        if (_current is null) return;
        Edit("Clean up", () =>
        {
            double y = 40;
            foreach (var s in Canvas.Stacks.ToList())
            {
                var p = new System.Numerics.Vector2(40, (float)(y + (s.Header?.Shape == BlockShape.Hat ? BlockLayout.HatBump : 0)));
                if (s.Script is { } script) script.Position = p;
                if (s.Function is { } f) f.Position = p;
                y += s.Bounds.Height + 50;
            }
        });
    }

    // ================================================================================================ variables & custom blocks

    private async Task MakeVariableAsync(BlockType kind)
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var what = kind switch { BlockType.List => "list", BlockType.Dictionary => "dictionary", _ => "variable" };
        var What = char.ToUpperInvariant(what[0]) + what[1..];
        var title = $"New {what}";
        var name = (await MainWindow.Dialogs.Prompt(owner, title, $"{What} name", kind switch { BlockType.List => "items", BlockType.Dictionary => "inventory", _ => "score" }))?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        if (_current.Doc.Variables.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            await MainWindow.Dialogs.Ask(owner, title, $"A variable, list or dictionary named '{name}' already exists in this script.", "OK");
            return;
        }
        var scope = await MainWindow.Dialogs.Ask(owner, $"{What} scope",
            $"Who shares '{name}'?\n\nThis object: each object running the script has its own copy.\nScene: shared by every script in the scene (reset when the scene starts).\nGame: shared by the whole game, and kept when it goes to another scene.",
            "This object", "Scene", "Game", "Cancel");
        if (scope is null or "Cancel") return;
        var start = BlockValue.Number(0);
        if (kind == BlockType.List)
        {
            var items = await MainWindow.Dialogs.Prompt(owner, title, "First items, with commas between them (optional)", "");
            if (items is null) return;
            start = BlockValue.List(new BlockList(items.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Parse)));
        }
        else if (kind == BlockType.Dictionary)
        {
            var items = await MainWindow.Dialogs.Prompt(owner, title, "First keys and values, like  sword: 1, coins: 50  (optional)", "");
            if (items is null) return;
            var dict = new BlockDictionary();
            foreach (var entry in items.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = entry.IndexOf(':');
                var key = (colon < 0 ? entry : entry[..colon]).Trim();
                if (key.Length > 0) dict.Set(key, colon < 0 ? BlockValue.Number(0) : Parse(entry[(colon + 1)..].Trim()));
            }
            start = BlockValue.Dictionary(dict);
        }
        var v = new BlockVariable
        {
            Name = name,
            Scope = scope switch { "Scene" => VariableScope.Scene, "Game" => VariableScope.Global, _ => VariableScope.Object },
            Default = start,
        };
        Edit($"Make {what} {name}", () => _current.Doc.Variables.Add(v));
        _search.Text = "";
        _paletteScroll.Offset = new Vector(0, _palette.OffsetOf(kind switch
        {
            BlockType.List => BlockCategories.Lists,
            BlockType.Dictionary => BlockCategories.Dictionaries,
            _ => BlockCategories.Variables,
        }));

        static BlockValue Parse(string s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? BlockValue.Number(n) : BlockValue.Text(s);
    }

    private async Task MakeBlockAsync()
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var fn = new BlockFunction { Name = "my block" };
        if (!await EditFunctionDialogAsync(owner, fn, isNew: true)) return;
        var at = Canvas.FreeSpot();
        fn.Position = new System.Numerics.Vector2((float)at.X, (float)at.Y + (float)BlockLayout.HatBump);
        Edit($"Make block {fn.Name}", () => _current.Doc.Functions.Add(fn));
        _search.Text = "";
        _paletteScroll.Offset = new Vector(0, _palette.OffsetOf(BlockCategories.Functions));
    }

    private async Task EditBlockAsync(BlockFunction fn)
    {
        if (_current is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var copy = new BlockFunction { Name = fn.Name, Returns = fn.Returns, Instant = fn.Instant };
        copy.Parameters.AddRange(fn.Parameters);
        var oldName = fn.Name;
        if (!await EditFunctionDialogAsync(owner, copy, isNew: false)) return;
        Edit($"Edit block {copy.Name}", () =>
        {
            fn.Name = copy.Name;
            fn.Returns = copy.Returns;
            fn.Parameters.Clear();
            fn.Parameters.AddRange(copy.Parameters);
            if (!string.Equals(oldName, copy.Name, StringComparison.Ordinal))
                foreach (var n in _current.Doc.AllNodes().Where(n => string.Equals(n.Function, oldName, StringComparison.OrdinalIgnoreCase))) n.Function = copy.Name;
        });
    }

    /// <summary>Asks for a custom block's name, parameters ("speed:number, name:text") and result type.</summary>
    private async Task<bool> EditFunctionDialogAsync(Window owner, BlockFunction fn, bool isNew)
    {
        var name = (await MainWindow.Dialogs.Prompt(owner, isNew ? "Make a block" : "Edit block", "Block name (the words shown on the block)", fn.Name))?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        if (_current!.Doc.Functions.Any(f => f != fn && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) && (isNew || !string.Equals(f.Name, fn.Name, StringComparison.OrdinalIgnoreCase))))
        {
            await MainWindow.Dialogs.Ask(owner, "Make a block", $"A custom block named '{name}' already exists.", "OK");
            return false;
        }
        var current = string.Join(", ", fn.Parameters.Select(p => $"{p.Name}:{p.Type.ToString().ToLowerInvariant()}"));
        var paramText = await MainWindow.Dialogs.Prompt(owner, "Parameters",
            "Inputs, comma separated, each 'name:type' (type = number, text, boolean or any). Leave empty for none.", current);
        if (paramText is null) return false;
        var parameters = new List<BlockParameter>();
        foreach (var part in paramText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bits = part.Split(':', 2, StringSplitOptions.TrimEntries);
            var type = bits.Length < 2 ? BlockType.Any : bits[1].ToLowerInvariant() switch
            {
                "number" or "num" => BlockType.Number,
                "text" or "string" => BlockType.Text,
                "boolean" or "bool" => BlockType.Boolean,
                _ => BlockType.Any,
            };
            if (bits[0].Length > 0 && !parameters.Any(p => string.Equals(p.Name, bits[0], StringComparison.OrdinalIgnoreCase)))
                parameters.Add(new BlockParameter(bits[0], type));
        }
        var result = await MainWindow.Dialogs.Ask(owner, "Result", $"Does '{name}' report a value (like a reporter block)?", "No result", "Number", "Text", "Boolean");
        if (result is null) return false;
        fn.Name = name;
        fn.Parameters.Clear();
        fn.Parameters.AddRange(parameters);
        fn.Returns = result switch { "Number" => BlockType.Number, "Text" => BlockType.Text, "Boolean" => BlockType.Boolean, _ => BlockType.None };
        return true;
    }
}
