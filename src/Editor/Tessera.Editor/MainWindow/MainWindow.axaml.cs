using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.CodeEditor;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.VisualScriptEditor;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Runtime.BuildSystem;
using Tessera.SceneManagement;
using Tessera.Validation;
using Color = Avalonia.Media.Color;

namespace Tessera.Editor.MainWindow;

public partial class MainWindow : Window
{
    private readonly EditorSettings _settings = EditorSettings.Load();
    private readonly PlayController _play = new();
    private readonly DispatcherTimer _autosave = new();
    private EditorSession? _session;
    private readonly BlockWorkspace _blocks = new();
    private readonly CodeWorkspace _code = new();
    private bool _closingConfirmed;

    public MainWindow() : this(null) { }

    public MainWindow(string? startupProject)
    {
        InitializeComponent();
        WelcomeVersion.Text = $"Version {EngineInfo.Version}  ·  project format {EngineInfo.FormatVersion}";
        SetupToolbar();
        SetupMenus();
        SetupWorkspaces();
        SetupPlayMode();
        ApplyLayout();

        Hierarchy.RenameRequested += _ => Inspector.FocusName();
        Bottom.ValidateRequested += ValidateProject;
        Bottom.AssetsChanged += () => { Viewport.ReloadTextures(); Viewport3D.ReloadAssets(); Palette.Reload(); Inspector.Rebuild(); };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        _autosave.Interval = TimeSpan.FromSeconds(Math.Max(10, _settings.AutosaveSeconds));
        _autosave.Tick += (_, _) => _session?.AutosaveIfDirty();
        _autosave.Start();

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error("editor", $"Unexpected error: {e.Exception.Message}");
            _session?.AutosaveIfDirty();
            e.Handled = true; // keep the editor alive; unsaved work is also in the autosave
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { try { _session?.AutosaveIfDirty(); } catch { /* best effort */ } };

        RefreshRecent();
        UpdateState();
        Log.Info("editor", $"Tessera Editor {EngineInfo.Version} ready.");
        if (startupProject is not null) Opened += async (_, _) => await OpenProjectAsync(startupProject);
    }

    // ================================================================================================ setup

    private void SetupToolbar()
    {
        BtnSave.Content = Icons.Make(Icons.Save);
        BtnUndo.Content = Icons.Make(Icons.Undo);
        BtnRedo.Content = Icons.Make(Icons.Redo);
        BtnPlay.Content = Icons.Make(Icons.Play);
        BtnPause.Content = Icons.Make(Icons.Pause);
        BtnStop.Content = Icons.Make(Icons.Stop);
        BtnRestart.Content = Icons.Make(Icons.Restart);
        BtnValidate.Content = Icons.Make(Icons.Validate);
        BtnPlay.Foreground = new SolidColorBrush(Color.Parse("#6BD88A"));

        BtnSave.Click += (_, _) => Save();
        BtnUndo.Click += (_, _) => UndoActive();
        BtnRedo.Click += (_, _) => RedoActive();
        BtnPlay.Click += (_, _) => Play();
        BtnPause.Click += (_, _) => _play.TogglePause();
        BtnStop.Click += async (_, _) => await _play.StopAsync();
        BtnRestart.Click += async (_, _) => await RestartAsync();
        BtnValidate.Click += (_, _) => ValidateProject();
        BtnBuild.Click += async (_, _) => await BuildAsync();

        Btn2D.Click += (_, _) => SetDimension(SceneDimension.TwoD);
        Btn3D.Click += (_, _) => SetDimension(SceneDimension.ThreeD);
        BtnBlocks.Click += (_, _) => Workspaces.SelectedItem = TabBlocks;
        BtnCode.Click += (_, _) => Workspaces.SelectedItem = TabCode;
        Workspaces.SelectionChanged += (_, _) =>
        {
            BtnBlocks.IsChecked = Workspaces.SelectedItem == TabBlocks;
            BtnCode.IsChecked = Workspaces.SelectedItem == TabCode;
            if (Workspaces.SelectedItem == TabCode) _code.RefreshGenerated();
            if (Workspaces.SelectedItem == TabBlocks) _blocks.ShowScriptOf(_session?.Selected);
            UpdateState();
        };
    }

