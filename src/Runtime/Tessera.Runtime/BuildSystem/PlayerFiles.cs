using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tessera.Runtime.BuildSystem;

/// <summary>
/// The files an exported game needs from the engine folder: the small player with what it uses, without the editor, the C# compiler
/// and the parts of .NET that nothing in the game refers to. The list comes from the player's own .deps.json, which the build writes.
/// A game with C# scripts gets all of .NET, because its scripts may use any of it.
/// </summary>
public sealed partial class PlayerFiles
{
    /// <summary>Name of the player's files in the engine folder, without the ending.</summary>
    public const string PlayerName = "FrankensteinPlayer";

    /// <summary>Only for debugging .NET itself, or used when a setting asks for it; exported games have no such setting.</summary>
    private static readonly string[] NeverNeeded = ["createdump", "mscordaccore", "mscordbi", "Microsoft.DiaSymReader.Native", "clrgc"];

    /// <summary>The compiler. Exported games have their C# scripts already compiled.</summary>
    private const string Compiler = "Microsoft.CodeAnalysis";

    /// <summary>Files to copy: where each is now, and where it goes in the game's folder.</summary>
    public required IReadOnlyList<(string Source, string Target)> Files { get; init; }
    /// <summary>The list of files .NET reads when the game starts, without those that were left out.</summary>
    public required string Dependencies { get; init; }
    /// <summary>The player's program file.</summary>
    public required string Executable { get; init; }

    /// <summary>Works out the files. Null when the folder has no player, such as that of the command line tool.</summary>
    /// <exception cref="InvalidDataException">The player is there, but something it needs is missing or damaged.</exception>
    public static PlayerFiles? Find(string engineDirectory, bool allOfDotNet)
    {
        var dependencies = Path.Combine(engineDirectory, PlayerName + ".deps.json");
        var executable = Path.Combine(engineDirectory, PlayerName + (OperatingSystem.IsWindows() ? ".exe" : ""));
        var settings = Path.Combine(engineDirectory, PlayerName + ".runtimeconfig.json");
        if (!File.Exists(dependencies) || !File.Exists(executable) || !File.Exists(settings)) return null;
        try { return Read(engineDirectory, dependencies, executable, settings, allOfDotNet); }
        catch (Exception ex) when (ex is JsonException or BadImageFormatException or InvalidOperationException or KeyNotFoundException or NullReferenceException)
        {
            throw new InvalidDataException($"The files of the game player are damaged ({ex.Message}). Install the engine again.", ex);
        }
    }

    private sealed record Item(JsonObject Group, string Key, string File, string Target, bool DotNet)
    {
        public string Name => Path.GetFileNameWithoutExtension(File);
    }

