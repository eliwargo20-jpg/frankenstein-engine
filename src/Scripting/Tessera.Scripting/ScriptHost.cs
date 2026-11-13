using System.Reflection;
using System.Runtime.Loader;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Scripting;

/// <summary>The project's compiled scripts while they are loaded.</summary>
public sealed class LoadedScripts
{
    internal LoadedScripts(Assembly assembly, AssemblyLoadContext context, string sourceHash, IReadOnlyList<ComponentDescriptor> components, IReadOnlyList<BlockDefinition> blocks)
    {
        Assembly = assembly;
        Context = context;
        SourceHash = sourceHash;
        Components = components;
        Blocks = blocks;
    }

    public Assembly Assembly { get; }
    internal AssemblyLoadContext Context { get; }
    public string SourceHash { get; }
    /// <summary>Script component types registered in <see cref="ComponentRegistry.Default"/>.</summary>
    public IReadOnlyList<ComponentDescriptor> Components { get; }
    /// <summary>[Block] methods registered in <see cref="BlockLibrary.Default"/>.</summary>
    public IReadOnlyList<BlockDefinition> Blocks { get; }
}

/// <summary>
/// Loads compiled scripts into a collectible load context and registers their components and blocks with the engine's
/// registries; unloading removes them again (the editor recompiles while open). One project's scripts are loaded at a
/// time per process. Loading runs project code (static constructors, component code), so callers check
/// <see cref="ScriptTrust"/> first.
/// </summary>
public static class ScriptHost
{
    private static readonly object Lock = new();

    /// <summary>Currently loaded scripts, or null.</summary>
    public static LoadedScripts? Current { get; private set; }

    /// <summary>Raised after scripts were loaded or unloaded (editor refreshes the inspector and palette).</summary>
    public static event Action? Changed;

    /// <summary>
    /// Replaces the loaded scripts with a successful compilation. Classes that cannot be registered are reported (TS1906,
    /// TS1905) and skipped. Returns false when the assembly cannot be loaded.
    /// </summary>
    public static bool Load(ScriptCompilation compilation, IssueList issues) =>
        compilation.Image is { } image && Load(image, compilation.Pdb, compilation.SourceHash, issues);

    /// <summary>Loads an assembly image (a build's precompiled GameScripts.dll, or a compilation).</summary>
    public static bool Load(byte[] image, byte[]? pdb, string sourceHash, IssueList issues)
    {
        lock (Lock)
        {
            UnloadCore();
            var context = new ScriptLoadContext();
            Assembly assembly;
            try
            {
                using var pe = new MemoryStream(image);
                using var sym = pdb is null ? null : new MemoryStream(pdb);
                assembly = context.LoadFromStream(pe, sym);
            }
            catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException)
            {
                issues.Error(ScriptIssueCodes.LoadFailed, $"Could not load the compiled scripts: {ex.Message}", null, "Recompile the scripts.");
                context.Unload();
                return false;
            }

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }

            var components = new List<ComponentDescriptor>();
            foreach (var t in types)
            {
                if (!typeof(Component).IsAssignableFrom(t) || t.IsAbstract) continue;
                if (t.GetCustomAttribute<ComponentInfoAttribute>() is null)
                {
                    issues.Warning(ScriptIssueCodes.InvalidComponent, $"Class {t.Name} derives from Component but has no [ComponentInfo(\"Name\")], so it cannot be added to objects.", null,
                        $"Add [ComponentInfo(\"{t.Name}\")] above 'class {t.Name}'.");
                    continue;
                }
                try { components.Add(ComponentRegistry.Default.Register(t)); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    issues.Error(ScriptIssueCodes.InvalidComponent, $"Script component {t.Name} cannot be used: {ex.Message}", null,
                        "Give it a unique [ComponentInfo] name, a public parameterless constructor and only supported [Property] types.");
                }
            }

            var blocks = new List<BlockDefinition>();
            foreach (var def in CodeBlocks.FromTypes(types, issues))
            {
                try { BlockLibrary.Default.Register(def); blocks.Add(def); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    issues.Error(ScriptIssueCodes.InvalidBlockMethod, $"C# block '{def.Id}' cannot be registered: {ex.Message}", null, "Give the method a unique name or [Block(..., Id = \"...\")].");
                }
            }

            Current = new LoadedScripts(assembly, context, sourceHash, components, blocks);
            Log.Info("scripts", $"Loaded C# scripts: {components.Count} component(s), {blocks.Count} block(s).");
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Unregisters and unloads the current scripts (objects still holding instances keep working until released).</summary>
    public static void Unload()
    {
        bool had;
        lock (Lock)
        {
            had = Current is not null;
            UnloadCore();
        }
        if (had) Changed?.Invoke();
    }

    private static void UnloadCore()
    {
        if (Current is not { } cur) return;
        ComponentRegistry.Default.Unregister(t => t.Assembly == cur.Assembly);
        BlockLibrary.Default.Unregister(d => d.Id.StartsWith(CodeBlocks.IdPrefix, StringComparison.Ordinal));
        Current = null;
        cur.Context.Unload();
    }

    /// <summary>
    /// Compiles the project's scripts and, when they compile and the project is trusted (or <paramref name="trusted"/>),
    /// loads them. Problems are added to <paramref name="issues"/>. Returns true when there are no scripts or they were loaded.
    /// </summary>
    public static bool CompileAndLoad(string projectRoot, bool trusted, IssueList issues)
    {
        var compilation = ScriptCompiler.Compile(projectRoot);
        if (!compilation.HasScripts) { Unload(); return true; }
        issues.AddRange(compilation.Issues);
        if (!compilation.Success) return false;
        if (!trusted && !ScriptTrust.IsTrusted(projectRoot))
        {
            issues.Error(ScriptIssueCodes.NotTrusted, $"This project has {compilation.Files.Count} C# script file(s), which are not run until you trust the project.", ScriptDeclarations.Folder,
                "If you trust the scripts, run 'tessera trust <project>' (or pass --trust-scripts to 'tessera run'), or choose Trust in the editor. " + ScriptTrust.Explanation);
            return false;
        }
        if (Current?.SourceHash == compilation.SourceHash) return true;
        return Load(compilation, issues);
    }

    private sealed class ScriptLoadContext() : AssemblyLoadContext("Tessera game scripts", isCollectible: true)
    {
        // Engine and framework assemblies come from the default context, so script types use the real engine types.
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}

/// <summary>Hooks C# scripting into the engine. Call once at startup (CLI, editor, runtime); idempotent.</summary>
public static class ScriptingModule
{
    private static int _initialized;

    /// <summary>When set, project validation does not compile scripts (a built game uses its precompiled scripts).</summary>
    public static bool SkipValidationCompile { get; set; }

    public static void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 1) return;
        _ = ComponentRegistry.Default;
        ProjectValidator.Extensions.Add(ValidateProject);
    }

    /// <summary>Compiles the scripts (never runs them) and reports compiler errors and warnings.</summary>
    public static void ValidateProject(GameProject project, IssueList issues)
    {
        if (SkipValidationCompile) return;
        var compilation = ScriptCompiler.Compile(project.RootPath);
        issues.AddRange(compilation.Issues);
    }
}
