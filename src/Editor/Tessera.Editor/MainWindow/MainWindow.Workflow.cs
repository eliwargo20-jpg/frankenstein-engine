using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Particles;
using Tessera.Projects;

namespace Tessera.Editor.MainWindow;

/// <summary>Navigation, modes and layouts, the command palette, portable packages, and draft autosave.</summary>
public partial class MainWindow
{
    /// <summary>Places the navigation rail can go. Every entry is a working tool; tools that don't exist yet are not listed.</summary>
    private enum Destination { Home, Scene, Logic, Ui, Drawing, Animation, Effects, Assets, Testing, Export, Settings }

    private readonly Dictionary<Destination, Button> _rail = new();

    private void SetupNavigation()
    {
        void Add(Destination d, string label, string icon, string tip)
        {
            var b = new Button
            {
                Classes = { "nav" },
                Content = new StackPanel
                {
                    Spacing = 5,
                    Children = { Icons.Make(icon, 18), new TextBlock { Text = label, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } },
                },
            };
            Avalonia.Automation.AutomationProperties.SetName(b, label);
            ToolTip.SetTip(b, tip);
            ToolTip.SetPlacement(b, PlacementMode.Right);
            b.Click += (_, _) => Navigate(d);
            _rail[d] = b;
            Rail.Children.Add(b);
        }

        Add(Destination.Home, "Home", Icons.Home, "Projects, templates and samples. Your open project stays open.");
        Add(Destination.Scene, "Scene", Icons.Scene, "Place and edit the objects in your game.");
        Add(Destination.Logic, "Logic", Icons.Logic, "Make things happen by snapping blocks together.");
        Add(Destination.Ui, "UI", Icons.Ui, "UI Designer: put buttons, texts, health bars and menus on the game screen.");
        Add(Destination.Drawing, "Draw", Icons.Draw, "Draw the pictures for your game, with shapes or pixels.");
        Add(Destination.Animation, "Animation", Icons.Animation, "Make characters move by showing pictures one after another.");
        Add(Destination.Effects, "Effects", Icons.Effects, "Fire, smoke, sparks and magic: make and change particle effects.");
        Add(Destination.Assets, "Assets", Icons.Assets, "Pictures, sounds and other files in your game.");
        Add(Destination.Testing, "Testing", Icons.Validate, "Check the whole project for problems.");
        Add(Destination.Export, "Export", Icons.Export, "Turn the project into a game, or pack it to share.");
        Add(Destination.Settings, "Settings", Icons.Settings, "Project name, game window and physics.");
    }

    private void Navigate(Destination destination)
    {
        if (_session is null && destination != Destination.Home) return;
        _showHome = destination == Destination.Home;
        switch (destination)
        {
            case Destination.Home: RefreshRecent(); break;
            case Destination.Scene: Workspaces.SelectedItem = TabScene; break;
            case Destination.Logic: Workspaces.SelectedItem = TabBlocks; break;
            case Destination.Ui: Workspaces.SelectedItem = TabUi; break;
            case Destination.Drawing: Workspaces.SelectedItem = TabDrawing; break;
            case Destination.Animation: Workspaces.SelectedItem = TabAnimation; break;
            case Destination.Effects: Workspaces.SelectedItem = TabEffects; break;
            case Destination.Assets: ShowBottom(); Bottom.ShowAssets(); break;
            case Destination.Testing: ShowBottom(); ValidateProject(); break;
            case Destination.Export: _ = ExportAsync(); break;
            case Destination.Settings: _ = EditSettingsAsync(); break;
        }
        UpdateState();
    }

    private void UpdateRail()
    {
        var current = _session is null || _showHome ? Destination.Home
            : Workspaces.SelectedItem == TabBlocks ? Destination.Logic
            : Workspaces.SelectedItem == TabUi ? Destination.Ui
            : Workspaces.SelectedItem == TabDrawing ? Destination.Drawing
            : Workspaces.SelectedItem == TabAnimation ? Destination.Animation
            : Workspaces.SelectedItem == TabEffects ? Destination.Effects
            : Destination.Scene;
        foreach (var (d, b) in _rail)
        {
            b.Classes.Set("selected", d == current);
            b.IsEnabled = _session is not null || d == Destination.Home;
        }
    }

    private void ShowBottom()
    {
        LeaveDraw();
        if (_settings.ShowBottomPanel) return;
        _settings.ShowBottomPanel = true;
        ApplyLayout();
    }

    // ================================================================================================ modes and layouts

    private void SetAdvanced(bool advanced)
    {
        _settings.AdvancedMode = advanced;
        ApplyMode();
        _settings.Save();
        UpdateState();
    }

