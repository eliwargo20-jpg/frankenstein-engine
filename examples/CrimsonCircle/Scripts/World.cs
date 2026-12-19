namespace CrimsonCircle;

/// <summary>How the parts of the game find each other. Every part is a component in the scene; this only remembers where they are.</summary>
public sealed class World
{
    public required Scene Scene { get; init; }
    public required GameServices Game { get; init; }
    public required RunDirector Run { get; init; }
    public required Hero Hero { get; init; }
    public required Arsenal Arsenal { get; init; }
    public required MapBuilder Map { get; init; }
    public required Swarm Swarm { get; init; }
    public required WaveDirector Waves { get; init; }
    public required Projectiles Shots { get; init; }
    public required Zones Zones { get; init; }
    public required Pickups Pickups { get; init; }
    public required Decals Decals { get; init; }
    public required Effects Fx { get; init; }
    public required CameraRig Camera { get; init; }
    public required Sounds Sounds { get; init; }

    public static World Of(Component c)
    {
        var game = c.Game ?? throw new InvalidOperationException("The game is not running.");
        if (game.Get<World>() is { } known) return known;
        var scene = c.GameObject!.Scene!;
        T Find<T>() where T : Component => scene.Objects.Select(o => o.GetComponent<T>()).FirstOrDefault(x => x is not null)
            ?? throw new InvalidOperationException($"Crimson Circle needs an object with the component '{typeof(T).Name}' in the scene.");
        var world = new World
        {
            Scene = scene, Game = game, Run = Find<RunDirector>(), Hero = Find<Hero>(), Arsenal = Find<Arsenal>(), Map = Find<MapBuilder>(),
            Swarm = Find<Swarm>(), Waves = Find<WaveDirector>(), Shots = Find<Projectiles>(), Zones = Find<Zones>(), Pickups = Find<Pickups>(),
            Decals = Find<Decals>(), Fx = Find<Effects>(), Camera = Find<CameraRig>(), Sounds = Find<Sounds>(),
        };
        game.Register(world);
        return world;
    }
}

/// <summary>Base of the game's components: gives them <see cref="World"/> and keeps them still unless a run is going on.</summary>
public abstract class GamePart : Component
{
    private World? _world;
    protected World World => _world ??= CrimsonCircle.World.Of(this);

    public sealed override void OnUpdate(float deltaTime)
    {
        if (Game is not null && World.Run.IsPlaying && deltaTime > 0) Tick(deltaTime);
    }

    /// <summary>Moves this part on while a run is going on and not paused.</summary>
    protected virtual void Tick(float dt) { }

    /// <summary>Empties this part before a new run.</summary>
    public virtual void Clear() { }
}

public enum DamageType { Physical, Fire, Ice, Lightning, Arcane, Blood, Poison, Shadow }
