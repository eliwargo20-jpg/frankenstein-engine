using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>
/// A real project in a temporary folder. Everything goes through its files, like in the editor and the player: scripts and scenes are saved,
/// the project is opened again, and the game is prepared, checked and played from what is on the disk.
/// </summary>
public sealed class GameOnDisk : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private GameSession? _run;

    public GameOnDisk(SceneDimension dimension = SceneDimension.TwoD)
    {
        Project = ProjectCreator.Create(_tmp.Path, "Game", "blank");
        foreach (var s in Project.Scenes.ToList()) File.Delete(Project.FullPath(s.RelativePath));
        Project.RefreshScenes(new IssueList());
        Scene = NewScene("Main", dimension);
        Log.Logged += Hear;
    }

    public GameProject Project { get; private set; }
    /// <summary>The scene being made, before it is played.</summary>
    public Scene Scene { get; private set; }
    public InputState Keys { get; } = new();
    /// <summary>Warnings and errors of this test, in order.</summary>
    public List<string> Problems { get; } = [];
    public GameSession Run => _run ?? throw new InvalidOperationException("Not playing.");

    private void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning && Environment.CurrentManagedThreadId == _thread) Problems.Add(e.Message); }

    public static Scene NewScene(string name, SceneDimension dimension)
    {
        var scene = new Scene(name) { Dimension = dimension };
        var camera = scene.CreateObject("Main Camera");
        camera.AddComponent(new Camera { Projection = dimension == SceneDimension.ThreeD ? CameraProjection.Perspective : CameraProjection.Orthographic });
        camera.Transform!.Position = new(0, 0, 10);
        return scene;
    }

    public GameObject Object(string name, float x = 0, float y = 0, float z = 0, params Component[] components)
    {
        var o = Scene.CreateObject(name);
        o.Transform!.Position = new(x, y, z);
        foreach (var c in components) o.AddComponent(c);
        return o;
    }

    public string ScriptPath(string id) => Project.FullPath($"{BlockScriptDocument.Folder}/{id}{BlockScriptDocument.FileExtension}");

    public static BlockScriptDocument Parse(string id, string code)
    {
        var read = BlockCode.Parse($"script \"{id}\"\n{code}");
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = id;
        return read.Document;
    }

    public void Save(BlockScriptDocument doc) => SafeFile.WriteAllText(ScriptPath(doc.Id), doc.Serialize());
    public BlockScriptDocument Open(string id)
    {
        var issues = new IssueList();
        var doc = BlockScriptDocument.Deserialize(File.ReadAllText(ScriptPath(id)), issues);
        Assertions.NoErrors(issues.Items);
        return doc!;
    }

    /// <summary>Saves a script and puts it on an object.</summary>
    public VisualScript Script(GameObject o, string id, string code)
    {
        Save(Parse(id, code));
        return o.AddComponent(new VisualScript { Script = new AssetRef(id) });
    }

    /// <summary>Saves the scene, closes everything and opens the project from its files.</summary>
    public GameOnDisk SaveAndReopen()
    {
        Project.SaveScene(Scene);
        if (string.IsNullOrEmpty(Project.Settings.StartupScene) || Project.Scenes.All(s => s.Id != Project.Settings.StartupScene)) { Project.Settings.StartupScene = Scene.Id; Project.SaveSettings(); }
        var opened = ProjectLoader.Open(Project.RootPath);
        Assertions.NoErrors(opened.Issues.Items);
        Project = opened.Project!;
        var issues = new IssueList();
        Scene = Project.LoadScene(Scene.Id, issues)!;
        Assert.True(issues.Items.Count == 0, string.Join("\n", issues.Items));
        return this;
    }

    /// <summary>Saves and reopens, checks the project like the editor does before playing, and starts the game.</summary>
    public GameOnDisk Play()
    {
        SaveAndReopen();
        Stop();
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = Project.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        _run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, Keys));
        return this;
    }

    public GameOnDisk Frames(int count, Action? each = null, float perSecond = 60)
    {
        for (int i = 0; i < count; i++) { Run.Update(1f / perSecond); Keys.NextFrame(); each?.Invoke(); }
        return this;
    }

    public void Tap(Key key) { Keys.SetKey(key, true); Frames(1); Keys.SetKey(key, false); Frames(1); }
    public GameObject Get(string name) => Run.Scene.FindByName(name) ?? throw new InvalidOperationException($"No '{name}' in the running scene.");
    public System.Numerics.Vector3 At(string name) => Run.Scene.GetWorldMatrix(Get(name)).Translation;
    public BlockValue Value(string name, string variable) => Get(name).GetComponent<VisualScript>()!.GetVariable(variable);
    public double Number(string name, string variable) => Value(name, variable).AsNumber();

    /// <summary>Sends a message to all scripts, like the broadcast block.</summary>
    public void Send(string message) => BlockMessageBus.For(Run.Scene.Services!).Broadcast(message);

    public void Stop() { _run?.Runner.Shutdown(); _run?.Dispose(); _run = null; }
    public void Dispose() { Log.Logged -= Hear; Stop(); _tmp.Dispose(); }
}
