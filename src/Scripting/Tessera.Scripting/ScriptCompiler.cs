using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Tessera.Validation;

namespace Tessera.Scripting;

/// <summary>Result of compiling a project's C# scripts. Compiling never runs project code.</summary>
public sealed class ScriptCompilation
{
    internal ScriptCompilation(string sourceHash, IReadOnlyList<string> files, byte[]? image, byte[]? pdb, IReadOnlyList<ValidationIssue> issues)
    {
        SourceHash = sourceHash;
        Files = files;
        Image = image;
        Pdb = pdb;
        Issues = issues;
    }

    /// <summary>SHA-256 over the script paths and contents (identifies what was compiled).</summary>
    public string SourceHash { get; }
    /// <summary>Project-relative paths of the compiled files.</summary>
    public IReadOnlyList<string> Files { get; }
    /// <summary>The assembly, or null when compilation failed or there are no scripts.</summary>
    public byte[]? Image { get; }
    public byte[]? Pdb { get; }
    /// <summary>Compiler errors (TS1901) and warnings (TS1902), with file and "line N, column M".</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }
    public bool Success => Image is not null;
    public bool HasScripts => Files.Count > 0;
}

/// <summary>
/// Compiles <c>Scripts/**/*.cs</c> with Roslyn against the .NET runtime and Tessera.Engine. Common namespaces are imported
/// automatically (see <see cref="GlobalUsings"/>). The last result is cached by source hash, so validating and running the
/// same sources compiles once.
/// </summary>
public static class ScriptCompiler
{
    public const int MaxReportedIssues = 200;

    /// <summary>Namespaces every script can use without a using directive.</summary>
    public static readonly string[] GlobalUsings =
    [
        "System", "System.Collections.Generic", "System.Linq", "System.Numerics",
        "Tessera.Core", "Tessera.Debugging", "Tessera.EntityComponentSystem", "Tessera.Input", "Tessera.Physics2D",
        "Tessera.SceneManagement", "Tessera.Scripting", "Tessera.VisualScripting",
    ];

    private static readonly object CacheLock = new();
    private static ScriptCompilation? _cache;
    private static IReadOnlyList<MetadataReference>? _references;

    /// <summary>Compiles the project's scripts. Problems are in the result's issues; never throws for bad sources.</summary>
    public static ScriptCompilation Compile(string projectRoot)
    {
        var files = ScriptDeclarations.Files(projectRoot);
        var issues = new List<ValidationIssue>();
        var sources = new List<(string Rel, string Text)>();
        foreach (var (rel, full) in files)
        {
            try
            {
                if (new FileInfo(full).Length > ScriptDeclarations.MaxFileBytes)
                {
                    issues.Add(new ValidationIssue(IssueSeverity.Error, ScriptIssueCodes.TooLarge, $"Script is larger than {ScriptDeclarations.MaxFileBytes / 1024} KB.", rel, null, "Split it into several files."));
                    continue;
                }
                sources.Add((rel, File.ReadAllText(full)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, ScriptIssueCodes.LoadFailed, $"Cannot read script: {ex.Message}", rel));
            }
        }
        if (files.Count >= ScriptDeclarations.MaxFiles)
            issues.Add(new ValidationIssue(IssueSeverity.Warning, ScriptIssueCodes.TooLarge, $"Only the first {ScriptDeclarations.MaxFiles} script files are compiled.", ScriptDeclarations.Folder));
        return CompileSources(sources, issues);
    }

