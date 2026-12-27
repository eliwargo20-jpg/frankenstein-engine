using System.Diagnostics;
using System.Text.Json.Nodes;
using Tessera.Projects;
using Tessera.Runtime.BuildSystem;
using Tessera.Runtime.GameLoop;
using Xunit;

namespace Tessera.Editor.Tests;

/// <summary>Exported games get the small player, without the editor and without what they don't need.</summary>
public sealed class ExportedPlayerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-tests", Guid.NewGuid().ToString("N")[..10]);
    private static readonly string Framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    public ExportedPlayerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    private static IEnumerable<string> Listed(string dependencies)
    {
        var root = JsonNode.Parse(dependencies)!;
        foreach (var (_, about) in root["targets"]![root["runtimeTarget"]!["name"]!.GetValue<string>()]!.AsObject())
            foreach (var kind in new[] { "runtime", "native", "runtimeTargets", "resources" })
                foreach (var (key, _) in about![kind] as JsonObject ?? [])
                    yield return Path.GetFileName(key);
    }

    [Fact]
    public void AnExport_HasThePlayerWithoutTheEditorAndCompiler_AndItStarts()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        var log = new StringWriter();
        var result = GameBuilder.Build(project.RootPath, AppContext.BaseDirectory, "FrankensteinEngine.exe", null, log);
        Assert.True(result.Success, log.ToString());
        var files = Directory.GetFiles(result.OutputDirectory!, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Tessera.Runtime.dll", files);
        // The notices of all libraries go along, so only programs count.
        Assert.DoesNotContain(files.Where(f => Path.GetExtension(f) is ".dll" or ".exe" or ".so" or ".json"), f => f.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase) || f.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)
            || f.Contains("Skia", StringComparison.OrdinalIgnoreCase) || f.StartsWith("FrankensteinEngine", StringComparison.OrdinalIgnoreCase));
        var dependencies = File.ReadAllText(Path.Combine(result.OutputDirectory!, PlayerFiles.PlayerName + ".deps.json"));
        Assert.All(Listed(dependencies), f => Assert.Contains(f, files)); // .NET doesn't start a program with a listed file missing

        // It plays its game also when a shop or a shortcut starts it with words of its own. (The game is damaged, so no window opens.)
        var manifest = Path.Combine(result.OutputDirectory!, GameLauncher.ManifestFileName);
        var good = File.ReadAllText(manifest);
        File.WriteAllText(manifest, "{}");
        var withWords = new ProcessStartInfo(result.Executable!) { RedirectStandardError = true, UseShellExecute = false, ArgumentList = { "-fullscreen", "something" } };
        withWords.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Framework, "..", "..", ".."));
        using (var game = Process.Start(withWords)!)
        {
            var words = game.StandardError.ReadToEndAsync();
            Assert.True(game.WaitForExit(30_000));
            Assert.Contains("Invalid game.manifest.json", words.Result);
        }
        File.WriteAllText(manifest, good);

        // Without its game it says so and ends, which shows that it starts with these files.
        File.Delete(Path.Combine(result.OutputDirectory!, GameLauncher.ManifestFileName));
        var start = new ProcessStartInfo(result.Executable!) { RedirectStandardError = true, UseShellExecute = false };
        start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(Framework, "..", "..", ".."));
        using var player = Process.Start(start)!;
        var said = player.StandardError.ReadToEndAsync();
        Assert.True(player.WaitForExit(30_000));
        Assert.Contains("There is no game next to this program", said.Result);
        Assert.Equal(ExitCodes.Usage, player.ExitCode);
    }

    /// <summary>An installed engine has .NET with it. Here it is put together from the .NET that runs the tests.</summary>
    [Fact]
    public void AGameWithoutScripts_GetsOnlyThePartsOfDotNetItUses()
    {
        var engine = Path.Combine(_dir, "engine");
        Directory.CreateDirectory(engine);
        foreach (var f in Directory.GetFiles(Framework)) File.Copy(f, Path.Combine(engine, Path.GetFileName(f)));
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory)) if (!File.Exists(Path.Combine(engine, Path.GetFileName(f)))) File.Copy(f, Path.Combine(engine, Path.GetFileName(f)));
        CopyFolder(Path.Combine(AppContext.BaseDirectory, "runtimes"), Path.Combine(engine, "runtimes"));
        var list = Path.Combine(engine, PlayerFiles.PlayerName + ".deps.json");
        var root = JsonNode.Parse(File.ReadAllText(list))!;
        JsonObject Group(bool managed) => new(Directory.GetFiles(Framework).Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".so", StringComparison.Ordinal))
            .Where(f => IsManaged(f) == managed).Select(f => KeyValuePair.Create<string, JsonNode?>(Path.GetFileName(f), new JsonObject())));
        root["targets"]![root["runtimeTarget"]!["name"]!.GetValue<string>()]!["runtimepack.Test/1.0.0"] = new JsonObject { ["runtime"] = Group(true), ["native"] = Group(false) };
        File.WriteAllText(list, root.ToJsonString());

        var some = PlayerFiles.Find(engine, allOfDotNet: false)!;
        var all = PlayerFiles.Find(engine, allOfDotNet: true)!;
        var names = some.Files.Select(f => Path.GetFileNameWithoutExtension(f.Target)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("System.Private.CoreLib", names);
        Assert.Contains("System.Text.Json", names);
        Assert.Contains("netstandard", names); // NVorbis and others are made for it
        Assert.DoesNotContain("System.Private.DataContractSerialization", names);
        Assert.DoesNotContain("Microsoft.VisualBasic.Core", names);
        Assert.DoesNotContain(names, n => n.StartsWith("mscordbi", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(all.Files, f => f.Target == "System.Private.DataContractSerialization.dll"); // C# scripts may use anything
        Assert.All(some.Files, f => Assert.True(File.Exists(f.Source)));
        Assert.All(Listed(some.Dependencies), f => Assert.Contains(some.Files, k => Path.GetFileName(k.Target) == f));
        Assert.DoesNotContain("System.Private.DataContractSerialization.dll", Listed(some.Dependencies));

        Assert.Contains("Jitter2", names); // 3D physics

        File.Delete(Path.Combine(engine, "Box2D.NET.dll"));
        Assert.Contains("Box2D.NET.dll", Assert.Throws<InvalidDataException>(() => PlayerFiles.Find(engine, allOfDotNet: false)).Message);
    }

    private static bool IsManaged(string file)
    {
        try { System.Reflection.AssemblyName.GetAssemblyName(file); return true; }
        catch (BadImageFormatException) { return false; }
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var f in Directory.Exists(from) ? Directory.GetFiles(from, "*", SearchOption.AllDirectories) : [])
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(f, target);
        }
    }
}