    private void ApplyMode()
    {
        var advanced = _settings.AdvancedMode;
        BtnAdvanced.IsChecked = MenuAdvanced.IsChecked = advanced;
        BtnValidate.IsVisible = MenuInputMap.IsVisible = MenuShowColliders.IsVisible = advanced;
        _blocks.SetAdvanced(advanced);
    }

    private void SetLayout(bool left, bool right, bool bottom, double bottomHeight = 200)
    {
        (_settings.LeftPanelWidth, _settings.RightPanelWidth, _settings.BottomPanelHeight) = (260, 320, bottomHeight);
        (_settings.ShowLeftPanel, _settings.ShowRightPanel, _settings.ShowBottomPanel) = (left, right, bottom);
        ApplyLayout();
    }

    private void ToggleFullscreen() => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    // ================================================================================================ effects

    private void SetupEffects()
    {
        TabEffects.Content = _effectWorkspace;
        EffectSettings.Content = _effectWorkspace.Modules;
        Viewport.Effects = Inspector.Effects = _effects;
        Inspector.FindScript = id => _blocks.Documents.FirstOrDefault(d => d.Id == id);
        Inspector.EditEffectRequested += EditEffect;
        _effects.Changed += (_, _) => UpdateState();
        _effects.ListChanged += () => { if (!_reloadingEffects) Bottom.Assets.Refresh(rescan: false); UpdateState(); };
        _effectWorkspace.StateChanged += UpdateState;
        _effectWorkspace.AskName = name => Dialogs.Prompt(this, "Rename effect", "Name", name);
        _effectWorkspace.AskDelete = async e =>
        {
            var users = _effects.All.Where(o => o.Id != e.Id && o.UsedEffects.Contains(e.Id)).Select(o => $"effect '{o.Name}'")
                .Concat(_session!.Scene.Objects.Where(o => o.Components.OfType<ParticleSystem2D>().Any(p => p.Effect.Id == e.Id)).Select(o => $"object '{o.Name}'")).ToList();
            return await Dialogs.Ask(this, "Delete effect?", $"Delete '{e.Name}'? This can't be undone here, but a copy stays in the project's backup folder."
                + (users.Count == 0 ? "" : $"\n\nIt is used by {string.Join(", ", users.Take(8))}{(users.Count > 8 ? " and others" : "")} in the open scene and the project. They will show nothing.")
                + "\n\nOther scenes are not checked.", "Delete", "Cancel") == "Delete";
        };
        _effectWorkspace.AddToSceneRequested += e =>
        {
            if (_session is null) return;
            _session.CreateObject(e.Name, null, o => o.AddComponent(new ParticleSystem2D { Effect = new AssetRef(e.Id) }));
            Navigate(Destination.Scene);
        };
    }

    private void EditEffect(string id)
    {
        _effectWorkspace.Select(id);
        Navigate(Destination.Effects);
    }

    /// <summary>Effect files may have been added or removed. Unsaved changes are never replaced.</summary>
    private void ReloadEffects()
    {
        if (_effects.IsDirty) { _effectWorkspace.Preview.Canvas.ClearImages(); return; }
        _reloadingEffects = true; // the asset list asked for this and is being filled
        try
        {
            _effects.Attach(_session?.Project);
            _effectWorkspace.Reload();
        }
        finally { _reloadingEffects = false; }
    }

    private bool _reloadingEffects;

    // ================================================================================================ command palette