    /// <summary>Compiles in-memory sources (project-relative path, text). Used by <see cref="Compile"/>, the editor and tests.</summary>
    public static ScriptCompilation CompileSources(IReadOnlyList<(string Rel, string Text)> sources, List<ValidationIssue>? preIssues = null)
    {
        var hash = Hash(sources);
        var issues = preIssues ?? new List<ValidationIssue>();
        lock (CacheLock)
            if (_cache is { } c && c.SourceHash == hash && issues.Count == 0) return c;

        var rels = sources.Select(s => s.Rel).ToList();
        if (sources.Count == 0)
            return new ScriptCompilation(hash, rels, null, null, issues);

        // The oldest version that can use the libraries of .NET 10. Newer ones can give code of existing games another meaning.
        var parse = new CSharpParseOptions(LanguageVersion.CSharp13);
        var trees = new List<SyntaxTree>
        {
            CSharpSyntaxTree.ParseText(SourceText.From(string.Concat(GlobalUsings.Select(u => $"global using {u};\n")), Encoding.UTF8), parse, path: "<global usings>"),
        };
        foreach (var (rel, text) in sources)
            trees.Add(CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), parse, path: rel));

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable,
            deterministic: true, concurrentBuild: true)
            .WithSpecificDiagnosticOptions(new Dictionary<string, ReportDiagnostic>
            {
                ["CS8019"] = ReportDiagnostic.Suppress, // unnecessary using
                ["CS1591"] = ReportDiagnostic.Suppress,
            });
        var name = "Tessera.GameScripts." + hash[..12];
        var compilation = CSharpCompilation.Create(name, trees, References(), options);

        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var emit = compilation.Emit(pe, pdb, options: new Microsoft.CodeAnalysis.Emit.EmitOptions(debugInformationFormat: Microsoft.CodeAnalysis.Emit.DebugInformationFormat.PortablePdb));
        int reported = 0;
        foreach (var d in emit.Diagnostics.OrderByDescending(d => d.Severity).ThenBy(d => d.Location.SourceTree?.FilePath).ThenBy(d => d.Location.SourceSpan.Start))
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning)) continue;
            if (reported++ >= MaxReportedIssues) break;
            issues.Add(ToIssue(d));
        }
        var result = new ScriptCompilation(hash, rels, emit.Success ? pe.ToArray() : null, emit.Success ? pdb.ToArray() : null, issues);
        lock (CacheLock) _cache = result;
        return result;
    }

    /// <summary>Converts a Roslyn diagnostic to an issue: file, "line N, column M", "CSxxxx: message".</summary>
    public static ValidationIssue ToIssue(Diagnostic d)
    {
        var span = d.Location.GetLineSpan();
        var file = d.Location.IsInSource ? span.Path : null;
        string? where = d.Location.IsInSource ? $"line {span.StartLinePosition.Line + 1}, column {span.StartLinePosition.Character + 1}" : null;
        var error = d.Severity == DiagnosticSeverity.Error;
        return new ValidationIssue(error ? IssueSeverity.Error : IssueSeverity.Warning, error ? ScriptIssueCodes.CompileError : ScriptIssueCodes.CompileWarning,
            $"{d.Id}: {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}", file, where, HintFor(d.Id));
    }

    /// <summary>Parses "line N, column M" back into numbers (1-based); (0, 0) when absent.</summary>
    public static (int Line, int Column) ParseLocation(string? jsonPath)
    {
        if (jsonPath is null || !jsonPath.StartsWith("line ", StringComparison.Ordinal)) return (0, 0);
        var parts = jsonPath[5..].Split(", column ");
        return parts.Length == 2 && int.TryParse(parts[0], out var l) && int.TryParse(parts[1], out var c) ? (l, c) : (0, 0);
    }

    private static string? HintFor(string id) => id switch
    {
        "CS0246" or "CS0103" => "Check the spelling. Engine types live in the Tessera.* namespaces, which are imported automatically.",
        "CS1002" => "Add the missing ';'.",
        "CS0115" => "Override one of the Component methods: OnStart, OnUpdate(float), OnFixedUpdate(float), OnLateUpdate(float), OnDestroy, OnCollisionEnter2D(Collision2D)...",
        _ => null,
    };

    private static string Hash(IReadOnlyList<(string Rel, string Text)> sources)
    {
        using var sha = SHA256.Create();
        var sb = new StringBuilder();
        foreach (var (rel, text) in sources) sb.Append(rel).Append('\0').Append(text).Append('\0');
        sb.Append(typeof(Tessera.EntityComponentSystem.Component).Assembly.ManifestModule.ModuleVersionId);
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>The .NET runtime assemblies plus Tessera.Engine.</summary>
    private static IReadOnlyList<MetadataReference> References()
    {
        if (_references is not null) return _references;
        var refs = new List<MetadataReference>();
        var frameworkDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var path in tpa)
        {
            if (!string.Equals(Path.GetDirectoryName(path), frameworkDir, StringComparison.OrdinalIgnoreCase)) continue;
            var file = Path.GetFileName(path);
            if (!(file.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || file is "netstandard.dll" or "mscorlib.dll" or "Microsoft.CSharp.dll" or "Microsoft.Win32.Primitives.dll")) continue;
            try { refs.Add(MetadataReference.CreateFromFile(path)); } catch (IOException) { }
        }
        refs.Add(MetadataReference.CreateFromFile(typeof(Tessera.EntityComponentSystem.Component).Assembly.Location));
        return _references = refs;
    }
}