    private void SetupMenus()
    {
        MenuNew.Click += async (_, _) => await NewProjectAsync();
        MenuOpen.Click += async (_, _) => await BrowseOpenProjectAsync();
        MenuSave.Click += (_, _) => Save();
        MenuNewScene.Click += async (_, _) => await NewSceneAsync();
        MenuOpenScene.SubmenuOpened += (_, _) => FillSceneMenu();
        MenuOpenScene.Items.Add(new MenuItem { Header = "(no project)" });
        MenuShowFolder.Click += (_, _) => { if (_session is not null) OpenFolder(_session.Project.RootPath); };
        MenuClose.Click += async (_, _) => await CloseProjectAsync();
        MenuExit.Click += (_, _) => Close();

        MenuUndo.Click += (_, _) => UndoActive();
        MenuRedo.Click += (_, _) => RedoActive();
        MenuDuplicate.Click += (_, _) => { if (_session?.Selected is { } s) _session.Duplicate(s); };
        MenuDelete.Click += (_, _) => { if (_session?.Selected is { } s) _session.Delete(s); };
        MenuRename.Click += (_, _) => Inspector.FocusName();
        MenuCreateEmpty.Click += (_, _) => _session?.CreateObject("GameObject", _session.Selected?.ParentId);
        MenuCreateSprite.Click += (_, _) => _session?.CreateObject("Sprite", _session.Selected?.ParentId, o => o.AddComponent(new SpriteRenderer()));
        // The same templates as the hierarchy "+" menu; new objects become siblings of the selection.
        foreach (var template in Tessera.Editor.Hierarchy.ObjectTemplates.All)
        {
            if (template.SeparatorBefore) MenuCreate.Items.Add(new Separator());
            var item = new MenuItem { Header = template.Label };
            item.Click += (_, _) => { if (_session is not null) template.Create(_session, _session.Selected?.ParentId); };
            MenuCreate.Items.Add(item);
        }

        MenuToggleLeft.Click += (_, _) => { _settings.ShowLeftPanel = !_settings.ShowLeftPanel; ApplyLayout(); };
        MenuToggleRight.Click += (_, _) => { _settings.ShowRightPanel = !_settings.ShowRightPanel; ApplyLayout(); };
        MenuToggleBottom.Click += (_, _) => { _settings.ShowBottomPanel = !_settings.ShowBottomPanel; ApplyLayout(); };
        MenuFrame.Click += (_, _) => { if (Viewport3D.IsVisible) Viewport3D.FrameSelection(); else Viewport.FrameSelection(); };
        MenuResetView.Click += (_, _) => { if (Viewport3D.IsVisible) Viewport3D.ResetView(); else Viewport.ResetView(); };
        MenuResetLayout.Click += (_, _) =>
        {
            _settings.LeftPanelWidth = 260; _settings.RightPanelWidth = 320; _settings.BottomPanelHeight = 200;
            _settings.ShowLeftPanel = _settings.ShowRightPanel = _settings.ShowBottomPanel = true;
            ApplyLayout();
        };

        Viewport.ShowAllColliders = MenuShowColliders.IsChecked = _settings.ShowAllColliders;
        MenuShowColliders.Click += (_, _) =>
        {
            // The scene view draws every collider, and Play starts the game with its physics overlay (--debug-physics).
            _settings.ShowAllColliders = !_settings.ShowAllColliders;
            Viewport.ShowAllColliders = MenuShowColliders.IsChecked = _settings.ShowAllColliders;
            _settings.Save();
        };

        MenuInputMap.Click += async (_, _) =>
        {
            if (_session is null) return;
            if (await Dialogs.InputMapEditor(this, _session.Project))
                Log.Info("editor", $"Saved {Tessera.Input.InputMap.FileRelativePath}. A running game picks it up the next time it starts.");
        };
        MenuSettings.Click += async (_, _) =>
        {
            if (_session is null) return;
            if (await Dialogs.ProjectSettings(this, _session.Project)) { Log.Info("editor", "Project settings saved."); Viewport.InvalidateVisual(); UpdateState(); }
        };
        MenuValidate.Click += (_, _) => ValidateProject();
        MenuImport.Click += async (_, _) => await Bottom.ImportAsync();

        MenuPlay.Click += (_, _) => Play();
        MenuPause.Click += (_, _) => _play.TogglePause();
        MenuStop.Click += async (_, _) => await _play.StopAsync();
        MenuRestart.Click += async (_, _) => await RestartAsync();
        MenuBuild.Click += async (_, _) => await BuildAsync();
        MenuOpenBuilds.Click += (_, _) => { if (_session is not null) OpenFolder(Path.Combine(_session.Project.RootPath, "Builds")); };

        MenuDocs.Click += (_, _) =>
        {
            var docs = FindDocsFolder();
            if (docs is not null) OpenFolder(docs); else Log.Warn("editor", "Documentation folder not found next to the editor.");
        };
        MenuAbout.Click += async (_, _) => await Dialogs.Ask(this, "About Tessera",
            $"Tessera Engine {EngineInfo.Version}\nProject format version {EngineInfo.FormatVersion}\n\nA 2D/3D game engine with Scratch-style block programming, C# scripting and an AI-friendly project format.", "OK");

        WelcomeNew.Click += async (_, _) => await NewProjectAsync();
        WelcomeOpen.Click += async (_, _) => await BrowseOpenProjectAsync();
    }

