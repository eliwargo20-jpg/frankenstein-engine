using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>
/// The block scripts of a project (<c>VisualScripts/**/*.blocks.json</c>): loads, indexes (so <see cref="VisualScript.Script"/>
/// references validate like assets), compiles once and caches. Files are untrusted input: size limits apply, links are not
/// followed and paths must stay inside the project.
/// </summary>
public sealed class VisualScriptLibrary
{
    public const long MaxFileBytes = 4 * 1024 * 1024;
    public const int MaxFiles = 4096;

    private readonly Dictionary<string, BlockScriptDocument> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompiledBlockScript> _compiled = new(StringComparer.Ordinal);
    private readonly List<BlockScriptDocument> _all = new();

    /// <summary>Indexer registered with <see cref="AssetDatabase"/>: makes script ids resolvable as <see cref="AssetType.VisualScript"/> assets.</summary>
    public static readonly AssetDatabase.DocumentIndexer Indexer = IndexDocuments;

    public IReadOnlyList<BlockScriptDocument> All => _all;
    public BlockLibrary Blocks { get; init; } = BlockLibrary.Default;
    /// <summary>Loops that only calculate do their turns at once (the project's setting). Set it before the first script is compiled.</summary>
    public bool FastLoops { get; init; }

    public BlockScriptDocument? Get(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    /// <summary>Adds a document (e.g. built in code or by the editor). Returns false if its id is taken.</summary>
    public bool Add(BlockScriptDocument doc)
    {
        if (!_byId.TryAdd(doc.Id, doc)) return false;
        _all.Add(doc);
        _compiled.Remove(doc.Id);
        return true;
    }

    /// <summary>Compiled form of a script (cached). Null when no script has the id.</summary>
    public CompiledBlockScript? GetCompiled(string? id)
    {
        if (id is null) return null;
        lock (_compiled)
        {
            if (_compiled.TryGetValue(id, out var c)) return c;
            if (Get(id) is not { } doc) return null;
            c = BlockCompiler.Compile(doc, new IssueList(), Blocks, FastLoops);
            _compiled[id] = c;
            return c;
        }
    }

    /// <summary>Loads every script file of a project. Problems go to <paramref name="issues"/>; never throws.</summary>
    public static VisualScriptLibrary Load(string projectRoot, IssueList issues, bool fastLoops = false)
    {
        var lib = new VisualScriptLibrary { FastLoops = fastLoops };
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return lib; }
        var saved = issues.CurrentFile;
        foreach (var doc in Scan(root, issues))
        {
            if (lib.Add(doc)) continue;
            issues.CurrentFile = doc.RelativePath;
            issues.Error(VisualScriptIssueCodes.DuplicateScriptId, $"Block script id '{doc.Id}' is also used by '{lib.Get(doc.Id)!.RelativePath}'; this file is ignored.", "id",
                "Give each .blocks.json file a unique \"id\".");
        }
        issues.CurrentFile = saved;
        return lib;
    }

    /// <summary>The library registered as a runtime service, or one loaded from the project on first use.</summary>
    public static VisualScriptLibrary For(GameServices? game)
    {
        if (game is null) return new VisualScriptLibrary();
        var lib = game.Get<VisualScriptLibrary>();
        if (lib is null)
        {
            lib = game.ProjectRoot is { } root ? Load(root, new IssueList()) : new VisualScriptLibrary();
            game.Register(lib);
        }
        return lib;
    }

    /// <summary>Compiles every script of the project and reports the problems (file problems are reported by the indexer).</summary>
    public static void ValidateProject(GameProject project, IssueList issues)
    {
        var lib = Load(project.RootPath, new IssueList()); // file-level issues were already reported while indexing
        var saved = issues.CurrentFile;
        foreach (var doc in lib.All)
        {
            var c = lib.GetCompiled(doc.Id)!;
            issues.AddRange(c.Issues.Where(i => i.Code != VisualScriptIssueCodes.DamagedBlock)); // reading the file reported what is wrong
            issues.CurrentFile = doc.RelativePath;
            SceneNames.Validate(project, doc, lib.Blocks, issues);
            Audio.Sounds.Validate(project, doc, lib.Blocks, issues);
        }
        issues.CurrentFile = saved;
    }

    private static IEnumerable<AssetEntry> IndexDocuments(string projectRoot, IssueList issues)
    {
        var entries = new List<AssetEntry>();
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return entries; }
        var saved = issues.CurrentFile;
        foreach (var doc in Scan(root, issues))
        {
            var rel = doc.RelativePath!;
            entries.Add(new AssetEntry(doc.Id, AssetType.VisualScript, rel, Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)),
                new AssetMeta { Id = doc.Id, Type = AssetType.VisualScript }));
        }
        issues.CurrentFile = saved;
        return entries;
    }

    private static List<BlockScriptDocument> Scan(string root, IssueList issues)
    {
        var docs = new List<BlockScriptDocument>();
        var dir = ProjectPaths.ResolveInside(root, BlockScriptDocument.Folder);
        if (dir is null || !Directory.Exists(dir)) return docs;
        try
        {
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0)
            {
                issues.CurrentFile = BlockScriptDocument.Folder;
                issues.Error(IssueCodes.PathOutsideProject, $"The {BlockScriptDocument.Folder}/ folder is a symbolic link or junction, so its scripts are ignored.", null,
                    $"Replace the link with a real {BlockScriptDocument.Folder}/ folder inside the project.");
                return docs;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return docs; }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*.json", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 32,
                    AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
                })
                .Where(f => !Path.GetFileName(f).StartsWith('.') && !f.Contains(".tmp-", StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return docs; }

        foreach (var file in files)
        {
            var rel = ProjectPaths.ToRelative(root, file);
            issues.CurrentFile = rel;
            if (!file.EndsWith(BlockScriptDocument.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                issues.Warning(VisualScriptIssueCodes.FileNaming, $"JSON file in {BlockScriptDocument.Folder}/ is ignored because it does not end with '{BlockScriptDocument.FileExtension}'.", null,
                    $"Rename it to <Name>{BlockScriptDocument.FileExtension} if it is a block script.");
                continue;
            }
            if (docs.Count >= MaxFiles)
            {
                issues.Warning(VisualScriptIssueCodes.TooLarge, $"More than {MaxFiles} block scripts; the rest are ignored.", null, "Merge or delete unused scripts.");
                break;
            }
            string text;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxFileBytes)
                {
                    issues.Error(VisualScriptIssueCodes.FileUnreadable, $"Block script is {info.Length} bytes, larger than the {MaxFileBytes} byte limit; it is ignored.", null,
                        "Split it into several scripts.");
                    continue;
                }
                text = File.ReadAllText(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Error(VisualScriptIssueCodes.FileUnreadable, $"Block script could not be read: {ex.Message}", null, "Check that the file exists and is not locked.");
                continue;
            }
            var doc = BlockScriptDocument.Deserialize(text, issues);
            if (doc is null) continue;
            doc.RelativePath = rel;
            docs.Add(doc);
        }
        return docs;
    }
}
