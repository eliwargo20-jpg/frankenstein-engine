using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor.Debugger;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.Tutorial;
using Tessera.VisualScripting;

namespace Tessera.Editor.MainWindow;

/// <summary>
/// "Make your first game": shows <see cref="FirstGameTutorial"/> in the guide bar and points at the real buttons and blocks.
/// It only looks at the project; every change is made by the person following it.
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _tutorialTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _tutorialPlayed;

    private void SetupTutorial()
    {
        MenuTutorial.Click += async (_, _) => await StartTutorialAsync();
        Guide.OpenRequested += async () => { if (_settings.TutorialProject is { } p) { if (IsTutorialOpen) Navigate(Destination.Scene); else await OpenProjectAsync(p); RefreshTutorial(); } };
        Guide.FolderRequested += () => { if (_settings.TutorialProject is { } p) OpenFolder(Path.Combine(Path.GetDirectoryName(p)!, "Builds")); };
        Guide.LeaveRequested += LeaveTutorial;
        // Scrolling, zooming and resizing move the things it points at, so it looks again a few times a second.
        _tutorialTimer.Tick += (_, _) => RefreshTutorial();
        Closed += (_, _) => _tutorialTimer.Stop();
        if (_settings.TutorialActive) _tutorialTimer.Start();
        Opened += (_, _) => RefreshTutorial();
    }

    private bool TutorialProjectExists => _settings.TutorialProject is { } p && File.Exists(p);
    private bool TutorialUnfinished => TutorialProjectExists && !_settings.TutorialDone.Contains(FirstGameTutorial.Exported);
    /// <summary>The next new project is the one the tutorial is about.</summary>
    private bool TutorialNeedsProject => _settings.TutorialActive && !TutorialProjectExists;
    private bool IsTutorial(EditorSession? session) =>
        session is not null && string.Equals(session.Project.ProjectFilePath, _settings.TutorialProject, StringComparison.OrdinalIgnoreCase);
    private bool IsTutorialOpen => IsTutorial(_session);

    private async Task StartTutorialAsync()
    {
        if (TutorialUnfinished)
        {
            var answer = await Dialogs.Ask(this, "Make your first game", $"You already started \"{Path.GetFileNameWithoutExtension(_settings.TutorialProject)}\". Go on with it, or start again with a new project? The old one stays on your computer.",
                "Go On", "Start Again", "Cancel");
            if (answer is null or "Cancel") return;
            if (answer == "Go On")
            {
                ShowTutorial();
                if (IsTutorialOpen) Navigate(Destination.Scene); else await OpenProjectAsync(_settings.TutorialProject!);
                RefreshTutorial();
                return;
            }
        }
        _settings.TutorialProject = null;
        _settings.TutorialDone.Clear();
        ShowTutorial();
        await NewProjectAsync("blank");
        RefreshTutorial();
    }

    private void ShowTutorial()
    {
        _settings.TutorialActive = true;
        if (!_settings.ShowLeftPanel) { _settings.ShowLeftPanel = true; ApplyLayout(); } // many steps use the Hierarchy list
        _settings.Save();
        _tutorialTimer.Start();
        RefreshRecent();
        RefreshTutorial();
    }

    private void LeaveTutorial()
    {
        _settings.TutorialActive = false;
        _settings.Save();
        _tutorialTimer.Stop();
        _blocks.SoughtBlock = null;
        Guide.IsVisible = false;
        Highlight.Show([]);
        RefreshRecent();
        SetStatus("You can go on with the tutorial from the home screen or the Help menu.");
    }

    private void UseForTutorial(string projectFile)
    {
        _settings.TutorialProject = projectFile;
        _settings.TutorialDone.Clear();
        _settings.Save();
    }

    /// <summary>"My First Game", or the same name with a number when there is such a project already.</summary>
    private static string FreeProjectName(string name)
    {
        var free = name;
        for (int n = 2; Directory.Exists(Path.Combine(ProjectsFolder, free)); n++) free = $"{name} {n}";
        return free;
    }

    // ================================================================================================ what happened

    private void TutorialEvent(string what, EditorSession? session)
    {
        if (!_settings.TutorialActive || !IsTutorial(session) || _settings.TutorialDone.Contains(what)) return;
        _settings.TutorialDone.Add(what);
        _settings.Save();
        RefreshTutorial();
    }

    private void TutorialPlayState(PlayState state)
    {
        if (state == PlayState.Playing) _tutorialPlayed = true;
        // The step "Try it out" is done after playing, not when a game fails to start, and only once there is something to try.
        if (state == PlayState.Stopped && _tutorialPlayed)
        {
            _tutorialPlayed = false;
            if (_settings.TutorialActive && FirstGameTutorial.IdAt(LookAtTutorial(done: false)) == "play") TutorialEvent(FirstGameTutorial.Moved, _session);
        }
        RefreshTutorial();
    }

    /// <summary>
    /// The object whose variables the game should report while the tutorial waits for the score to go up. The score belongs to the
    /// scene, so any object with a script reports it. A coin won't do: it is gone once it is collected.
    /// </summary>
    private string? TutorialWatch() => _settings.TutorialActive && IsTutorialOpen && FirstGameTutorial.IdAt(LookAtTutorial()) == "collect"
        ? _session!.Scene.Objects.FirstOrDefault(o => o.GetComponents<VisualScript>().Any() && o.Tag != "Coin")?.Id : null;

    private void TutorialWatched()
    {
        if (!_settings.TutorialActive || !IsTutorialOpen || _debug.WatchVariables.Count == 0) return;
        var up = _debug.WatchVariables.Any(v => string.Equals(v.Name, "score", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(v.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n > 0);
        if (up && FirstGameTutorial.IdAt(LookAtTutorial()) == "collect") TutorialEvent(FirstGameTutorial.Collected, _session);
    }

    // ================================================================================================ showing it

    private TutorialState LookAtTutorial(bool done = true)
    {
        var open = IsTutorialOpen;
        return new TutorialState
        {
            GameOpen = open,
            GameExists = TutorialProjectExists,
            Scene = open ? _session!.Scene : null,
            Selected = open && _session!.Selection.Count == 1 ? _session.Selected : null,
            Scripts = open ? _blocks.Documents : [],
            OpenScript = open ? _blocks.Current : null,
            Place = HomeHost.IsVisible ? TutorialPlace.Home : Workspaces.SelectedItem == TabScene ? TutorialPlace.Scene
                : Workspaces.SelectedItem == TabBlocks ? TutorialPlace.Logic : TutorialPlace.Other,
            Playing = done && _play.State != PlayState.Stopped,
            Building = _building,
            Done = _settings.TutorialDone,
        };
    }

    private void RefreshTutorial()
    {
        if (!_settings.TutorialActive || _blocks.Canvas.IsDragging || Viewport.IsDragging) return;
        var progress = FirstGameTutorial.At(LookAtTutorial());
        var block = progress.Hint?.Spots.FirstOrDefault(s => s.Kind == SpotKind.PaletteBlock)?.Id;
        _blocks.SoughtBlock = block;
        if (block is not null && _blocks.PalettePlace(block) is { Part: null } && BlockLibrary.Default.Get(block) is { } def)
            progress = progress with { Hint = progress.Hint! with { Text = $"Click {def.Category} to open that group of blocks. Then: {progress.Hint.Text}" } };
        Guide.Show(progress, canOpen: TutorialProjectExists && !IsTutorialOpen);
        Highlight.Show(Commands.IsVisible || progress.Hint is null ? [] : progress.Hint.Spots.Select(PlaceOf).OfType<Rect>().ToList());
    }

    /// <summary>The place of a spot in the window, or null while it can't be seen.</summary>
    private Rect? PlaceOf(TutorialSpot spot)
    {
        (Control? control, Rect? part) = spot.Kind switch
        {
            SpotKind.NewProject => (_home.NewButton, null),
            SpotKind.SceneTool => (_rail[Destination.Scene], null),
            SpotKind.LogicTool => (_rail[Destination.Logic], null),
            SpotKind.ExportTool => (_rail[Destination.Export], null),
            SpotKind.AddObject => (Hierarchy.AddButton, null),
            SpotKind.ObjectInList => (Hierarchy.RowOf(spot.Id!), null),
            SpotKind.ObjectInScene => (Viewport, InViewport(spot.Id!)),
            SpotKind.NewScript => (_blocks.NewScriptButton, null),
            SpotKind.AttachScript => (_blocks.AttachButton, null),
            SpotKind.ScriptBox => (_blocks.ScriptBox, null),
            SpotKind.MakeVariable => (_blocks.MakeVariableButton, null),
            SpotKind.Play => (BtnPlay, null),
            SpotKind.Stop => (BtnStop, null),
            SpotKind.PaletteBlock => _blocks.PalettePlace(spot.Id!) is { } p ? (p.Control, p.Part) : (null, null),
            SpotKind.Block => OnCanvas(_blocks.Canvas.PlaceOf(spot.Node!)),
            SpotKind.BlockSlot => OnCanvas(_blocks.Canvas.PlaceOf(spot.Node!, spot.Name)),
            SpotKind.InsideBlock => OnCanvas(_blocks.Canvas.DropPlaceOf(spot.Node!, spot.Name)),
            SpotKind.BelowBlock => OnCanvas(_blocks.Canvas.DropPlaceOf(spot.Node!)),
            _ => ((Control?)null, (Rect?)null),
        };
        if (control is null || !control.IsEffectivelyVisible) return null;
        var area = part ?? new Rect(control.Bounds.Size);
        // Only the part that isn't scrolled away or cut off.
        foreach (var c in control.GetSelfAndVisualAncestors().OfType<Control>())
        {
            if (c.ClipToBounds && control.TranslatePoint(default, c) is { } at) area = area.Intersect(new Rect(c.Bounds.Size).Translate(-(Avalonia.Vector)at));
            if (area.Width <= 0 || area.Height <= 0) return null;
        }
        return control.TranslatePoint(area.TopLeft, Highlight) is { } topLeft ? new Rect(topLeft, area.Size) : null;

        (Control?, Rect?) OnCanvas(Rect? r) => r is null ? (null, null) : (_blocks.Canvas, r);
        Rect? InViewport(string id) => _session?.Scene.Find(id) is { } o && _session.Scene.GetWorldMatrix(o).Translation is var t ? Viewport.PlaceOf(new Vector2(t.X, t.Y), 0.6f) : null;
    }
}
