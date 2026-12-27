using Tessera.Core;
using Tessera.Debugging;
using Tessera.Runtime.GameLoop;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Runtime.SceneRuntime;

/// <summary>
/// A running game: the scene that is played, and going from one scene to another. Between two frames the old scene is closed
/// (OnDestroy, sounds stop but the music goes on, saved values are written) and the next one starts from its file with a new physics world.
/// The player's input, saved values, loaded files and the variables of the whole game stay
/// (<see cref="GameServices.ForNextScene"/>). Independent of windowing, so tests run it headless.
/// </summary>
public sealed class GameSession : IDisposable
{
    private readonly PreparedGame _game;
    private long _updates, _fixedSteps;
    private double _gameTime;
    private bool _justLoaded;

    /// <param name="game">The project and the scene to start with.</param>
    /// <param name="services">From <see cref="GameLauncher.CreateServices"/>, for the game's first scene.</param>
    public GameSession(PreparedGame game, GameServices services)
    {
        _game = game;
        // A scene played from the editor may never have been saved.
        Scenes = new SceneChanger(game.Project.Scenes.Select(s => new SceneEntry(s.Id, s.Name)), new SceneEntry(game.Scene.Id, game.Scene.Name));
        services.Register(Scenes);
        Runner = new SceneRunner(game.Scene, services);
    }

    public SceneChanger Scenes { get; }
    /// <summary>Runs the current scene. Another one after every change.</summary>
    public SceneRunner Runner { get; private set; }
    public Scene Scene => Runner.Scene;
    public GameServices Services => Runner.Services;
    public long UpdateCount => _updates + Runner.UpdateCount;
    public long FixedStepCount => _fixedSteps + Runner.FixedStepCount;
    /// <summary>Game time over all scenes in seconds.</summary>
    public double GameTime => _gameTime + Runner.GameTime;

    /// <summary>Goes to another scene if one was asked for, then runs one frame.</summary>
    public void Update(float deltaTime)
    {
        if (!Runner.Paused)
        {
            // The time it took to load is not game time.
            if (_justLoaded) deltaTime = Math.Min(deltaTime, Services.Time.FixedDeltaTime);
            _justLoaded = false;
            if (Scenes.Advance(Math.Min(deltaTime, 0.25f)) is { } id) GoTo(id);
        }
        Runner.Update(deltaTime);
    }

    private void GoTo(string id)
    {
        var issues = new IssueList();
        Scene? next;
        try { next = _game.LoadScene(id, issues); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { issues.Error(IssueCodes.FileUnreadable, ex.Message); next = null; }
        if (next is null || issues.HasErrors)
        {
            var name = Scenes.Scenes.FirstOrDefault(s => s.Id == id)?.Name ?? id;
            foreach (var i in issues.Items.Where(i => i.Severity == IssueSeverity.Error)) Log.Error("scene", i.ToString());
            Log.Error("scene", $"The scene '{name}' has problems and can't be started, so '{Scene.Name}' goes on.");
            Scenes.Finished(loaded: false);
            return;
        }
        var old = Runner;
        (_updates, _fixedSteps, _gameTime) = (UpdateCount, FixedStepCount, GameTime);
        old.Shutdown(goesOn: true);
        var services = old.Services.ForNextScene();
        (services.Input as Input.IMouseLook)?.LockMouse(false); // the next scene may be a menu
        GameLauncher.CreateWorlds(services, _game.Project, next);
        FreeWorlds(old.Services);
        Runner = new SceneRunner(next, services) { MaxFixedStepsPerFrame = old.MaxFixedStepsPerFrame };
        Scenes.Finished(loaded: true);
        _justLoaded = true;
        Log.Info("scene", $"Now in scene '{next.Name}' ({next.Objects.Count} objects).");
    }

    public void Dispose() => FreeWorlds(Services);

    /// <summary>The physics worlds use memory that .NET doesn't clean up by itself.</summary>
    private static void FreeWorlds(GameServices services)
    {
        (services.Physics2D as IDisposable)?.Dispose();
        (services.Physics3D as IDisposable)?.Dispose();
    }
}
