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
using Tessera.Editor.Debugger;
using Tessera.Editor.Animations;
using Tessera.Editor.Drawings;
using Tessera.Editor.Effects;
using Tessera.Editor.Inspector;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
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
    private readonly EffectStore _effects = new();
    private readonly EffectWorkspace _effectWorkspace;
    private readonly AnimationStore _animations = new();
    private readonly AnimationWorkspace _animationWorkspace;
    private bool _closingConfirmed;
    private readonly HomeView _home = new(FindSamples());
    private bool _showHome = true;

    public MainWindow() : this(null) { }

    public MainWindow(string? startupProject)
    {
        _effectWorkspace = new EffectWorkspace(_effects);
        _animationWorkspace = new AnimationWorkspace(_animations);
        _drawingWorkspace = new DrawingWorkspace(_drawings, _settings.Draw);
        InitializeComponent();
        HomeHost.Content = _home;
        SetupToolbar();
        SetupMenus();
        SetupWorkspaces();
        SetupPlayMode();
        SetupDebugger();
        SetupProfiler();
        SetupUpdates();
        SetupNavigation();
        SetupTutorial();
        ApplyLayout();
        ApplyMode();

        Hierarchy.RenameRequested += _ => Inspector.FocusName();
        Bottom.ValidateRequested += ValidateProject;
        Bottom.Assets.PlacePrefabRequested += prefab =>
        {
            if (_session is null) return;
            Workspaces.SelectedItem = TabScene;
            _session.PlacePrefab(prefab, Viewport.IsVisible && Viewport.Bounds.Width > 0 ? Viewport.ViewCenter : null);
        };
        Bottom.Assets.PlaceModelRequested += (asset, mesh, asLevel) =>
        {
            if (_session is not { } session) return;
            Workspaces.SelectedItem = TabScene;
            var name = Tessera.AssetManagement.AssetFiles.SplitName(asset.FileName).Name;
            var at = Viewport3D.ViewCenter;
            float scale = Tessera.Rendering3D.ModelSize.ScaleFor(mesh);
            session.CreateObject(name, null, o =>
            {
                o.Transform!.Position = new(MathF.Round(at.X, 1), 0, MathF.Round(at.Z, 1));
                o.Transform.Scale = new(scale);
                // Characters in .glb files look toward +Z, and forward is -Z here.
                o.AddComponent(new Tessera.Rendering3D.MeshRenderer { Model = new AssetRef(asset.Id), ModelTurn = mesh.Rig is null ? 0 : 180 });
                if (mesh.Rig is not null) o.AddComponent(new Tessera.Animation.ModelAnimator());
                if (asLevel) { o.Tag = "Ground"; o.AddComponent(new Tessera.Physics3D.ModelCollider3D()); }
            });
            if (scale != 1) SetStatus($"{name} is {(scale < 1 ? "very big" : "tiny")} in its file, so it was placed at {scale * 100:0.######}% of that size. Change Scale in the Inspector if that is wrong.");
            if (session.Scene.Dimension != SceneDimension.ThreeD) SetStatus($"{name} was added, but it can't be seen: this is a 2D scene. Turn on Advanced Mode and press \"3D\" above the scene.");
        };
        Inspector.Preview = Viewport3D.Preview;
        Hierarchy.ShowPrefabRequested += id => { ShowBottom(); Bottom.ShowAssets(); Bottom.Assets.Show(id); };
        Bottom.Assets.AssetsChanged += OnAssetsChanged;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        _autosave.Interval = TimeSpan.FromSeconds(Math.Max(10, _settings.AutosaveSeconds));
        _autosave.Tick += (_, _) => AutosaveAll();
        _autosave.Start();

        string? lastError = null;
        long lastErrorTime = 0;
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // A view that fails to draw throws again on every redraw, and each log line causes one. Report a repeated
            // error only now and then, or the editor would do nothing but log.
            bool repeated = e.Exception.Message == lastError && Environment.TickCount64 - lastErrorTime < 5000;
            e.Handled = true; // keep the editor alive; unsaved work is also in the autosave
            if (repeated) return;
            (lastError, lastErrorTime) = (e.Exception.Message, Environment.TickCount64);
            Log.Error("editor", $"Unexpected error: {e.Exception.Message}");
            AutosaveAll();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, _) => { try { AutosaveAll(); } catch { /* best effort */ } };

        RefreshRecent();
        UpdateState();
        Log.Info("editor", $"{EngineInfo.ProductName} {EngineInfo.Version} ready.");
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
        BtnPlay.Foreground = Tokens.Success;

        BtnSave.Click += (_, _) => Save();
        BtnUndo.Click += (_, _) => UndoActive();
        BtnRedo.Click += (_, _) => RedoActive();
        BtnPlay.Click += (_, _) => Play();
        foreach (var (button, name) in new[] { (BtnSave, "Save"), (BtnUndo, "Undo"), (BtnRedo, "Redo"), (BtnPlay, "Play"), (BtnPause, "Pause or resume"),
                     (BtnStop, "Stop"), (BtnRestart, "Restart"), (BtnValidate, "Check project for problems") })
            Avalonia.Automation.AutomationProperties.SetName(button, name);
        BtnPause.Click += (_, _) => TogglePauseOrContinue();
        BtnStop.Click += async (_, _) => await _play.StopAsync();
        BtnRestart.Click += async (_, _) => await RestartAsync();
        BtnValidate.Click += (_, _) => ValidateProject();

        BtnMove.Content = Icons.Make(Icons.Move);
        BtnRotate.Content = Icons.Make(Icons.Rotate);
        BtnScale.Content = Icons.Make(Icons.Scale);
        foreach (var (button, name, tool) in new[] { (BtnMove, "Move", SceneTool.Move), (BtnRotate, "Rotate", SceneTool.Rotate), (BtnScale, "Resize", SceneTool.Scale) })
        {
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) => SetTool(tool);
        }

        Btn2D.Click += (_, _) => SetDimension(SceneDimension.TwoD);
        Btn3D.Click += (_, _) => SetDimension(SceneDimension.ThreeD);
        BtnAdvanced.Click += (_, _) => SetAdvanced(!_settings.AdvancedMode);
        Workspaces.SelectionChanged += (_, e) =>
        {
            if (e.Source != Workspaces) return; // a list inside a workspace, not another workspace
            if (Workspaces.SelectedItem == TabBlocks) _blocks.ShowScriptOf(_session?.Selected);
            if (Workspaces.SelectedItem == TabScene) Inspector.Rebuild(); // effects may have been added or removed
            UpdateDrawMode();
            UpdateState();
        };
    }

    private void SetupMenus()
    {
        MenuNew.Click += async (_, _) => await NewProjectAsync();
        MenuOpen.Click += async (_, _) => await BrowseOpenProjectAsync();
        MenuImportProject.Click += async (_, _) => await ImportProjectAsync();
        MenuExportProject.Click += async (_, _) => await ExportPackageAsync();
        MenuSave.Click += (_, _) => Save();
        SetUpScenes();
        MenuShowFolder.Click += (_, _) => { if (_session is not null) OpenFolder(_session.Project.RootPath); };
        MenuClose.Click += async (_, _) => await CloseProjectAsync();
        MenuExit.Click += (_, _) => Close();

        MenuUndo.Click += (_, _) => UndoActive();
        MenuRedo.Click += (_, _) => RedoActive();
        SetUpCopying();
        SetUpBackups();
        MenuRemoveDamage.Click += (_, _) => { if (Workspaces.SelectedItem == TabBlocks) _blocks.RemoveDamage(); else _session?.RemoveDamage(); };
        MenuSelectAll.Click += (_, _) => _session?.SelectAll();
        MenuMove.Click += (_, _) => SetTool(SceneTool.Move);
        MenuRotate.Click += (_, _) => SetTool(SceneTool.Rotate);
        MenuScale.Click += (_, _) => SetTool(SceneTool.Scale);
        MenuRename.Click += (_, _) => Inspector.FocusName();
        MenuCreateEmpty.Click += (_, _) => _session?.CreateObject("GameObject", _session.Selected?.ParentId);
        MenuCreateSprite.Click += (_, _) => _session?.CreateObject("Sprite", _session.Selected?.ParentId, o => o.AddComponent(new SpriteRenderer()));
        // The same templates as the hierarchy "+" menu; new objects become siblings of the selection.
        Tessera.Editor.Hierarchy.ObjectTemplates.AddTo(MenuCreate.Items, template => { if (_session is not null) template.Create(_session, _session.Selected?.ParentId); });

        MenuPalette.Click += (_, _) => ShowPalette();
        MenuFullscreen.Click += (_, _) => ToggleFullscreen();
        MenuAdvanced.Click += (_, _) => SetAdvanced(!_settings.AdvancedMode);
        MenuToggleLeft.Click += (_, _) => { _settings.ShowLeftPanel = !_settings.ShowLeftPanel; ApplyLayout(); };
        MenuToggleRight.Click += (_, _) => { _settings.ShowRightPanel = !_settings.ShowRightPanel; ApplyLayout(); };
        MenuToggleBottom.Click += (_, _) => { _settings.ShowBottomPanel = !_settings.ShowBottomPanel; ApplyLayout(); };
        MenuFrame.Click += (_, _) => { if (Viewport3D.IsVisible) Viewport3D.FrameSelection(); else Viewport.FrameSelection(); };
        MenuResetView.Click += (_, _) => { if (Viewport3D.IsVisible) Viewport3D.ResetView(); else Viewport.ResetView(); };
        MenuResetLayout.Click += (_, _) => SetLayout(true, true, true);
        MenuLayoutFocus.Click += (_, _) => SetLayout(false, false, false);
        MenuLayoutDebug.Click += (_, _) => SetLayout(true, true, true, bottomHeight: 380);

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
        MenuSettings.Click += async (_, _) => await EditSettingsAsync();
        MenuValidate.Click += (_, _) => ValidateProject();
        MenuImport.Click += async (_, _) => await Bottom.Assets.ImportAsync();

        MenuPlay.Click += (_, _) => Play();
        MenuPause.Click += (_, _) => TogglePauseOrContinue();
        MenuStop.Click += async (_, _) => await _play.StopAsync();
        MenuRestart.Click += async (_, _) => await RestartAsync();
        MenuBuild.Click += async (_, _) => await BuildAsync();
        MenuOpenBuilds.Click += (_, _) => { if (_session is not null) OpenFolder(Path.Combine(_session.Project.RootPath, "Builds")); };

        MenuDocs.Click += (_, _) =>
        {
            var docs = FindDocsFolder();
            if (docs is not null) OpenFolder(docs); else Log.Warn("editor", "Documentation folder not found next to the editor.");
        };
        MenuLicenses.Click += (_, _) => OpenFolder(Path.Combine(AppContext.BaseDirectory, "licenses"));
        MenuLogo.Content = Logo.Make(22);
        MenuAbout.Click += async (_, _) => await Dialogs.About(this, $"About {EngineInfo.ProductName}",
            $"{EngineInfo.ProductName} {EngineInfo.Version}\n{EngineInfo.Tagline}\n{EngineInfo.Notice}\n\nProject format version {EngineInfo.FormatVersion}\n\nA 2D/3D game engine where every game is made with blocks, with an AI-friendly project format.");

        _home.NewRequested += async id => await NewProjectAsync(id);
        _home.OpenRequested += async () => await BrowseOpenProjectAsync();
        _home.ImportRequested += async () => await ImportProjectAsync();
        _home.ProjectRequested += async path => await OpenProjectAsync(path);
        _home.SampleRequested += async path => await OpenSampleAsync(path);
        _home.TutorialRequested += async () => await StartTutorialAsync();
        _home.BackRequested += () => Navigate(Destination.Scene);
    }

    /// <summary>Assets were added, removed, renamed or have other settings: everything that shows them loads them again.</summary>
    private void OnAssetsChanged()
    {
        Viewport.ReloadTextures();
        _uiWorkspace.Canvas.ReloadTextures();
        Viewport3D.ReloadAssets();
        Palette.Reload();
        ReloadBlocks();
        ReloadEffects();
        ReloadAnimations();
        ReloadDrawings();
        Inspector.Rebuild();
    }

    private void SetupWorkspaces()
    {
        TabBlocks.Content = _blocks;
        SetupEffects();
        SetupAnimations();
        SetupMaterials();
        SetupDrawings();
        SetupUiDesigner();
        _blocks.StateChanged += UpdateState;
        _blocks.Saved += () => { Inspector.Rebuild(); Bottom.Assets.Refresh(rescan: false); };
    }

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
        bool left = _settings.ShowLeftPanel && !_drawMode, right = _settings.ShowRightPanel && !_drawMode, bottom = _settings.ShowBottomPanel && !_drawMode;
        cols[0].Width = left ? new GridLength(Math.Clamp(_settings.LeftPanelWidth, 160, 600)) : new GridLength(0);
        cols[1].Width = left ? new GridLength(4) : new GridLength(0);
        cols[4].Width = right ? new GridLength(Math.Clamp(_settings.RightPanelWidth, 200, 700)) : new GridLength(0);
        cols[3].Width = right ? new GridLength(4) : new GridLength(0);
        LeftPanel.IsVisible = LeftSplitter.IsVisible = left;
        RightPanel.IsVisible = RightSplitter.IsVisible = right;
        var rows = EditorRoot.RowDefinitions;
        rows[2].Height = bottom ? new GridLength(Math.Clamp(_settings.BottomPanelHeight, 80, 700)) : new GridLength(0);
        rows[1].Height = bottom ? new GridLength(4) : new GridLength(0);
        BottomBorder.IsVisible = BottomSplitter.IsVisible = bottom;
        MenuToggleLeft.IsEnabled = MenuToggleRight.IsEnabled = MenuToggleBottom.IsEnabled = !_drawMode; // the Draw page has its own, in its View menu
        MenuToggleLeft.IsChecked = _settings.ShowLeftPanel;
        MenuToggleRight.IsChecked = _settings.ShowRightPanel;
        MenuToggleBottom.IsChecked = _settings.ShowBottomPanel;
        UpdateProfiling();
        _settings.Save();
    }

    private void CaptureLayout()
    {
        if (!EditorRoot.IsVisible || _drawMode) { _settings.Save(); return; } // behind the home screen the panels have no size
        var cols = MainColumns.ColumnDefinitions;
        if (_settings.ShowLeftPanel) _settings.LeftPanelWidth = cols[0].ActualWidth;
        if (_settings.ShowRightPanel) _settings.RightPanelWidth = cols[4].ActualWidth;
        if (_settings.ShowBottomPanel) _settings.BottomPanelHeight = EditorRoot.RowDefinitions[2].ActualHeight;
        _settings.Save();
    }

    // ================================================================================================ projects

    private async Task NewProjectAsync(string? templateId = null)
    {
        if (!await ConfirmDiscardAsync()) return;
        var forTutorial = TutorialNeedsProject;
        var project = await (forTutorial ? Dialogs.NewProject(this, ProjectsFolder, templateId ?? "blank", FreeProjectName("My First Game")) : Dialogs.NewProject(this, ProjectsFolder, templateId));
        if (project is null) return;
        if (forTutorial) UseForTutorial(project.ProjectFilePath);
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
            var answer = await Dialogs.Ask(this, "C# extensions in this project",
                $"'{project.Name}' contains {files.Count} C# extension file(s) (Scripts/). Games are made with blocks; extensions add components and blocks written by a programmer.\n\n{Scripting.ScriptTrust.Explanation}\n\n" +
                "Trust this project and run its extensions? If you don't, the project opens normally, but their components and blocks do nothing. You are asked again the next time you open it.",
                "Trust and Run Extensions", "Open Without Running Them");
            if (answer != "Trust and Run Extensions")
            {
                Log.Info("code", "Opened without running the C# extensions. Open the project again to trust it.");
                return;
            }
            Scripting.ScriptTrust.Trust(project.RootPath);
        }
        var issues = new IssueList();
        var ok = Scripting.ScriptHost.CompileAndLoad(project.RootPath, trusted: true, issues);
        foreach (var i in issues.Items.Where(i => i.Severity != IssueSeverity.Info))
            Log.Write(i.Severity == IssueSeverity.Error ? LogLevel.Error : LogLevel.Warning, "code", i.ToString());
        if (!ok) Log.Error("code", "The C# extensions don't compile, so they are not loaded. The errors above name the files in Scripts/.");
    }

    private async Task BrowseOpenProjectAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open project",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Frankenstein Engine project") { Patterns = ["*" + EngineInfo.ProjectExtension] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await OpenProjectAsync(path);
    }

    public async Task OpenProjectAsync(string path, bool skipConfirm = false)
    {
        if (!skipConfirm && !await ConfirmDiscardAsync()) return;
        await _play.StopAsync();
        var opened = ProjectLoader.Open(path, createMissingMeta: true);
        var (project, issues) = opened;
        if (opened.NewerFiles.Count > 0)
        {
            await AskToUpdateAsync(project?.Name ?? Path.GetFileNameWithoutExtension(path), opened);
            return;
        }
        Bottom.ShowProblems(issues.Items, focus: issues.HasErrors);
        if (project is null)
        {
            await Dialogs.Ask(this, "Cannot open project", string.Join("\n", issues.Items.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.ToString())), "OK");
            return;
        }

        await LoadScriptsAsync(project);

        var sceneId = project.FindScene(project.Settings.StartupScene) is not null ? project.Settings.StartupScene : project.Scenes.FirstOrDefault()?.Id;
        Scene? scene = null;
        var sceneIssues = new IssueList();
        if (sceneId is not null)
        {
            scene = project.LoadScene(sceneId, sceneIssues);
        }
        if (scene is null)
        {
            scene = new Scene("Main");
            scene.CreateObject("Main Camera").AddComponent(new Camera());
            Log.Info("editor", "The project had no loadable scene; created a new 'Main' scene (unsaved).");
        }
        WarnAboutDamage(scene);
        if (opened.NewerEngine is { } madeWith)
            Log.Warn("editor", $"This project was last saved with version {madeWith}, and this is {EngineInfo.Version}. Things that are new there stay in the project, but don't work here. Help > Check for Updates gets the new version.");
        AttachSession(new EditorSession(project, scene));
        Bottom.ShowProblems(issues.Items.Concat(sceneIssues.Items).ToList(), focus: issues.HasErrors || sceneIssues.HasErrors); // attaching empties the list
        _settings.AddRecent(project.ProjectFilePath);
        _showHome = false;
        RefreshRecent();
        UpdateState();
        Log.Info("editor", $"Opened project '{project.Name}' ({project.Scenes.Count} scene(s), {project.Assets.Assets.Count} asset(s)).");
        await OfferRecoveryAsync();
        await OfferDraftsAsync();
        await TellAboutUnreadableScenesAsync(sceneId is not null && project.FindScene(sceneId) is { } notLoaded && notLoaded.Id != _session?.Scene.Id ? notLoaded.RelativePath : null);
    }

    /// <summary>A scene that can't be opened must not just be missing: the user would think that the work is gone.</summary>
    private async Task TellAboutUnreadableScenesAsync(string? notLoaded)
    {
        if (_session is not { } session) return;
        var files = session.Project.UnreadableScenes.Concat(notLoaded is null ? [] : [notLoaded]).Distinct().ToList();
        if (files.Count == 0) return;
        Log.Error("editor", $"These scene files can't be opened and were left as they are: {string.Join(", ", files)}. The Problems tab says why. File > Restore a Backup may have an older version.");
        const string restore = "Restore a Backup…";
        var one = files.Count == 1;
        var answer = await Dialogs.Ask(this, one ? "A scene can't be opened" : "Some scenes can't be opened",
            $"{(one ? "This scene file is damaged" : "These scene files are damaged")}:\n{string.Join("\n", files.Take(5).Select(f => "• " + f))}{(files.Count > 5 ? $"\n• and {files.Count - 5} more" : "")}\n\n"
            + $"Nothing in {(one ? "it" : "them")} was changed. A backup may have an older version that still works.", restore, "Not Now");
        if (answer == restore && _session == session) await RestoreBackupAsync(files[0]);
    }

    /// <summary>The project is not opened, and the one that was open stays open.</summary>
    private async Task AskToUpdateAsync(string name, ProjectLoadResult opened)
    {
        const string check = "Check for updates";
        var version = opened.NewerEngine is { } v ? $" ({v})" : "";
        var files = string.Join("\n", opened.NewerFiles.Take(3)) + (opened.NewerFiles.Count > 3 ? "\n…" : "");
        Log.Warn("editor", $"'{name}' was not opened: it was made with a newer version{version}. Files: {string.Join(", ", opened.NewerFiles)}");
        if (await Dialogs.Ask(this, "Made with a newer version",
                $"'{name}' was made with a newer version of {EngineInfo.ProductName}{version}. You have {EngineInfo.Version}.\n\n"
                + $"Saving it here could lose parts of it, so it was not opened. Nothing in it was changed. Update {EngineInfo.ProductName}, then open it again.\n\nMade with the newer version:\n{files}",
                check, "OK") == check)
            await CheckForUpdatesAsync(manual: true);
    }

    private static void WarnAboutDamage(Scene scene)
    {
        if (Serialization.SceneSerializer.HasDamage(scene))
            Log.Warn("editor", $"Parts of the scene '{scene.Name}' are damaged and can't be shown. Saving keeps them in the file as they are. The Problems tab says what is wrong; Edit > Remove Damaged Parts takes them away.");
    }

    private async Task OfferRecoveryAsync()
    {
        if (_session?.Recovery.Find(_session.Scene.Id) is not { } candidate) return;
        var answer = await Dialogs.Ask(this, "Recover unsaved changes?",
            $"{EngineInfo.ProductName} found unsaved changes to scene '{_session.Scene.Name}' from {candidate.SavedUtc.ToLocalTime():g} (the editor may have closed unexpectedly).\n\nRecover them? You can undo the recovery.",
            "Recover", "Discard");
        if (answer == "Recover")
        {
            var issues = new IssueList();
            var recovered = new Serialization.SceneSerializer().Deserialize(File.ReadAllText(candidate.AutosavePath), issues);
            if (recovered is null)
            {
                // The scene that was saved stays open, and the autosave stays where it is.
                Log.Error("editor", $"The unsaved changes in '{candidate.AutosavePath}' are damaged and can't be read. The scene is as it was last saved.");
                await Dialogs.Ask(this, "Cannot recover", "The unsaved changes are damaged, so they can't be recovered. You see the scene as it was last saved, and nothing in it was changed.", "OK");
                return;
            }
            _session.Project.UpdatePrefabCopies(recovered, issues); // prefabs may have changed since
            _session.ReplaceScene(recovered, "Recover autosave");
            Log.Info("editor", "Recovered unsaved changes. Save to keep them.");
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
            session.PrefabFilesChanged += () => { Bottom.Assets.Refresh(rescan: false); Inspector.Rebuild(); };
            session.SelectionChanged += obj =>
            {
                _blocks.RefreshSelectionState();
                UpdateSelectionMenus();
                if (Workspaces.SelectedItem == TabBlocks) _blocks.ShowScriptOf(obj);
            };
        }
        _blocks.Attach(session);
        _effects.Attach(session?.Project);
        _effectWorkspace.Reload();
        _animations.Attach(session?.Project);
        _animationWorkspace.Reload();
        _drawings.Attach(session?.Project);
        _drawingWorkspace.Reload();
        Hierarchy.Attach(session);
        Inspector.Attach(session);
        Viewport.Attach(session);
        _uiWorkspace.Attach(session);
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
        Navigate(Destination.Home);
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancelled.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        InspectorPanel.CommitPendingEdit();
        if (_session is null || !HasUnsavedChanges) return true;
        var parts = new List<string>();
        if (_session.IsDirty) parts.Add($"scene '{_session.Scene.Name}'");
        if (_blocks.IsDirty) parts.Add("block scripts");
        if (_effects.IsDirty) parts.Add("effects");
        if (_animations.IsDirty) parts.Add("animations");
        if (_drawings.IsDirty) parts.Add("drawings");
        var what = string.Join(" and ", parts);
        var answer = await Dialogs.Ask(this, "Unsaved changes", $"Save changes to {what}?", "Save", "Don't Save", "Cancel");
        if (answer == "Save") { Save(); return !HasUnsavedChanges; }
        if (answer == "Don't Save") 
        {
            _session.DiscardRecovery();
            _blocks.DiscardChanges();
            _effects.DiscardChanges();
            _animations.DiscardChanges();
            _drawings.DiscardChanges();
            _drawingWorkspace.Reload();
            SaveDrafts(); // nothing is unsaved any more, so this removes their drafts
            return true;
        }
        return false;
    }

    private void Save()
    {
        if (_session is null) return;
        InspectorPanel.CommitPendingEdit();
        _blocks.SaveAll();
        _effects.SaveAll();
        _drawings.SaveAll(); // before the animations and the scene: moved costumes change them
        _animations.SaveAll();
        SaveDrafts(); // removes the drafts of what was saved; a script that could not be written keeps its draft
        try { _session.Save(); SetStatus($"Saved {_session.Project.GetScenePath(_session.Scene)}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("editor", $"Save failed: {ex.Message}. Your changes are kept in the editor and the autosave.");
            _session.AutosaveIfDirty();
        }
    }

    private void RefreshRecent()
    {
        _home.Refresh(_settings.RecentProjects, _session?.Project.Name, TutorialUnfinished, _settings.TutorialActive);
        MenuRecent.Items.Clear();
        foreach (var path in _settings.RecentProjects)
        {
            var mi = new MenuItem { Header = $"{Path.GetFileNameWithoutExtension(path)}  ({Path.GetDirectoryName(path)})", IsEnabled = File.Exists(path) };
            mi.Click += async (_, _) => await OpenProjectAsync(path);
            MenuRecent.Items.Add(mi);
        }
        if (_settings.RecentProjects.Count == 0) MenuRecent.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
    }

    // ================================================================================================ commands

    private void SetDimension(SceneDimension dim)
    {
        if (_session is null) { UpdateState(); return; }
        if (_session.Scene.Dimension != dim)
            _session.Execute($"Switch to {(dim == SceneDimension.TwoD ? "2D" : "3D")}", () =>
            {
                _session.Scene.Dimension = dim;
                // A flat camera shows no depth. It is changed in the same step, so one undo brings both back.
                if (CameraMath.FindMainCamera(_session.Scene) is not { GameObject.Transform: { } t } camera) return;
                if (dim == SceneDimension.ThreeD && camera.Projection == CameraProjection.Orthographic)
                {
                    camera.Projection = CameraProjection.Perspective;
                    // From the middle it would look past everything that is added there, so it also steps back.
                    if (t.Rotation == System.Numerics.Vector3.Zero && t.Position.Y == 0) (t.Position, t.Rotation) = (t.Position + new System.Numerics.Vector3(0, 5, t.Position.Z == 0 ? 10 : 0), new(-25, 0, 0));
                }
                else if (dim == SceneDimension.TwoD && camera.Projection == CameraProjection.Perspective)
                {
                    camera.Projection = CameraProjection.Orthographic;
                    if (t.Rotation == new System.Numerics.Vector3(-25, 0, 0)) (t.Position, t.Rotation) = (t.Position - new System.Numerics.Vector3(0, 5, t.Position.Z == 10 ? 10 : 0), System.Numerics.Vector3.Zero);
                }
            });
        Workspaces.SelectedItem = TabScene;
        UpdateState();
    }

    private bool _playFromFirst;

    private void Play() => Play(fromFirst: false);

    /// <param name="fromFirst">Start with the first scene of the game, like the finished game, instead of the open scene.</param>
    private void Play(bool fromFirst)
    {
        if (_session is null || _play.State != PlayState.Stopped) return;
        InspectorPanel.CommitPendingEdit();
        try
        {
            Bottom.ShowForPlay();
            if (_blocks.IsDirty)
            {
                Log.Info("play", "Saving changed block scripts first (the game runs the saved files).");
                _blocks.SaveAll();
            }
            if (_effects.IsDirty)
            {
                Log.Info("play", "Saving changed effects first (the game runs the saved files).");
                _effects.SaveAll();
            }
            if (_drawings.IsDirty)
            {
                Log.Info("play", "Saving changed drawings first (the game shows the saved pictures).");
                _drawings.SaveAll();
            }
            if (_animations.IsDirty)
            {
                Log.Info("play", "Saving changed animations first (the game runs the saved files).");
                _animations.SaveAll();
            }
            _playFromFirst = fromFirst;
            var start = fromFirst && FirstScene(_session.Project) is { } first && first.Id != _session.Scene.Id ? first : null;
            Log.Info("play", $"Playing scene '{start?.Name ?? _session.Scene.Name}'…");
            _play.StartBreakpoints = _blocks.Breakpoints();
            if (_play.StartBreakpoints.Count > 0) Log.Info("play", $"{_play.StartBreakpoints.Count} breakpoint(s): the game pauses right before those blocks run.");
            _play.Play(_session, debugPhysics: _settings.ShowAllColliders, trustScripts: Scripting.ScriptHost.Current is not null, startScene: start?.Id);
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
        Play(_playFromFirst);
    }

    private void ValidateProject()
    {
        if (_session is null) return;
        LeaveDraw();
        var report = ProjectValidator.Validate(_session.Project.RootPath);
        var issues = report.Issues.ToList();
        if (_session.IsDirty)
            issues.Add(new ValidationIssue(IssueSeverity.Info, "TS0000", "The open scene has unsaved changes; validation checked the files on disk."));
        Bottom.ShowProblems(issues, focus: true);
        Log.Info("editor", report.IsValid ? $"Validation passed ({report.WarningCount} warning(s))." : $"Validation found {report.ErrorCount} error(s).");
    }

    private bool _building;

    private async Task BuildAsync()
    {
        if (_session is null || _building) return;
        _building = true;
        try { await BuildCoreAsync(_session); }
        finally { _building = false; RefreshTutorial(); }
    }

    /// <summary>What to tell about an exported game. Without its C# scripts loaded the editor can't judge their blocks and components; the game can.</summary>
    internal static List<ValidationIssue> BuildWarnings(IEnumerable<ValidationIssue> issues) => issues.Where(i => i.Severity == IssueSeverity.Warning &&
        !(Scripting.ScriptHost.Current is null && i.Code is Scripting.ScriptIssueCodes.ComponentNotLoaded or VisualScripting.VisualScriptIssueCodes.UnknownBlock && (i.Code != VisualScripting.VisualScriptIssueCodes.UnknownBlock || i.Message.StartsWith("C# block", StringComparison.Ordinal)))).ToList();

    private async Task BuildCoreAsync(EditorSession session)
    {
        InspectorPanel.CommitPendingEdit();
        if (HasUnsavedChanges)
        {
            var answer = await Dialogs.Ask(this, "Build", "The project has unsaved changes. Builds use the saved files. Save first?", "Save and Build", "Build Saved Version", "Cancel");
            if (answer == "Cancel" || answer is null) return;
            if (answer == "Save and Build") Save();
        }
        var root = session.Project.RootPath;
        Bottom.SetBuildOutput("Building…", focus: true);
        var writer = new StringWriter();
        var host = Path.GetFileName(Environment.ProcessPath ?? "FrankensteinEngine.exe");
        var result = await Task.Run(() => GameBuilder.Build(root, AppContext.BaseDirectory, host, null, writer));
        foreach (var i in result.Issues.Where(i => i.Severity == IssueSeverity.Error)) writer.WriteLine(i);
        if (result.Success && BuildWarnings(result.Issues) is { Count: > 0 } warnings)
        {
            writer.WriteLine($"\nThe game was exported, but look at {(warnings.Count == 1 ? "this" : $"these {warnings.Count} things")} before you share it:");
            foreach (var i in warnings.Take(10)) writer.WriteLine(i);
            if (warnings.Count > 10) writer.WriteLine($"… and {warnings.Count - 10} more. Choose Project > Validate to see them all.");
        }
        Bottom.SetBuildOutput(writer.ToString(), focus: true);
        if (result.Success)
        {
            Log.Info("build", $"Build succeeded: {result.Executable}");
            TutorialEvent(Tutorial.FirstGameTutorial.Exported, session);
        }
        else { Log.Error("build", "Build failed. See Build Output and Problems."); Bottom.ShowProblems(result.Issues, focus: false); }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        // Ctrl+C on marked words, such as an id in the Inspector, copies the words.
        var inText = FocusManager?.GetFocusedElement() is TextBox || (ctrl && e.Key == Key.C && FocusManager?.GetFocusedElement() is SelectableTextBlock { SelectedText.Length: > 0 });
        bool Handle(Action a) { a(); e.Handled = true; return true; }
        if (Commands.IsVisible) return; // the command palette has the keyboard

        _ = (e.Key, ctrl, shift) switch
        {
            (Key.K, true, false) => Handle(ShowPalette),
            (Key.F11, _, _) => Handle(ToggleFullscreen),
            (Key.S, true, false) => Handle(Save),
            (Key.O, true, false) => Handle(() => _ = BrowseOpenProjectAsync()),
            (Key.N, true, true) => Handle(() => _ = NewProjectAsync()),
            (Key.F5, false, false) => Handle(Play),
            (Key.F5, true, false) => Handle(() => Play(fromFirst: true)),
            (Key.F5, false, true) => Handle(() => _ = _play.StopAsync()),
            (Key.F5, true, true) => Handle(() => _ = RestartAsync()),
            (Key.F6, _, _) => Handle(TogglePauseOrContinue),
            (Key.F8, false, false) when _play.State != PlayState.Stopped => Handle(ContinueGame),
            (Key.F10, false, false) when _play.State != PlayState.Stopped => Handle(StepBlock),
            (Key.F10, false, true) when _play.State != PlayState.Stopped => Handle(NextFrame),
            (Key.B, true, false) => Handle(() => _ = BuildAsync()),
            (Key.V, true, true) => Handle(ValidateProject),
            _ => false,
        };
        if (e.Handled || inText || _session is null || _showHome) return;
        if (_drawMode)
        {
            if (!_drawingWorkspace.Canvas.IsBusy)
                _ = (e.Key, ctrl, shift) switch
                {
                    (Key.Z, true, false) => Handle(UndoActive),
                    (Key.Y, true, false) or (Key.Z, true, true) => Handle(RedoActive),
                    _ => false, // the page has its own keys
                };
            return;
        }
        if (e.Source is IOwnsKeys && !ctrl) return; // such as Delete on a point of a curve
        if (Workspaces.SelectedItem == TabEffects || Workspaces.SelectedItem == TabAnimation)
        {
            _ = (e.Key, ctrl, shift) switch
            {
                (Key.Z, true, false) => Handle(UndoActive),
                (Key.Y, true, false) or (Key.Z, true, true) => Handle(RedoActive),
                _ => false, // nothing here may change the scene, which is not visible
            };
            return;
        }
        if (Workspaces.SelectedItem == TabBlocks)
        {
            _ = (e.Key, ctrl, shift) switch
            {
                (Key.Z, true, false) => Handle(_blocks.Undo),
                (Key.Y, true, false) or (Key.Z, true, true) => Handle(_blocks.Redo),
                (Key.X, true, false) => Handle(CutActive),
                (Key.C, true, false) => Handle(CopyActive),
                (Key.V, true, false) => Handle(PasteActive),
                (Key.D, true, false) => Handle(_blocks.DuplicateSelected),
                (Key.F9, false, false) => Handle(_blocks.ToggleBreakpointOnSelected),
                (Key.Delete, false, false) or (Key.Back, false, false) => Handle(_blocks.DeleteSelected),
                _ => false,
            };
            return;
        }
        _ = (e.Key, ctrl, shift) switch
        {
            (Key.Z, true, false) => Handle(_session.Undo),
            (Key.Y, true, false) or (Key.Z, true, true) => Handle(_session.Redo),
            (Key.X, true, false) => Handle(CutActive),
            (Key.C, true, false) => Handle(CopyActive),
            (Key.V, true, false) => Handle(PasteActive),
            (Key.D, true, false) => Handle(() => _session.Duplicate(_session.Selection)),
            (Key.Delete, false, false) => Handle(() => _session.Delete(_session.Selection)),
            (Key.A, true, false) => Handle(_session.SelectAll),
            (Key.W, false, false) => Handle(() => SetTool(SceneTool.Move)),
            (Key.E, false, false) => Handle(() => SetTool(SceneTool.Rotate)),
            (Key.R, false, false) => Handle(() => SetTool(SceneTool.Scale)),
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
        HomeHost.IsVisible = !has || _showHome;
        EditorRoot.IsVisible = has && !_showHome;
        UpdateRail();
        var dirty = HasUnsavedChanges;
        Title = has ? $"{_session!.Project.Name} - {_session.Scene.Name}{(dirty ? " *" : "")} - {EngineInfo.ProductName}" : EngineInfo.ProductName;

        foreach (var c in new Control[] { BtnSave, BtnUndo, BtnRedo, Btn2D, Btn3D, BtnValidate, BtnPlay })
            c.IsEnabled = has;
        if (!has) BtnPause.IsEnabled = BtnStop.IsEnabled = BtnRestart.IsEnabled = false;
        foreach (var m in new MenuItem[] { MenuSave, MenuExportProject, MenuRestore, MenuNewScene, MenuOpenScene, MenuShowFolder, MenuClose, MenuUndo, MenuRedo, MenuSelectAll,
                     MenuCreateEmpty, MenuCreateSprite, MenuCreate, MenuSettings, MenuInputMap, MenuValidate, MenuImport, MenuPlay, MenuPlayFirst, MenuPause, MenuStop, MenuRestart, MenuBuild, MenuOpenBuilds })
            m.IsEnabled = has;
        if (!has) { UpdateSelectionMenus(); PlayStatus.Text = ""; SetStatus("No project open"); StatusRight.Text = ""; return; }

        bool blocksActive = Workspaces.SelectedItem == TabBlocks, effectsActive = Workspaces.SelectedItem == TabEffects, animationActive = Workspaces.SelectedItem == TabAnimation, drawActive = Workspaces.SelectedItem == TabDrawing;
        EffectSettings.IsVisible = effectsActive;
        AnimationSettings.IsVisible = animationActive;
        Inspector.IsVisible = !effectsActive && !animationActive;
        _animationWorkspace.SetTarget(_session!.Selection.Count == 1 ? _session.Selected?.Name : null);
        _drawingWorkspace.SetTarget(_session.Selection.Count == 1 ? _session.Selected?.Name : null);
        var clip = _animationWorkspace.Selected;
        var drawing = _drawingWorkspace.Editor.Id;
        var effect = _effectWorkspace.Selected;
        SceneTools.IsVisible = Workspaces.SelectedItem == TabScene;
        UpdateSelectionMenus();
        BtnUndo.IsEnabled = MenuUndo.IsEnabled = blocksActive ? _blocks.CanUndo : effectsActive ? _effects.CanUndo(effect) : animationActive ? _animations.CanUndo(clip) : drawActive ? _drawings.CanUndo(drawing) : _session!.CanUndo;
        BtnRedo.IsEnabled = MenuRedo.IsEnabled = blocksActive ? _blocks.CanRedo : effectsActive ? _effects.CanRedo(effect) : animationActive ? _animations.CanRedo(clip) : drawActive ? _drawings.CanRedo(drawing) : _session!.CanRedo;
        ToolTip.SetTip(BtnUndo, drawActive && _drawings.UndoText(drawing) is { } step ? $"Undo {step} (Ctrl+Z)" : !blocksActive && !effectsActive && !animationActive && !drawActive && _session!.UndoDescription is { } u ? $"Undo {u} (Ctrl+Z)" : "Undo (Ctrl+Z)");
        ToolTip.SetTip(BtnRedo, !blocksActive && !effectsActive && !animationActive && !drawActive && _session!.RedoDescription is { } r ? $"Redo {r} (Ctrl+Y)" : "Redo (Ctrl+Y)");
        BtnSave.Opacity = dirty ? 1 : 0.6;

        var is2D = _session!.Scene.Dimension == SceneDimension.TwoD;
        Btn2D.IsChecked = is2D;
        Btn3D.IsChecked = !is2D;
        Btn2D.IsVisible = Btn3D.IsVisible = DimensionSeparator.IsVisible = _settings.AdvancedMode || !is2D;
        MenuRemoveDamage.IsVisible = blocksActive ? _blocks.HasDamage : _session.HasDamage;
        Viewport.Banner = _session.HasDamage ? "Parts of this scene are damaged and not shown. Saving keeps them in the file." : null;
        if (Viewport.IsVisible != is2D)
        {
            Viewport.IsVisible = is2D;
            Viewport3D.IsVisible = !is2D;
            Palette.IsVisible = is2D;
            if (!is2D) Viewport3D.ResetView();
        }
        if (is2D) Viewport.InvalidateVisual(); else Viewport3D.Invalidate();
        _uiWorkspace.Canvas.InvalidateVisual(); // the window size in the settings may have changed

        var state = _play.State;
        BtnPlay.IsEnabled = MenuPlay.IsEnabled = MenuPlayFirst.IsEnabled = state == PlayState.Stopped;
        BtnPause.IsEnabled = MenuPause.IsEnabled = state is PlayState.Playing or PlayState.Paused;
        BtnStop.IsEnabled = MenuStop.IsEnabled = state != PlayState.Stopped;
        BtnRestart.IsEnabled = MenuRestart.IsEnabled = state != PlayState.Stopped;
        BtnPause.Content = Icons.Make(state == PlayState.Paused ? Icons.Play : Icons.Pause);
        PlayStatus.Text = _debug.Paused is not null && state != PlayState.Stopped ? "❚❚ Paused at a block" : state switch
        {
            PlayState.Starting => "Starting game…",
            PlayState.Playing => "● Playing",
            PlayState.Paused => "❚❚ Paused",
            _ => "",
        };
        PlayStatus.Foreground = _debug.Paused is not null && state != PlayState.Stopped ? Tokens.Warning : state == PlayState.Playing ? Tokens.Success : state == PlayState.Paused ? Tokens.Warning : Tokens.Muted;
        StatusRight.Text = $"{_session.Project.Name}  ·  {_session.Project.GetScenePath(_session.Scene)}  ·  {_session.Scene.Objects.Count} {(_session.Scene.Objects.Count == 1 ? "object" : "objects")}";
        if (StatusText.Text is null or "No project open") SetStatus("Ready");
    }

    /// <summary>Chooses which handles the scene view shows.</summary>
    private void SetTool(SceneTool tool)
    {
        Viewport.Tool = Viewport3D.Tool = tool;
        BtnMove.IsChecked = MenuMove.IsChecked = tool == SceneTool.Move;
        BtnRotate.IsChecked = MenuRotate.IsChecked = tool == SceneTool.Rotate;
        BtnScale.IsChecked = MenuScale.IsChecked = tool == SceneTool.Scale;
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void UndoActive()
    {
        if (Workspaces.SelectedItem == TabBlocks) _blocks.Undo();
        else if (Workspaces.SelectedItem == TabEffects) _effects.Undo(_effectWorkspace.Selected);
        else if (Workspaces.SelectedItem == TabAnimation) _animations.Undo(_animationWorkspace.Selected);
        else if (Workspaces.SelectedItem == TabDrawing) _drawings.Undo(_drawingWorkspace.Editor.Id);
        else _session?.Undo();
    }

    private void RedoActive()
    {
        if (Workspaces.SelectedItem == TabBlocks) _blocks.Redo();
        else if (Workspaces.SelectedItem == TabEffects) _effects.Redo(_effectWorkspace.Selected);
        else if (Workspaces.SelectedItem == TabAnimation) _animations.Redo(_animationWorkspace.Selected);
        else if (Workspaces.SelectedItem == TabDrawing) _drawings.Redo(_drawingWorkspace.Editor.Id);
        else _session?.Redo();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        InspectorPanel.CommitPendingEdit();
        if (!_closingConfirmed && HasUnsavedChanges)
        {
            e.Cancel = true;
            if (await ConfirmDiscardAsync())
            {
                _closingConfirmed = true;
                Close();
            }
            return;
        }
        SaveDrafts(); // removes leftover drafts of edits that were undone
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

    /// <summary>The example projects that come with the editor. Without them the home screen hides the section.</summary>
    private static IReadOnlyList<string> FindSamples()
    {
        var examples = FindDocsFolder() is { } docs ? Path.Combine(Path.GetDirectoryName(docs)!, "examples") : null;
        if (examples is null || !Directory.Exists(examples)) return [];
        return Directory.GetDirectories(examples).Where(d => Directory.GetFiles(d, "*" + EngineInfo.ProjectExtension).Length == 1).Order().ToList();
    }

    /// <summary>The docs folder with the examples next to it: above the program in an installed editor, or in the source checkout.</summary>
    private static string? FindDocsFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var docs = Path.Combine(d.FullName, "docs");
            if (Directory.Exists(docs) && Directory.Exists(Path.Combine(d.FullName, "examples"))) return docs;
        }
        return null;
    }
}
