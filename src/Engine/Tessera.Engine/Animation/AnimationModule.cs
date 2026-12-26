using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Animation;

/// <summary>
/// One-call wiring of the sprite animation system: registers <see cref="SpriteAnimator"/> with a component registry and
/// <see cref="AnimationLibrary.Indexer"/> with the asset database. Idempotent and thread-safe (both registrations are).
/// </summary>
public static class AnimationModule
{
    /// <summary>
    /// Registers the animation component type with <paramref name="registry"/> and the clip document indexer with
    /// <see cref="AssetDatabase"/>. Safe to call from <c>ComponentRegistry.CreateWithBuiltIns</c> (pass the registry being
    /// built; this method never touches <see cref="ComponentRegistry.Default"/> when a registry is given).
    /// </summary>
    public static void Initialize(ComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Register<SpriteAnimator>();
        registry.Register<ModelAnimator>();
        AssetDatabase.RegisterDocumentIndexer(AnimationLibrary.Indexer);
    }

    /// <summary>
    /// Loads the project's clips and registers the library as a runtime service so every <see cref="SpriteAnimator"/>
    /// shares it. Returns the library. Problems are logged by the caller through <paramref name="issues"/>.
    /// </summary>
    public static AnimationLibrary RegisterRuntimeServices(GameServices services, string projectRoot, Validation.IssueList issues)
    {
        ArgumentNullException.ThrowIfNull(services);
        var library = AnimationLibrary.Load(projectRoot, issues);
        services.Register(library);
        return library;
    }
}
