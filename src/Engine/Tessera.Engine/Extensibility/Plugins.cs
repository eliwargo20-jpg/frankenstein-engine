using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;

namespace Tessera.Extensibility;

/// <summary>Services a plugin can extend during registration.</summary>
public sealed class PluginContext(ComponentRegistry components)
{
    /// <summary>Register custom component types here.</summary>
    public ComponentRegistry Components { get; } = components;

    /// <summary>Registers an asset importer (file extensions to asset type).</summary>
    public void RegisterImporter(AssetImporter importer) => AssetDatabase.RegisterImporter(importer);
}

/// <summary>
/// Entry point implemented by engine plugins. Phase 1 supports plugins compiled into the host (registered with
/// <see cref="PluginHost.Register"/>). Loading plugin assemblies from disk is deliberately not automatic: plugin code
/// runs with full trust, so it will require explicit user opt-in (see ROADMAP.md, Phase 6).
/// </summary>
public interface IEnginePlugin
{
    string Name { get; }
    void Register(PluginContext context);
}

/// <summary>Keeps track of registered plugins.</summary>
public static class PluginHost
{
    private static readonly List<IEnginePlugin> Loaded = [];

    public static IReadOnlyList<IEnginePlugin> Plugins => Loaded;

    /// <summary>Registers a plugin with the default component registry. Idempotent per plugin type.</summary>
    public static void Register(IEnginePlugin plugin)
    {
        if (Loaded.Any(p => p.GetType() == plugin.GetType())) return;
        plugin.Register(new PluginContext(ComponentRegistry.Default));
        Loaded.Add(plugin);
    }
}