    private static PlayerFiles Read(string folder, string dependencies, string executable, string settings, bool allOfDotNet)
    {
        var root = JsonNode.Parse(File.ReadAllText(dependencies))!.AsObject();
        var libraries = root["targets"]![root["runtimeTarget"]!["name"]!.GetValue<string>()]!.AsObject();

        foreach (var gone in libraries.Select(l => l.Key).Where(k => k.StartsWith(Compiler, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            libraries.Remove(gone);
            (root["libraries"] as JsonObject)?.Remove(gone);
        }
        var items = new List<Item>();
        foreach (var (library, value) in libraries)
        {
            var about = value!.AsObject();
            if (about["dependencies"] is JsonObject needs)
                foreach (var gone in needs.Select(n => n.Key).Where(k => k.StartsWith(Compiler, StringComparison.OrdinalIgnoreCase)).ToList()) needs.Remove(gone);
            foreach (var kind in new[] { "runtime", "native", "runtimeTargets", "resources" })
                if (about[kind] is JsonObject group)
                    foreach (var (key, details) in group)
                        items.Add(Locate(folder, group, key, kind == "resources" ? details?["locale"]?.GetValue<string>() : null, library.StartsWith("runtimepack.", StringComparison.Ordinal)));
        }

        var kept = Needed(items, allOfDotNet);
        foreach (var item in items.Where(i => !kept.Contains(i))) item.Group.Remove(item.Key);

        var files = kept.Select(i => (i.File, i.Target)).ToList();
        files.Add((settings, Path.GetFileName(settings)));
        foreach (var license in Directory.Exists(Path.Combine(folder, "licenses")) ? Directory.GetFiles(Path.Combine(folder, "licenses")) : [])
            files.Add((license, Path.Combine("licenses", Path.GetFileName(license))));
        return new PlayerFiles
        {
            Files = files.DistinctBy(f => f.Item2, StringComparer.OrdinalIgnoreCase).ToList(),
            Dependencies = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            Executable = executable,
        };
    }

    /// <summary>An installed editor has all files next to each other; one that was only built keeps those for each system in "runtimes".</summary>
    private static Item Locate(string folder, JsonObject group, string key, string? locale, bool dotNet)
    {
        foreach (var target in new[] { locale is null ? Path.GetFileName(key) : Path.Combine(locale, Path.GetFileName(key)), key.Replace('/', Path.DirectorySeparatorChar) })
            if (File.Exists(Path.Combine(folder, target))) return new Item(group, key, Path.Combine(folder, target), target, dotNet);
        throw new InvalidDataException($"The engine's file '{Path.GetFileName(key)}' is missing. Install the engine again.");
    }

    private static HashSet<Item> Needed(List<Item> items, bool allOfDotNet)
    {
        var kept = items.Where(i => !i.DotNet).ToHashSet();
        var dotNet = items.Where(i => i.DotNet && !NeverNeeded.Any(n => i.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (allOfDotNet) { kept.UnionWith(dotNet); return kept; }

        var managed = dotNet.Where(i => IsManaged(i.File)).ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        using var search = new Search(managed.ToDictionary(m => m.Key, m => m.Value.File, StringComparer.OrdinalIgnoreCase));
        search.Add("System.Private.CoreLib");
        search.Add("System.Runtime");
        foreach (var own in kept.Where(i => IsManaged(i.File))) search.Read(own.File);
        search.Finish();
        kept.UnionWith(managed.Values.Where(i => search.Found.Contains(i.Name)));
        // Native helpers go with the .NET library that calls them. Everything else native is .NET itself.
        kept.UnionWith(dotNet.Where(i => !managed.ContainsKey(i.Name) &&
            (!(i.Name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || i.Name is "msquic") || search.NativeNames.Any(n => n.Contains(i.Name, StringComparison.OrdinalIgnoreCase)))));
        return kept;
    }

    private static bool IsManaged(string file)
    {
        if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return false;
        using var pe = new PEReader(File.OpenRead(file));
        return pe.HasMetadata;
    }

    /// <summary>Follows which .NET libraries are used, type by type: libraries such as "netstandard" only point to others, and pointing to one does not make it needed.</summary>
    private sealed partial class Search(Dictionary<string, string> dotNet) : IDisposable
    {
        private readonly Dictionary<string, (PEReader File, MetadataReader Data, Dictionary<(string, string), string> Forwards)> _open = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _read = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _todo = new();

        public HashSet<string> Found { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> NativeNames { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>This library is needed, with everything it uses.</summary>
        public void Add(string library)
        {
            if (!dotNet.ContainsKey(library)) return;
            Found.Add(library);
            if (_read.Add(library)) _todo.Enqueue(library);
        }

        public void Finish()
        {
            while (_todo.TryDequeue(out var next)) Read(Open(next).Data);
        }

        public void Read(string file)
        {
            using var pe = new PEReader(File.OpenRead(file));
            Read(pe.GetMetadataReader());
        }

        private void Read(MetadataReader data)
        {
            foreach (var handle in data.TypeReferences)
            {
                var type = data.GetTypeReference(handle);
                if (type.ResolutionScope.Kind == HandleKind.AssemblyReference)
                    Use(data.GetString(data.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name), (data.GetString(type.Namespace), data.GetString(type.Name)));
            }
            for (int i = 1; i <= data.GetTableRowCount(TableIndex.ModuleRef); i++)
                NativeNames.Add(data.GetString(data.GetModuleReference(MetadataTokens.ModuleReferenceHandle(i)).Name));
            // .NET also finds a few types by a text such as "Some.Type, System.Some.Library".
            for (var text = MetadataTokens.UserStringHandle(0); !(text = data.GetNextHandle(text)).IsNil;) ReadText(data.GetUserString(text));
            foreach (var handle in data.CustomAttributes) ReadText(Encoding.UTF8.GetString(data.GetBlobBytes(data.GetCustomAttribute(handle).Value)));
        }

        private void ReadText(string text)
        {
            if (!text.Contains(", ", StringComparison.Ordinal)) return;
            foreach (Match m in LibraryInText().Matches(text)) Add(m.Groups[1].Value);
        }

        [GeneratedRegex(@", ?((?:System|Microsoft)\.[A-Za-z0-9.]+)")]
        private static partial Regex LibraryInText();

        private void Use(string library, (string, string) type)
        {
            while (dotNet.ContainsKey(library))
            {
                Found.Add(library);
                if (!Open(library).Forwards.TryGetValue(type, out var next)) { Add(library); return; }
                library = next;
            }
        }

        private (PEReader File, MetadataReader Data, Dictionary<(string, string), string> Forwards) Open(string library)
        {
            if (_open.TryGetValue(library, out var known)) return known;
            var pe = new PEReader(ImmutableArray.Create(File.ReadAllBytes(dotNet[library])));
            var data = pe.GetMetadataReader();
            var forwards = new Dictionary<(string, string), string>();
            foreach (var handle in data.ExportedTypes)
                if (data.GetExportedType(handle) is { Implementation.Kind: HandleKind.AssemblyReference } type)
                    forwards[(data.GetString(type.Namespace), data.GetString(type.Name))] = data.GetString(data.GetAssemblyReference((AssemblyReferenceHandle)type.Implementation).Name);
            return _open[library] = (pe, data, forwards);
        }

        public void Dispose()
        {
            foreach (var o in _open.Values) o.File.Dispose();
        }
    }
}
