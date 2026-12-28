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

namespace Tessera.Benchmarks;

/// <summary>
/// How much memory each block of the palette throws away each time it runs: every block once in a "forever", with its own start
/// inputs, in 50 objects. Blocks that end the game, the scene or their object can't be measured this way and are left out.
/// </summary>
internal static class BlockGarbage
{
    private const int Objects = 50, Frames = 40;
    private static readonly string[] Categories = [BlockCategories.Debug, BlockCategories.Saving];

    public static void Print(string folder)
    {
        var project = ProjectCreator.Create(folder, "Blocks", "blank");
        foreach (var s in project.Scenes.ToList()) File.Delete(project.FullPath(s.RelativePath));
        var none = Measure(project, null) ?? 0;
        Console.WriteLine($"An empty \"forever\": {none:F0} bytes for each object and frame. Blocks, without that:");
        Console.WriteLine("| Block | Bytes each time it runs |\n|---|---|");
        var rows = new List<(string Id, double Bytes)>();
        int left = 0;
        foreach (var d in BlockLibrary.Default.All.Where(d => (d.Evaluate ?? (object?)d.Execute) is not null))
        {
            if (!Categories.Contains(d.Category) && Measure(project, d) is { } bytes) rows.Add((d.Id, bytes - none));
            else left++;
        }
        foreach (var (id, bytes) in rows.Where(r => r.Bytes >= 1).OrderByDescending(r => r.Bytes).ThenBy(r => r.Id, StringComparer.Ordinal)) Console.WriteLine($"| {id} | {bytes:F0} |");
        Console.WriteLine($"\n{rows.Count(r => r.Bytes < 1)} of {rows.Count} blocks throw nothing away; {left} not measured.");
    }

    private static double? Measure(GameProject project, BlockDefinition? block)
    {
        var doc = new BlockScriptDocument { Id = "probe", Name = "Probe" };
        doc.Variables.Add(new BlockVariable { Name = "x" });
        var forever = new BlockNode("logic.forever");
        var body = forever.Branches[BlockLibrary.Default.Get("logic.forever")!.Branches[0]] = [];
        if (block is { IsExpression: true })
        {
            // "x" keeps the value, as in most games.
            var set = new BlockNode("variables.set");
            set.Inputs["variable"] = new BlockArg(BlockValue.Text("x"));
            set.Inputs["value"] = new BlockArg(new BlockNode(block.Id));
            body.Add(set);
        }
        else if (block is not null) body.Add(new BlockNode(block.Id));
        var stack = new BlockStack();
        stack.Body.Add(forever);
        doc.Scripts.Add(stack);
        SafeFile.WriteAllText(project.FullPath($"{BlockScriptDocument.Folder}/probe{BlockScriptDocument.FileExtension}"), doc.Serialize());

        bool deep = block?.Category == BlockCategories.Motion3D;
        var scene = new Scene("Probe", "probe") { Dimension = deep ? SceneDimension.ThreeD : SceneDimension.TwoD };
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        scene.CreateObject("Player").Tag = "Enemy";
        for (int i = 0; i < Objects; i++)
        {
            var o = scene.CreateObject($"Object {i}");
            o.Transform!.Position = new(i * 3, 0, 0);
            if (deep) { o.AddComponent(new Rendering3D.MeshRenderer()); o.AddComponent(new Physics3D.Rigidbody3D { GravityScale = 0 }); }
            else { o.AddComponent(new SpriteRenderer()); o.AddComponent(new Physics2D.Rigidbody2D { GravityScale = 0, CanSleep = false }); }
            o.AddComponent(new VisualScript { Script = new AssetRef("probe") });
        }
        project.SaveScene(scene);
        project.Settings.StartupScene = scene.Id;
        project.SaveSettings();

        var issues = new IssueList();
        var output = Console.Out;
        Console.SetOut(TextWriter.Null); // warnings of blocks that miss something are not of interest here
        try
        {
            if (GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues) is not { } game) return null;
            var keys = new InputState();
            using var run = new GameSession(game, GameLauncher.CreateServices(game.Project, game.Scene, keys));
            for (int i = 0; i < 20; i++) { run.Update(1f / 60); keys.NextFrame(); }
            var scripts = run.Scene.Objects.SelectMany(o => o.GetComponents<VisualScript>()).ToList();
            if (run.Scene.Id != "probe" || scripts.Count != Objects || scripts.Any(s => s.RunningCount != 1)) return null;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Frames; i++) { run.Update(1f / 60); keys.NextFrame(); }
            return (GC.GetAllocatedBytesForCurrentThread() - before) / (double)(Objects * Frames);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        finally { Console.SetOut(output); }
    }

    /// <summary>Plays a project without a window and prints how much memory it throws away for each frame.</summary>
    public static void PrintGame(string folder, string? input)
    {
        const int Warm = 900, Frames = 900;
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = folder }, issues) ?? throw new InvalidOperationException(string.Join("\n", issues.Items));
        var keys = new InputState();
        var script = SimulatedInputScript.Parse(input ?? "");
        var services = GameLauncher.CreateServices(game.Project, game.Scene, keys);
        var saves = Path.Combine(Path.GetTempPath(), "saves-" + Guid.NewGuid().ToString("N"));
        services.Register(new Saving.SaveStore(saves)); // never the player's own saved games
        using var run = new GameSession(game, services);
        long before = 0;
        int collections = 0;
        double components = 0;
        for (int i = 0; i < Warm + Frames; i++)
        {
            if (i == Warm) { before = GC.GetAllocatedBytesForCurrentThread(); collections = GC.CollectionCount(0); }
            script.Apply(keys, i);
            run.Update(1f / 60);
            keys.NextFrame();
            if (i >= Warm) components += run.Runner.ComponentsMs;
        }
        long garbage = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"{Path.GetFileName(folder.TrimEnd('/', '\\'))}: {garbage / 1024.0 / Frames:F1} KB for each frame, components {components / Frames:F2} ms, "
            + $"{run.Scene.Objects.Count(run.Scene.IsActiveInHierarchy)} active objects in {run.Scene.Name}, {GC.CollectionCount(0) - collections} collections in {Frames} frames");
        if (Directory.Exists(saves)) Directory.Delete(saves, true);
    }
}
