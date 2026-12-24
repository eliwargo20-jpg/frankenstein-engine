using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Projects;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Runtime.BuildSystem;

/// <summary>Result of a build.</summary>
public sealed record BuildResult(bool Success, string? OutputDirectory, string? Executable, IReadOnlyList<ValidationIssue> Issues);

/// <summary>
/// Packages a project into a runnable folder: the game player with what it needs (<see cref="PlayerFiles"/>; its executable gets the
/// game's name), the project data under "game/", and a manifest that makes the executable start the game. An engine folder without a
/// player, such as that of the command line tool, is copied whole, and its own executable plays the game.
/// A game needs the .NET 10 runtime unless the engine folder it is made from carries .NET itself, as the installed editor does.
/// </summary>
public static class GameBuilder
{
    /// <summary>Project folders that are copied into a build. Builds/ and .tessera/ are never copied.</summary>
    /// <summary>File name of a build's precompiled C# scripts, inside the build's game folder.</summary>
    public const string ScriptsAssemblyName = "GameScripts.dll";

    private static readonly string[] DataFolders = ["Scenes", "Objects", "Scripts", "VisualScripts", "Assets", "Animations", "UI", "Materials", "Effects", Prefabs.Prefab.Folder, "Settings"];

    /// <param name="projectPath">Project folder or .gameproj.</param>
    /// <param name="engineDirectory">Folder containing the host executable and engine DLLs (usually AppContext.BaseDirectory).</param>
    /// <param name="hostExecutableName">File name of the host executable in <paramref name="engineDirectory"/>.</param>
    /// <param name="outputDirectory">Target folder; defaults to "&lt;project&gt;/Builds/&lt;Name&gt;".</param>
    /// <param name="log">Progress output.</param>
    public static BuildResult Build(string projectPath, string engineDirectory, string hostExecutableName, string? outputDirectory, TextWriter log)
    {
        Scripting.ScriptingModule.Initialize();
        var report = ProjectValidator.Validate(projectPath);
        if (!report.IsValid)
        {
            log.WriteLine($"Build stopped: the project has {report.ErrorCount} error(s).");
            return new BuildResult(false, null, null, report.Issues);
        }
        var (project, _) = ProjectLoader.Open(projectPath);
        PlayerFiles? player;
        try { player = PlayerFiles.Find(engineDirectory, allOfDotNet: Scripting.ScriptDeclarations.Files(project!.RootPath).Count > 0); }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            log.WriteLine($"Build stopped: {ex.Message}");
            return new BuildResult(false, null, null, report.Issues);
        }
        var name = GameProject.SafeFileName(project!.Name).Replace(' ', '_');
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine(project.RootPath, "Builds", name));

        // Never delete arbitrary folders: only replace a previous build we created (identified by its manifest).
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
        {
            if (!File.Exists(Path.Combine(output, Game.GameLauncherManifest)))
            {
                log.WriteLine($"Build stopped: '{output}' exists and is not a previous Tessera build. Choose an empty output folder.");
                return new BuildResult(false, null, null, report.Issues);
            }
            Directory.Delete(output, recursive: true);
        }
        Directory.CreateDirectory(output);

        log.WriteLine($"Copying engine from {engineDirectory}");
        var hostBase = Path.GetFileNameWithoutExtension(hostExecutableName);
        if (player is not null)
        {
            hostBase = PlayerFiles.PlayerName;
            hostExecutableName = Path.GetFileName(player.Executable);
            foreach (var (source, target) in player.Files)
            {
                var dest = Path.Combine(output, target);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(source, dest, overwrite: true);
            }
            File.Copy(player.Executable, Path.Combine(output, name + Path.GetExtension(hostExecutableName)), overwrite: true);
            File.WriteAllText(Path.Combine(output, PlayerFiles.PlayerName + ".deps.json"), player.Dependencies);
        }
        else foreach (var file in Directory.EnumerateFiles(engineDirectory, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(engineDirectory, file);
            if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) continue;
            if (rel.Equals(GameLoop.GameLauncher.ManifestFileName, StringComparison.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(output, rel);
            if (rel.Equals(hostExecutableName, StringComparison.OrdinalIgnoreCase))
                dest = Path.Combine(output, name + Path.GetExtension(hostExecutableName));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }

        log.WriteLine("Copying project data");
        var gameDir = Path.Combine(output, "game");
        Directory.CreateDirectory(gameDir);
        File.Copy(project.ProjectFilePath, Path.Combine(gameDir, Path.GetFileName(project.ProjectFilePath)));
        foreach (var folder in GameProject.StandardFolders) Directory.CreateDirectory(Path.Combine(gameDir, folder));
        foreach (var folder in DataFolders)
        {
            var src = Path.Combine(project.RootPath, folder);
            if (!Directory.Exists(src)) continue;
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(gameDir, Path.GetRelativePath(project.RootPath, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
            }
        }

        // C# scripts are compiled now, so the game starts without compiling. (Validation above already stopped on errors.)
        var compilation = Scripting.ScriptCompiler.Compile(project.RootPath);
        if (compilation.HasScripts)
        {
            if (!compilation.Success)
            {
                log.WriteLine("Build stopped: the C# scripts do not compile.");
                return new BuildResult(false, null, null, report.Issues.Concat(compilation.Issues).ToList());
            }
            File.WriteAllBytes(Path.Combine(gameDir, ScriptsAssemblyName), compilation.Image!);
            log.WriteLine($"Compiled {compilation.Files.Count} C# script file(s) into game/{ScriptsAssemblyName}");
        }

        File.WriteAllText(Path.Combine(output, GameLoop.GameLauncher.ManifestFileName), Json.Format(new JsonObject
        {
            ["formatVersion"] = EngineInfo.FormatVersion,
            ["name"] = project.Name,
            ["engineVersion"] = EngineInfo.Version,
            ["host"] = hostBase,
            ["game"] = "game",
            ["builtUtc"] = DateTime.UtcNow.ToString("O"),
        }));
        var exe = Path.Combine(output, name + Path.GetExtension(hostExecutableName));
        log.WriteLine($"Build complete: {exe}");
        var size = new DirectoryInfo(output).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        log.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Size: {size / 1048576.0:0} MB"));
        return new BuildResult(true, output, exe, report.Issues);
    }

    /// <summary>Reads a build manifest and returns the absolute game data folder, or null if invalid.</summary>
    public static string? ReadManifestGameFolder(string manifestPath)
    {
        var issues = new IssueList();
        var root = Json.ParseObject(File.ReadAllText(manifestPath), issues);
        var rel = root?["game"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (rel is null) { Console.Error.WriteLine($"Invalid {GameLoop.GameLauncher.ManifestFileName}."); return null; }
        var dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        var full = ProjectPaths.ResolveInside(dir, rel);
        if (full is null) Console.Error.WriteLine($"{GameLoop.GameLauncher.ManifestFileName}: 'game' must be a folder inside the build.");
        return full;
    }

    private static class Game
    {
        public const string GameLauncherManifest = GameLoop.GameLauncher.ManifestFileName;
    }
}