    private void SetupWorkspaces()
    {
        TabBlocks.Content = _blocks;
        TabCode.Content = _code;
        _code.GeneratedCode = _blocks.GeneratedCode;
        _code.StateChanged += UpdateState;
        _code.ScriptsReloaded += () =>
        {
            _session?.ReloadTypes();
            Inspector.Rebuild();
            _blocks.RefreshBlocks();
        };
        _blocks.StateChanged += UpdateState;
        _blocks.Saved += () => Inspector.Rebuild();
        TabAnimation.Content = PlannedWorkspace("Animation", "Phase 6", "Sprite-sheet and property animation with a timeline, keyframes and an Animator component.");
        TabUi.Content = PlannedWorkspace("UI", "Phase 6", "Layout editor for in-game UI: text, buttons, health and progress bars, stored in UI/*.ui.json.");
        TabMaterials.Content = PlannedWorkspace("Materials", "Phase 5", "Materials for 3D meshes (color, textures, lighting properties), stored in Materials/*.material.json.");
    }

    private static Control PlannedWorkspace(string title, string phase, string text) => new Border
    {
        Background = new SolidColorBrush(Color.Parse("#121419")),
        Child = new Border
        {
            Classes = { "card" },
            MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = $"Not available yet: scheduled for {phase} (see ROADMAP.md).", Foreground = new SolidColorBrush(Color.Parse("#E8C26A")) },
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                },
            },
        },
    };

    private void SetupPlayMode()
    {
        _play.Output += (line, error) => Bottom.AppendFromAnyThread("[game] " + line, error);
        _play.StateChanged += _ => Dispatcher.UIThread.Post(UpdateState);
        _play.Exited += code => Dispatcher.UIThread.Post(() =>
        {
            if (code == Runtime.GameLoop.ExitCodes.ValidationFailed)
            {
                Log.Error("play", "The game could not start because of project errors. See the Problems tab.");
                ValidateProject();
            }
            else Log.Info("play", $"Game exited (code {code}).");
        });
    }

    private void ApplyLayout()
    {
        var cols = MainColumns.ColumnDefinitions;
        cols[0].Width = _settings.ShowLeftPanel ? new GridLength(Math.Clamp(_settings.LeftPanelWidth, 160, 600)) : new GridLength(0);
        cols[1].Width = _settings.ShowLeftPanel ? new GridLength(4) : new GridLength(0);
        cols[4].Width = _settings.ShowRightPanel ? new GridLength(Math.Clamp(_settings.RightPanelWidth, 200, 700)) : new GridLength(0);
        cols[3].Width = _settings.ShowRightPanel ? new GridLength(4) : new GridLength(0);
        LeftPanel.IsVisible = LeftSplitter.IsVisible = _settings.ShowLeftPanel;
        RightPanel.IsVisible = RightSplitter.IsVisible = _settings.ShowRightPanel;
        var rows = EditorRoot.RowDefinitions;
        rows[2].Height = _settings.ShowBottomPanel ? new GridLength(Math.Clamp(_settings.BottomPanelHeight, 80, 700)) : new GridLength(0);
        rows[1].Height = _settings.ShowBottomPanel ? new GridLength(4) : new GridLength(0);
        BottomBorder.IsVisible = BottomSplitter.IsVisible = _settings.ShowBottomPanel;
        MenuToggleLeft.IsChecked = _settings.ShowLeftPanel;
        MenuToggleRight.IsChecked = _settings.ShowRightPanel;
        MenuToggleBottom.IsChecked = _settings.ShowBottomPanel;
        _settings.Save();
    }

    private void CaptureLayout()
    {
        var cols = MainColumns.ColumnDefinitions;
        if (_settings.ShowLeftPanel) _settings.LeftPanelWidth = cols[0].ActualWidth;
        if (_settings.ShowRightPanel) _settings.RightPanelWidth = cols[4].ActualWidth;
        if (_settings.ShowBottomPanel) _settings.BottomPanelHeight = EditorRoot.RowDefinitions[2].ActualHeight;
        _settings.Save();
    }

    // ================================================================================================ projects

    private async Task NewProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        var defaultLocation = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Tessera Projects");
        var project = await Dialogs.NewProject(this, defaultLocation);
        if (project is null) return;
        Log.Info("editor", $"Created project {project.Name} at {project.RootPath}");
        Scripting.ScriptTrust.Trust(project.RootPath); // you made it here, so its future C# scripts may run
        await OpenProjectAsync(project.ProjectFilePath, skipConfirm: true);
    }

    /// <summary>
    /// Compiles the project's C# scripts and loads them if the project is trusted. For an untrusted project with scripts,
    /// asks first; declining opens the project without running them (their components are kept as placeholders).
    /// </summary>
    private async Task LoadScriptsAsync(GameProject project)
    {
        Scripting.ScriptHost.Unload();
        var files = Scripting.ScriptDeclarations.Files(project.RootPath);
        if (files.Count == 0) return;
        if (!Scripting.ScriptTrust.IsTrusted(project.RootPath))
        {
            var answer = await Dialogs.Ask(this, "C# scripts in this project",
                $"'{project.Name}' contains {files.Count} C# script file(s) (Scripts/).\n\n{Scripting.ScriptTrust.Explanation}\n\n" +
                "Trust this project and run its scripts? If you don't, the project opens normally, but C# components and C# blocks do nothing until you trust it (Code workspace).",
                "Trust and Run Scripts", "Open Without Running Scripts");
            if (answer != "Trust and Run Scripts")
            {
                Log.Info("code", "Opened without running C# scripts. Trust the project in the Code workspace to run them.");
                return;
            }
            Scripting.ScriptTrust.Trust(project.RootPath);
        }
        var issues = new IssueList();
        var ok = Scripting.ScriptHost.CompileAndLoad(project.RootPath, trusted: true, issues);
        foreach (var i in issues.Items.Where(i => i.Severity != IssueSeverity.Info))
            Log.Write(i.Severity == IssueSeverity.Error ? LogLevel.Error : LogLevel.Warning, "code", i.ToString());
        if (!ok) Log.Error("code", "The C# scripts don't compile, so they are not loaded. Fix the errors in the Code workspace and press Save & Apply.");
    }

    private async Task BrowseOpenProjectAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Tessera project",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Tessera project") { Patterns = ["*" + EngineInfo.ProjectExtension] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenProjectAsync(path);
    }

    public async Task OpenProjectAsync(string path, bool skipConfirm = false)
    {
        if (!skipConfirm && !await ConfirmDiscardAsync()) return;
        await _play.StopAsync();
        var (project, issues) = ProjectLoader.Open(path, createMissingMeta: true);
        Bottom.ShowProblems(issues.Items, focus: issues.HasErrors);
        if (project is null)
        {
            await Dialogs.Ask(this, "Cannot open project", string.Join("\n", issues.Items.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.ToString())), "OK");
            return;
        }

        await LoadScriptsAsync(project);

        var sceneId = project.FindScene(project.Settings.StartupScene) is not null ? project.Settings.StartupScene : project.Scenes.FirstOrDefault()?.Id;
        Scene? scene = null;
        if (sceneId is not null)
        {
            var sceneIssues = new IssueList();
            scene = project.LoadScene(sceneId, sceneIssues);
            Bottom.ShowProblems(issues.Items.Concat(sceneIssues.Items).ToList(), focus: sceneIssues.HasErrors);
            if (sceneIssues.HasErrors)
                Log.Warn("editor", "The scene has validation errors. Invalid parts were skipped; saving will write only the valid data. See the Problems tab.");
        }
        if (scene is null)
        {
            scene = new Scene("Main");
            scene.CreateObject("Main Camera").AddComponent(new Camera());
            Log.Info("editor", "The project had no loadable scene; created a new 'Main' scene (unsaved).");
        }
        AttachSession(new EditorSession(project, scene));
        _settings.AddRecent(project.ProjectFilePath);
        RefreshRecent();
        Log.Info("editor", $"Opened project '{project.Name}' ({project.Scenes.Count} scene(s), {project.Assets.Assets.Count} asset(s)).");
        await OfferRecoveryAsync();
    }

    private async Task OfferRecoveryAsync()
    {
        if (_session?.Recovery.Find(_session.Scene.Id) is not { } candidate) return;
        var answer = await Dialogs.Ask(this, "Recover unsaved changes?",
            $"Tessera found unsaved changes to scene '{_session.Scene.Name}' from {candidate.SavedUtc.ToLocalTime():g} (the editor may have closed unexpectedly).\n\nRecover them? You can undo the recovery.",
            "Recover", "Discard");
        if (answer == "Recover")
        {
            var issues = new IssueList();
            var recovered = new Serialization.SceneSerializer().Deserialize(File.ReadAllText(candidate.AutosavePath), issues);
            if (recovered is not null) { _session.ReplaceScene(recovered, "Recover autosave"); Log.Info("editor", "Recovered unsaved changes. Save to keep them."); }
        }
        else if (answer == "Discard") _session.DiscardRecovery();
    }

    private void AttachSession(EditorSession? session)
    {
        if (_session is not null) _session.StateChanged -= UpdateState;
        _session = session;
        if (session is not null)
        {
            session.StateChanged += UpdateState;
            session.SelectionChanged += obj =>
            {
                _blocks.RefreshSelectionState();
                if (Workspaces.SelectedItem == TabBlocks) _blocks.ShowScriptOf(obj);
            };
        }
        _blocks.Attach(session);
        _code.Attach(session);
        Hierarchy.Attach(session);
        Inspector.Attach(session);
        Viewport.Attach(session);
        Viewport3D.Attach(session);
        Palette.Attach(session, Viewport);
        Bottom.Attach(session);
        Workspaces.SelectedItem = TabScene;
        UpdateState();
    }

    private async Task CloseProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        await _play.StopAsync();
        _session?.DiscardRecovery();
        AttachSession(null);
        RefreshRecent();
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancelled.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (_session is null || (!_session.IsDirty && !_blocks.IsDirty && !_code.IsDirty)) return true;
        var parts = new List<string>();
        if (_session.IsDirty) parts.Add($"scene '{_session.Scene.Name}'");
        if (_blocks.IsDirty) parts.Add("block scripts");
        if (_code.IsDirty) parts.Add("C# scripts");
        var what = string.Join(" and ", parts);
        var answer = await Dialogs.Ask(this, "Unsaved changes", $"Save changes to {what}?", "Save", "Don't Save", "Cancel");
        if (answer == "Save") { Save(); return !_session.IsDirty && !_blocks.IsDirty && !_code.IsDirty; }
        if (answer == "Don't Save") { _session.DiscardRecovery(); _blocks.DiscardChanges(); return true; }
        return false;
    }

    private void Save()
    {
        if (_session is null) return;
        _blocks.SaveAll();
        _code.SaveAll(apply: false);
        try { _session.Save(); SetStatus($"Saved {_session.Project.GetScenePath(_session.Scene)}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("editor", $"Save failed: {ex.Message}. Your changes are kept in the editor and the autosave.");
            _session.AutosaveIfDirty();
        }
    }

    private async Task NewSceneAsync()
    {
        if (_session is null || !await ConfirmDiscardAsync()) return;
        var name = await Dialogs.Prompt(this, "New Scene", "Scene name", "Level");
        if (string.IsNullOrWhiteSpace(name)) return;
        var scene = new Scene(name.Trim());
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        var project = _session.Project;
        AttachSession(new EditorSession(project, scene));
        Save();
    }

    private void FillSceneMenu()
    {
        MenuOpenScene.Items.Clear();
        if (_session is null) { MenuOpenScene.Items.Add(new MenuItem { Header = "(no project)", IsEnabled = false }); return; }
        foreach (var info in _session.Project.Scenes)
        {
            var mi = new MenuItem { Header = $"{info.Name}   {info.RelativePath}", IsEnabled = info.Id != _session.Scene.Id };
            mi.Click += async (_, _) =>
            {
                if (!await ConfirmDiscardAsync()) return;
                var issues = new IssueList();
                var scene = _session.Project.LoadScene(info.Id, issues);
                Bottom.ShowProblems(issues.Items, issues.HasErrors);
                if (scene is null) return;
                AttachSession(new EditorSession(_session.Project, scene));
                await OfferRecoveryAsync();
            };
            MenuOpenScene.Items.Add(mi);
        }
    }

    private void RefreshRecent()
    {
        RecentList.Children.Clear();
        MenuRecent.Items.Clear();
        var any = false;
        foreach (var p in _settings.RecentProjects)
        {
            var exists = File.Exists(p);
            var name = Path.GetFileNameWithoutExtension(p);
            var button = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                IsEnabled = exists,
                Padding = new Thickness(10, 6),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = name, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = exists ? Path.GetDirectoryName(p) : p + " (missing)", Classes = { "muted" }, FontSize = 11 },
                    },
                },
            };
            var path = p;
            button.Click += async (_, _) => await OpenProjectAsync(path);
            RecentList.Children.Add(button);
            var mi = new MenuItem { Header = $"{name}  ({Path.GetDirectoryName(p)})", IsEnabled = exists };
            mi.Click += async (_, _) => await OpenProjectAsync(path);
            MenuRecent.Items.Add(mi);
            any = true;
        }
        if (!any)
        {
            RecentList.Children.Add(new TextBlock { Text = "No recent projects.", Classes = { "muted" } });
            MenuRecent.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
        }
    }

    // ================================================================================================ commands

    private void SetDimension(SceneDimension dim)
    {
        if (_session is null) { UpdateState(); return; }
        if (_session.Scene.Dimension != dim)
            _session.Execute($"Switch to {(dim == SceneDimension.TwoD ? "2D" : "3D")}", () => _session.Scene.Dimension = dim);
        Workspaces.SelectedItem = TabScene;
        UpdateState();
    }

    private void Play()
    {
        if (_session is null || _play.State != PlayState.Stopped) return;
        try
        {
            Bottom.ShowConsole();
            if (_blocks.IsDirty)
            {
                Log.Info("play", "Saving changed block scripts first (the game runs the saved files).");
                _blocks.SaveAll();
            }
            Log.Info("play", $"Playing scene '{_session.Scene.Name}'…");
            if (_code.IsDirty) _code.SaveAll(apply: false);
            _play.Play(_session, debugPhysics: _settings.ShowAllColliders, trustScripts: Scripting.ScriptHost.Current is not null);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error("play", $"Could not start the game: {ex.Message}");
        }
    }

    private async Task RestartAsync()
    {
        await _play.StopAsync();
        for (int i = 0; i < 50 && _play.State != PlayState.Stopped; i++) await Task.Delay(50);
        Play();
    }

    private void ValidateProject()
    {
        if (_session is null) return;
        var report = ProjectValidator.Validate(_session.Project.RootPath);
        var issues = report.Issues.ToList();
        if (_session.IsDirty)
            issues.Add(new ValidationIssue(IssueSeverity.Info, "TS0000", "The open scene has unsaved changes; validation checked the files on disk."));
        Bottom.ShowProblems(issues, focus: true);
        Log.Info("editor", report.IsValid ? $"Validation passed ({report.WarningCount} warning(s))." : $"Validation found {report.ErrorCount} error(s).");
    }

    private async Task BuildAsync()
    {
        if (_session is null) return;
        if (_session.IsDirty)
        {
            var answer = await Dialogs.Ask(this, "Build", "The scene has unsaved changes. Builds use the saved files. Save first?", "Save and Build", "Build Saved Version", "Cancel");
            if (answer == "Cancel" || answer is null) return;
            if (answer == "Save and Build") Save();
        }
        var root = _session.Project.RootPath;
        Bottom.SetBuildOutput("Building…", focus: true);
        BtnBuild.IsEnabled = false;
        var writer = new StringWriter();
        var host = Path.GetFileName(Environment.ProcessPath ?? "TesseraEditor.exe");
        var result = await Task.Run(() => GameBuilder.Build(root, AppContext.BaseDirectory, host, null, writer));
        BtnBuild.IsEnabled = true;
        foreach (var i in result.Issues.Where(i => i.Severity == IssueSeverity.Error)) writer.WriteLine(i);
        Bottom.SetBuildOutput(writer.ToString(), focus: true);
        if (result.Success) Log.Info("build", $"Build succeeded: {result.Executable}");
        else { Log.Error("build", "Build failed. See Build Output and Problems."); Bottom.ShowProblems(result.Issues, focus: false); }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var inText = FocusManager?.GetFocusedElement() is TextBox;
        bool Handle(Action a) { a(); e.Handled = true; return true; }

        _ = (e.Key, ctrl, shift) switch
        {
            (Key.S, true, false) => Handle(Save),
            (Key.O, true, false) => Handle(() => _ = BrowseOpenProjectAsync()),
            (Key.N, true, true) => Handle(() => _ = NewProjectAsync()),
            (Key.F5, false, false) => Handle(Play),
            (Key.F5, false, true) => Handle(() => _ = _play.StopAsync()),
            (Key.F5, true, true) => Handle(() => _ = RestartAsync()),
            (Key.F6, _, _) => Handle(_play.TogglePause),
            (Key.B, true, false) => Handle(() => _ = BuildAsync()),
            (Key.V, true, true) => Handle(ValidateProject),
            _ => false,
        };
        if (e.Handled || inText || _session is null) return;
        if (Workspaces.SelectedItem == TabCode) return; // the code editor handles its own undo, delete and shortcuts
        if (Workspaces.SelectedItem == TabBlocks)
        {
            _ = (e.Key, ctrl, shift) switch
            {
                (Key.Z, true, false) => Handle(_blocks.Undo),
                (Key.Y, true, false) or (Key.Z, true, true) => Handle(_blocks.Redo),
                (Key.D, true, false) => Handle(_blocks.DuplicateSelected),
                (Key.Delete, false, false) or (Key.Back, false, false) => Handle(_blocks.DeleteSelected),
                _ => false,
            };
            return;
        }
        _ = (e.Key, ctrl, shift) switch
        {
            (Key.Z, true, false) => Handle(_session.Undo),
            (Key.Y, true, false) or (Key.Z, true, true) => Handle(_session.Redo),
            (Key.D, true, false) when _session.Selected is { } s => Handle(() => _session.Duplicate(s)),
            (Key.Delete, false, false) when _session.Selected is { } s => Handle(() => _session.Delete(s)),
            (Key.F2, false, false) => Handle(Inspector.FocusName),
            (Key.E, true, true) => Handle(() => _session.CreateObject("GameObject", _session.Selected?.ParentId)),
            (Key.S, true, true) => Handle(() => _session.CreateObject("Sprite", _session.Selected?.ParentId, o => o.AddComponent(new SpriteRenderer()))),
            _ => false,
        };
    }

    // ================================================================================================ state

    private void UpdateState()
    {
        var has = _session is not null;
        Welcome.IsVisible = !has;
        EditorRoot.IsVisible = has;
        var dirty = _session?.IsDirty == true || _blocks.IsDirty || _code.IsDirty;
        Title = has ? $"{_session!.Project.Name} - {_session.Scene.Name}{(dirty ? " *" : "")} - Tessera Engine" : "Tessera Engine";

        foreach (var c in new Control[] { BtnSave, BtnUndo, BtnRedo, Btn2D, Btn3D, BtnBlocks, BtnCode, BtnValidate, BtnBuild, BtnPlay })
            c.IsEnabled = has;
        foreach (var m in new MenuItem[] { MenuSave, MenuNewScene, MenuOpenScene, MenuShowFolder, MenuClose, MenuUndo, MenuRedo, MenuDuplicate, MenuDelete, MenuRename,
                     MenuCreateEmpty, MenuCreateSprite, MenuCreate, MenuSettings, MenuInputMap, MenuValidate, MenuImport, MenuPlay, MenuPause, MenuStop, MenuRestart, MenuBuild, MenuOpenBuilds })
            m.IsEnabled = has;
        if (!has) { PlayStatus.Text = ""; SetStatus("No project open"); StatusRight.Text = ""; return; }

        bool blocksActive = Workspaces.SelectedItem == TabBlocks;
        BtnUndo.IsEnabled = MenuUndo.IsEnabled = blocksActive ? _blocks.CanUndo : _session!.CanUndo;
        BtnRedo.IsEnabled = MenuRedo.IsEnabled = blocksActive ? _blocks.CanRedo : _session!.CanRedo;
        ToolTip.SetTip(BtnUndo, !blocksActive && _session!.UndoDescription is { } u ? $"Undo {u} (Ctrl+Z)" : "Undo (Ctrl+Z)");
        ToolTip.SetTip(BtnRedo, !blocksActive && _session!.RedoDescription is { } r ? $"Redo {r} (Ctrl+Y)" : "Redo (Ctrl+Y)");
        BtnSave.Opacity = dirty ? 1 : 0.6;

        var is2D = _session.Scene.Dimension == SceneDimension.TwoD;
        Btn2D.IsChecked = is2D;
        Btn3D.IsChecked = !is2D;
        Viewport.Banner = null;
        if (Viewport.IsVisible != is2D)
        {
            Viewport.IsVisible = is2D;
            Viewport3D.IsVisible = !is2D;
            Palette.IsVisible = is2D;
            if (!is2D) Viewport3D.ResetView();
        }
        if (is2D) Viewport.InvalidateVisual(); else Viewport3D.Invalidate();

        var state = _play.State;
        BtnPlay.IsEnabled = MenuPlay.IsEnabled = state == PlayState.Stopped;
        BtnPause.IsEnabled = MenuPause.IsEnabled = state is PlayState.Playing or PlayState.Paused;
        BtnStop.IsEnabled = MenuStop.IsEnabled = state != PlayState.Stopped;
        BtnRestart.IsEnabled = MenuRestart.IsEnabled = state != PlayState.Stopped;
        BtnPause.Content = Icons.Make(state == PlayState.Paused ? Icons.Play : Icons.Pause);
        PlayStatus.Text = state switch
        {
            PlayState.Starting => "Starting game…",
            PlayState.Playing => "● Playing",
            PlayState.Paused => "❚❚ Paused",
            _ => "",
        };
        PlayStatus.Foreground = new SolidColorBrush(Color.Parse(state == PlayState.Playing ? "#6BD88A" : state == PlayState.Paused ? "#E8C26A" : "#8A919E"));
        StatusRight.Text = $"{_session.Project.Name}  ·  {_session.Project.GetScenePath(_session.Scene)}  ·  {_session.Scene.Objects.Count} objects";
        if (StatusText.Text is null or "No project open") SetStatus("Ready");
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void UndoActive()
    {
        if (Workspaces.SelectedItem == TabBlocks) _blocks.Undo(); else _session?.Undo();
    }

    private void RedoActive()
    {
        if (Workspaces.SelectedItem == TabBlocks) _blocks.Redo(); else _session?.Redo();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closingConfirmed && (_session?.IsDirty == true || _blocks.IsDirty || _code.IsDirty))
        {
            e.Cancel = true;
            if (await ConfirmDiscardAsync())
            {
                _closingConfirmed = true;
                Close();
            }
            return;
        }
        CaptureLayout();
        await _play.StopAsync();
        base.OnClosing(e);
    }

    // ================================================================================================ helpers

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { Log.Warn("editor", ex.Message); }
    }

    private static string? FindDocsFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var docs = Path.Combine(d.FullName, "docs");
            if (Directory.Exists(docs) && File.Exists(Path.Combine(d.FullName, "Tessera.sln"))) return docs;
        }
        return null;
    }
}
