using Tessera.EntityComponentSystem;

namespace Tessera.Gameplay;

/// <summary>Registration entry point for the gameplay components (movement controllers, camera follow, parallax, platforms).</summary>
public static class GameplayComponents
{
    /// <summary>The component types in this module, in documentation order.</summary>
    public static IReadOnlyList<Type> Types { get; } =
    [
        typeof(PlatformerController2D),
        typeof(TopDownController2D),
        typeof(CameraFollow2D),
        typeof(Parallax2D),
        typeof(MovingPlatform2D),
    ];

    /// <summary>Registers every gameplay component with <paramref name="registry"/>. Idempotent.</summary>
    public static void RegisterAll(ComponentRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        foreach (var t in Types) registry.Register(t);
    }
}