    private void ShowPalette()
    {
        var list = new List<PaletteCommand>
        {
            new("New Project…", "Ctrl+Shift+N", () => _ = NewProjectAsync()),
            new("Open Project…", "Ctrl+O", () => _ = BrowseOpenProjectAsync()),
            new("Import Project…", "", () => _ = ImportProjectAsync()),
            new("Go to Home", "", () => Navigate(Destination.Home)),
            new("Tutorial: Make Your First Game", "", () => _ = StartTutorialAsync()),
            new("Full Screen", "F11", ToggleFullscreen),
            new(_settings.AdvancedMode ? "Turn Off Advanced Mode" : "Turn On Advanced Mode", "", () => SetAdvanced(!_settings.AdvancedMode)),
        };
        if (_session is { } session)
        {
            list.AddRange(
            [
                new("Save", "Ctrl+S", Save),
                new("Play", "F5", Play),
                new("Play from the First Scene", "Ctrl+F5", () => Play(fromFirst: true)),
                new("Stop", "Shift+F5", () => _ = _play.StopAsync()),
                new("Cut", "Ctrl+X", CutActive),
                new("Copy", "Ctrl+C", CopyActive),
                new("Paste", "Ctrl+V", PasteActive),
                new("Select All Objects", "Ctrl+A", () => { Navigate(Destination.Scene); session.SelectAll(); }),
                new("Move Objects", "W", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Move); }),
                new("Rotate Objects", "E", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Rotate); }),
                new("Resize Objects", "R", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Scale); }),
                new("Go to Scene", "", () => Navigate(Destination.Scene)),
                new("Go to Logic", "", () => Navigate(Destination.Logic)),
                new("Go to UI Designer", "", () => Navigate(Destination.Ui)),
                new("Go to Draw", "", () => Navigate(Destination.Drawing)),
                new("Go to Animation", "", () => Navigate(Destination.Animation)),
                new("Go to Effects", "", () => Navigate(Destination.Effects)),
                new("Go to Assets", "", () => Navigate(Destination.Assets)),
                new("Check Project for Problems", "Ctrl+Shift+V", () => Navigate(Destination.Testing)),
                new("Show What Takes the Game's Time (Profiler)", "", ShowProfiler),
                new("Build Game", "Ctrl+B", () => _ = BuildAsync()),
                new("Restore a Backup…", "", () => _ = RestoreBackupAsync()),
                new("Delete This Script…", "", () => { Navigate(Destination.Logic); _ = _blocks.DeleteAsync(); }),
                new("Export Project Package…", "", () => _ = ExportPackageAsync()),
                new("Project Settings…", "", () => Navigate(Destination.Settings)),
                new("New Scene…", "", () => _ = NewSceneAsync()),
                new("Rename This Scene…", "", () => _ = RenameSceneAsync()),
                new("Duplicate This Scene", "", () => _ = DuplicateSceneAsync()),
                new("Layout: Standard", "", () => SetLayout(true, true, true)),
                new("Layout: Focus", "", () => SetLayout(false, false, false)),
                new("Layout: Debugging", "", () => SetLayout(true, true, true, 380)),
                new("Close Project", "", () => _ = CloseProjectAsync()),
            ]);
            foreach (var t in Tessera.Editor.Hierarchy.ObjectTemplates.All)
                list.Add(new($"Create {t.Label}", "create", () => { Navigate(t.Group is null or Tessera.Editor.Hierarchy.ObjectTemplates.Group3D ? Destination.Scene : Destination.Ui); t.Create(session, session.Selected?.ParentId); }));
            foreach (var c in _animations.All)
                list.Add(new(c.Name, "animation", () => EditAnimation(c.Id)));
            foreach (var d in _drawings.All)
                list.Add(new(d.Name, "drawing", () => EditDrawing(d.Id)));
            foreach (var e in _effects.All)
                list.Add(new(e.Name, "effect", () => EditEffect(e.Id)));
            foreach (var s in session.Project.Scenes.Where(s => s.Id != session.Scene.Id))
                list.Add(new($"Open Scene: {s.Name}", "scene", () => _ = OpenSceneAsync(s.Id)));
            foreach (var o in session.Scene.Objects)
                list.Add(new(o.Name, "object", () => { Navigate(Destination.Scene); session.Select(session.Scene.Find(o.Id)); }));
        }
        Commands.Show(list);
    }

    // ================================================================================================ packages and export

    private static string ProjectsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Frankenstein Projects");

    private static readonly FilePickerFileType PackageType = new("Frankenstein Engine package") { Patterns = ["*" + ProjectPackage.Extension] };

    private async Task ImportProjectAsync()
    {
        if (!await ConfirmDiscardAsync()) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import project package", AllowMultiple = false, FileTypeFilter = [PackageType] });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await ImportFromAsync(path);
    }

    private async Task ImportFromAsync(string package)
    {
        try
        {
            var project = await Task.Run(() => ProjectPackage.Import(package, ProjectsFolder));
            Log.Info("editor", $"Imported '{project.Name}' to {project.RootPath}");
            await OpenProjectAsync(project.ProjectFilePath, skipConfirm: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            await Dialogs.Ask(this, "Cannot import this project", ex.Message, "OK");
        }
    }

    /// <summary>Opens a copy of a sample, so the original stays as it was. It goes through the same path as a package.</summary>
    private async Task OpenSampleAsync(string folder)
    {
        if (!await ConfirmDiscardAsync()) return;
        var opened = ProjectLoader.Open(folder);
        var (project, issues) = opened;
        if (opened.NewerFiles.Count > 0) { await AskToUpdateAsync(project?.Name ?? Path.GetFileName(folder), opened); return; }
        if (project is null) { await Dialogs.Ask(this, "Cannot open sample", string.Join("\n", issues.Items), "OK"); return; }
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ProjectPackage.Extension);
        try
        {
            await Task.Run(() => ProjectPackage.Export(project, temp));
            await ImportFromAsync(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Dialogs.Ask(this, "Cannot open sample", ex.Message, "OK"); }
        finally { try { File.Delete(temp); } catch (IOException) { } }
    }

    private async Task ExportPackageAsync()
    {
        if (_session is null || !await SaveBeforeExportAsync()) return;
        var project = _session.Project;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export project package",
            SuggestedFileName = GameProject.SafeFileName(project.Name) + ProjectPackage.Extension,
            DefaultExtension = ProjectPackage.Extension.TrimStart('.'),
            FileTypeChoices = [PackageType],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            var count = await Task.Run(() => ProjectPackage.Export(project, path));
            Log.Info("editor", $"Exported {count} files to {path}");
            SetStatus($"Exported {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Dialogs.Ask(this, "Cannot export the project", ex.Message, "OK"); }
    }

    /// <summary>Packages contain the saved files, so unsaved work must be saved first. Returns false if the user cancelled.</summary>
    private async Task<bool> SaveBeforeExportAsync()
    {
        if (_session is null) return false;
        if (!HasUnsavedChanges) return true;
        if (await Dialogs.Ask(this, "Save first?", "The project has unsaved changes. They must be saved to be included.", "Save and Continue", "Cancel") != "Save and Continue") return false;
        Save();
        return !HasUnsavedChanges;
    }

    private async Task ExportAsync()
    {
        // The installed editor carries .NET, and a game is a copy of its program files, so then nothing else is needed.
        var carriesDotNet = File.Exists(Path.Combine(AppContext.BaseDirectory, "coreclr.dll"));
        var answer = await Dialogs.Ask(this, "Export",
            "Windows game: makes a folder with a game you can run without this editor. " + (carriesDotNet ? "It has everything it needs inside." : $"Players need the .NET {Environment.Version.Major} runtime.") + "\n\n" +
            $"Project package: one {ProjectPackage.Extension} file with the whole editable project, for backups or sharing.\n\n" +
            "Other platforms are not available yet.", "Windows Game", "Project Package…", "Cancel");
        if (answer == "Windows Game") { ShowBottom(); await BuildAsync(); }
        else if (answer == "Project Package…") await ExportPackageAsync();
    }

    private async Task EditSettingsAsync()
    {
        if (_session is null || !await Dialogs.ProjectSettings(this, _session.Project)) return;
        Log.Info("editor", "Project settings saved.");
        Viewport.InvalidateVisual();
        UpdateState();
    }

    // ================================================================================================ autosave and drafts

    private bool HasUnsavedChanges => _session?.IsDirty == true || _blocks.IsDirty || _effects.IsDirty || _animations.IsDirty || _drawings.IsDirty;

    private void AutosaveAll()
    {
        _session?.AutosaveIfDirty();
        SaveDrafts();
    }

    /// <summary>Writes drafts of unsaved scripts, effects, animations and drawings and removes the drafts of those that were saved or reverted.</summary>
    private void SaveDrafts()
    {
        if (_session is null) return;
        try
        {
            var drafts = new DraftStore(_session.Project);
            _blocks.SaveDrafts(drafts);
            _effects.SaveDrafts(drafts);
            _animations.SaveDrafts(drafts);
            _drawings.SaveDrafts(drafts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("editor", $"Autosave of scripts, effects, animations and drawings failed: {ex.Message}"); }
    }

    private async Task OfferDraftsAsync()
    {
        if (_session is null) return;
        var store = new DraftStore(_session.Project);
        IReadOnlyList<Draft> drafts;
        try { drafts = store.Find(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("editor", $"Could not read autosaved scripts: {ex.Message}"); return; }
        if (drafts.Count == 0) return;
        var answer = await Dialogs.Ask(this, "Recover unsaved files?",
            $"These files have changes that were not saved (the editor may have closed unexpectedly):\n\n{string.Join("\n", drafts.Select(d => "• " + d.RelativePath))}\n\n" +
            "Recover them? Your saved files don't change until you save.", "Recover", "Discard");
        if (answer == "Discard") store.ClearAll();
        if (answer != "Recover") return;
        foreach (var d in drafts)
        {
            if (d.RelativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                Log.Warn("editor", $"{d.RelativePath} is a C# file, and C# is no longer edited in the editor. Its unsaved text was left in {EngineInfo.InternalFolder}/autosave/files.");
            else if (!(d.RelativePath.EndsWith(ParticleEffect.FileExtension, StringComparison.OrdinalIgnoreCase) ? _effects.RestoreDraft(d)
                : d.RelativePath.EndsWith(Tessera.Animation.AnimationClip.FileExtension, StringComparison.OrdinalIgnoreCase) ? _animations.RestoreDraft(d)
                : d.RelativePath.EndsWith(Tessera.Drawings.Drawing.FileExtension, StringComparison.OrdinalIgnoreCase) ? _drawings.RestoreDraft(d) : _blocks.RestoreDraft(d))) Log.Error("editor", $"The autosave of {d.RelativePath} is damaged. It was left in {EngineInfo.InternalFolder}/autosave/files.");
        }
        Log.Info("editor", $"Recovered {drafts.Count} file(s). Save to keep them.");
        UpdateState();
    }
}
