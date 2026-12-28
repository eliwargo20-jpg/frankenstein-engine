using System.Diagnostics;
using System.Globalization;
using Tessera.Benchmarks;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

// dotnet run -c Release --project tests/Tessera.Benchmarks [-- 2D|3D] [100,500,1000,5000] [mixed|still|scripts|bodies|animated|resting|search] [keep=<folder>]
// ... -- blocks: the memory each block throws away
// ... -- game=<project folder> [input=<scripted input, as for "tessera run">]: the memory a whole game throws away for each frame
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var dimensions = args.Where(a => a is "2D" or "3D").DefaultIfEmpty("").First() is { Length: > 0 } d ? new[] { d } : ["2D", "3D"];
var sizes = args.FirstOrDefault(a => char.IsDigit(a[0]) && a is not ("2D" or "3D"))?.Split(',').Select(int.Parse).ToArray() ?? [100, 500, 1000, 5000];
var what = args.FirstOrDefault(LargeScenes.Kinds.Contains) ?? LargeScenes.Mixed;
var keep = args.FirstOrDefault(a => a.StartsWith("keep=", StringComparison.Ordinal))?[5..];
_ = ComponentRegistry.Default;
var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "examples"))) root = root.Parent;
var sheet = Path.Combine(root!.FullName, "examples", "PlatformerDemo");

if (args.Contains("blocks"))
{
    var place = Path.Combine(Path.GetTempPath(), "blocks-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(place);
    try { BlockGarbage.Print(place); }
    finally { Directory.Delete(place, true); }
    return;
}

if (args.FirstOrDefault(a => a.StartsWith("game=", StringComparison.Ordinal)) is { } gameArgument)
{
    BlockGarbage.PrintGame(gameArgument[5..], args.FirstOrDefault(a => a.StartsWith("input=", StringComparison.Ordinal))?[6..]);
    return;
}

Console.WriteLine($"{what} scenes, {Environment.ProcessorCount} threads, .NET {Environment.Version}, {(IsDebug() ? "DEBUG build: use -c Release" : "Release")}");
Console.WriteLine("| Scene | Average frame | Median | 95 % below | Slowest | Components | Physics | Collect drawing | Garbage per frame | Load | Save | Memory | Processor |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
foreach (var dimension in dimensions)
    foreach (var size in sizes)
        Measure(dimension == "3D" ? SceneDimension.ThreeD : SceneDimension.TwoD, size);

static bool IsDebug()
{
#if DEBUG
    return true;
#else
    return false;
#endif
}

void Measure(SceneDimension dimension, int size)
{
    var folder = Path.Combine(keep ?? Path.GetTempPath(), $"large-{(dimension == SceneDimension.ThreeD ? "3D" : "2D")}-{size}" + (keep is null ? "-" + Guid.NewGuid().ToString("N") : ""));
    Directory.CreateDirectory(folder);
    try
    {
        var project = LargeScenes.Make(folder, dimension, size, what, sheet);
        var issues = new IssueList();
        project.LoadScene("large", issues); // the code is compiled by the first use
        var clock = Stopwatch.StartNew();
        const int Times = 3;
        for (int i = 0; i < Times; i++) project.LoadScene("large", issues);
        double load = clock.Elapsed.TotalMilliseconds / Times;
        var scene = project.LoadScene("large", issues)!;
        var serializer = new SceneSerializer();
        serializer.Serialize(scene);
        clock.Restart();
        for (int i = 0; i < Times; i++) serializer.Serialize(scene);
        double save = clock.Elapsed.TotalMilliseconds / Times;

        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues) ?? throw new InvalidOperationException(string.Join("\n", issues.Items));
        var keys = new InputState();
        using var run = new GameSession(game, GameLauncher.CreateServices(game.Project, game.Scene, keys));
        var flat = new RenderQueue2D();
        var deep = new RenderQueue3D();
        MeshLibrary? meshes = null;
        void Collect()
        {
            if (dimension == SceneDimension.TwoD) flat.Build(run.Scene);
            else deep.Build(run.Scene, game.Project.Assets, meshes ??= MeshLibrary.For(run.Services), MaterialLibrary.For(run.Services));
        }
        // Until everything lies still and the code is compiled, but not longer than a few seconds.
        clock.Restart();
        for (int i = 0; i < (what == LargeScenes.Resting ? 240 : 90) && clock.Elapsed.TotalSeconds < 6; i++) { run.Update(1f / 60); keys.NextFrame(); Collect(); }

        double components = 0, physics = 0, drawing = 0, slowest = 0;
        int frames = 0;
        var times = new List<double>(300);
        GC.Collect();
        long garbage = GC.GetAllocatedBytesForCurrentThread();
        var processor = Process.GetCurrentProcess();
        var used = processor.TotalProcessorTime;
        clock.Restart();
        while (frames < 300 && (frames < 20 || clock.Elapsed.TotalSeconds < 4))
        {
            long at = Stopwatch.GetTimestamp();
            run.Update(1f / 60);
            keys.NextFrame();
            long updated = Stopwatch.GetTimestamp();
            Collect();
            drawing += Stopwatch.GetElapsedTime(updated).TotalMilliseconds;
            components += run.Runner.ComponentsMs;
            physics += run.Runner.PhysicsMs;
            times.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            slowest = Math.Max(slowest, times[^1]);
            frames++;
        }
        double all = clock.Elapsed.TotalMilliseconds;
        processor.Refresh();
        double cpu = (processor.TotalProcessorTime - used).TotalMilliseconds / frames;
        times.Sort();
        garbage = GC.GetAllocatedBytesForCurrentThread() - garbage;
        long memory = GC.GetTotalMemory(true);
        Console.WriteLine($"| {(dimension == SceneDimension.ThreeD ? "3D" : "2D")}, {size:N0} | {all / frames:F2} ms | {times[frames / 2]:F2} ms | {times[Math.Min(frames - 1, frames * 95 / 100)]:F2} ms | {slowest:F1} ms | {components / frames:F2} ms | {physics / frames:F2} ms | {drawing / frames:F2} ms | {garbage / 1024.0 / frames:N0} KB | {load:F0} ms | {save:F0} ms | {memory / 1048576.0:F0} MB | {cpu:F2} ms |");
        GC.KeepAlive(run);
    }
    finally { if (keep is null) Directory.Delete(folder, true); }
}
