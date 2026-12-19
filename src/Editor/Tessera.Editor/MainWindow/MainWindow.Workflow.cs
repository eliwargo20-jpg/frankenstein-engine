using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;

namespace Tessera.Editor.MainWindow;

/// <summary>Navigation, modes and layouts, the command palette, portable packages, and draft autosave.</summary>
public partial class MainWindow
{
    /// <summary>Places the navigation rail can go. Every entry is a working tool; tools that don't exist yet are not listed.</summary>
    private enum Destination { Home, Scene, Logic, Code, Assets, Testing, Export, Settings }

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
        Add(Destination.Code, "Code", Icons.Code, "Write C# scripts.");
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
            case Destination.Code: Workspaces.SelectedItem = TabCode; break;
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
            : Workspaces.SelectedItem == TabCode ? Destination.Code : Destination.Scene;
        foreach (var (d, b) in _rail)
        {
            b.Classes.Set("selected", d == current);
            b.IsEnabled = _session is not null || d == Destination.Home;
        }
        _rail[Destination.Code].IsVisible = _settings.AdvancedMode || current == Destination.Code;
    }

    private void ShowBottom()
    {
        if (_settings.ShowBottomPanel) return;
        _settings.ShowBottomPanel = true;
        ApplyLayout();
    }

    // ================================================================================================ modes and layouts

    private void SetAdvanced(bool advanced)
    {
        _settings.AdvancedMode = advanced;
        if (!advanced && Workspaces.SelectedItem == TabCode) Workspaces.SelectedItem = TabScene;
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

    // ================================================================================================ command palette

    private void ShowPalette()
    {
        var list = new List<PaletteCommand>
        {
            new("New Project…", "Ctrl+Shift+N", () => _ = NewProjectAsync()),
            new("Open Project…", "Ctrl+O", () => _ = BrowseOpenProjectAsync()),
            new("Import Project…", "", () => _ = ImportProjectAsync()),
            new("Go to Home", "", () => Navigate(Destination.Home)),
            new("Full Screen", "F11", ToggleFullscreen),
            new(_settings.AdvancedMode ? "Turn Off Advanced Mode" : "Turn On Advanced Mode", "", () => SetAdvanced(!_settings.AdvancedMode)),
        };
        if (_session is { } session)
        {
            list.AddRange(
            [
                new("Save", "Ctrl+S", Save),
                new("Play", "F5", Play),
                new("Stop", "Shift+F5", () => _ = _play.StopAsync()),
                new("Select All Objects", "Ctrl+A", () => { Navigate(Destination.Scene); session.SelectAll(); }),
                new("Move Objects", "W", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Move); }),
                new("Rotate Objects", "E", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Rotate); }),
                new("Resize Objects", "R", () => { Navigate(Destination.Scene); SetTool(SceneEditor.SceneTool.Scale); }),
                new("Go to Scene", "", () => Navigate(Destination.Scene)),
                new("Go to Logic", "", () => Navigate(Destination.Logic)),
                new("Go to Assets", "", () => Navigate(Destination.Assets)),
                new("Check Project for Problems", "Ctrl+Shift+V", () => Navigate(Destination.Testing)),
                new("Build Game", "Ctrl+B", () => _ = BuildAsync()),
                new("Export Project Package…", "", () => _ = ExportPackageAsync()),
                new("Project Settings…", "", () => Navigate(Destination.Settings)),
                new("New Scene…", "", () => _ = NewSceneAsync()),
                new("Layout: Standard", "", () => SetLayout(true, true, true)),
                new("Layout: Focus", "", () => SetLayout(false, false, false)),
                new("Layout: Debugging", "", () => SetLayout(true, true, true, 380)),
                new("Close Project", "", () => _ = CloseProjectAsync()),
            ]);
            if (_settings.AdvancedMode) list.Add(new("Go to Code", "", () => Navigate(Destination.Code)));
            foreach (var t in Tessera.Editor.Hierarchy.ObjectTemplates.All)
                list.Add(new($"Create {t.Label}", "create", () => { Navigate(Destination.Scene); t.Create(session, session.Selected?.ParentId); }));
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
        var (project, issues) = ProjectLoader.Open(folder);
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
        var answer = await Dialogs.Ask(this, "Export",
            "Windows game: makes a folder with a game you can run without this editor. Players need the .NET 8 runtime.\n\n" +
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

    private bool HasUnsavedChanges => _session?.IsDirty == true || _blocks.IsDirty || _code.IsDirty;

    private void AutosaveAll()
    {
        _session?.AutosaveIfDirty();
        SaveDrafts();
    }

    /// <summary>Writes drafts of unsaved scripts and removes the drafts of scripts that were saved or reverted.</summary>
    private void SaveDrafts()
    {
        if (_session is null) return;
        try
        {
            var drafts = new DraftStore(_session.Project);
            _blocks.SaveDrafts(drafts);
            _code.SaveDrafts(drafts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("editor", $"Autosave of scripts failed: {ex.Message}"); }
    }

    private async Task OfferDraftsAsync()
    {
        if (_session is null) return;
        var store = new DraftStore(_session.Project);
        IReadOnlyList<Draft> drafts;
        try { drafts = store.Find(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("editor", $"Could not read autosaved scripts: {ex.Message}"); return; }
        if (drafts.Count == 0) return;
        var answer = await Dialogs.Ask(this, "Recover unsaved scripts?",
            $"These scripts have changes that were not saved (the editor may have closed unexpectedly):\n\n{string.Join("\n", drafts.Select(d => "• " + d.RelativePath))}\n\n" +
            "Recover them? Your saved files don't change until you save.", "Recover", "Discard");
        if (answer == "Discard") store.ClearAll();
        if (answer != "Recover") return;
        foreach (var d in drafts)
        {
            if (d.RelativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) _code.RestoreDraft(d);
            else if (!_blocks.RestoreDraft(d)) Log.Error("editor", $"The autosave of {d.RelativePath} is damaged. It was left in {EngineInfo.InternalFolder}/autosave/files.");
        }
        Log.Info("editor", $"Recovered {drafts.Count} script(s). Save to keep them.");
        UpdateState();
    }
}
