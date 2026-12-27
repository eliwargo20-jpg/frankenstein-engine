using Tessera.Physics3D;
using Tessera.SceneManagement;

namespace Tessera.Navigation;

/// <summary>The walkable maps of a playing scene, one for each size of walker. They are made again when a door opens or a wall moves.</summary>
public sealed class WalkMaps : ISceneService
{
    private const double LookEvery = 0.25;
    /// <summary>Squares all walkers together may search in one frame; the others get their turn in the next one.</summary>
    private const long MaxSearchedPerFrame = 6_000;
    private const int Kept = 8;

    private readonly List<(WalkerSize Size, WalkMap Map)> _maps = [];
    private List<WalkObstacle>? _obstacles;
    private double _nextLook;
    private long _frame = -1, _searched;

    /// <summary>Goes up whenever something solid has moved, come or gone.</summary>
    public int Version { get; private set; }

    /// <summary>The service of a playing game.</summary>
    public static WalkMaps For(GameServices game)
    {
        if (game.Get<WalkMaps>() is { } maps) return maps;
        game.Register(maps = new WalkMaps());
        return maps;
    }

    /// <summary>Looks at the scene again when somebody needs a map next, for example because a wall turned out to be a character.</summary>
    public void LookAgain() => _nextLook = double.MinValue;

    public WalkMap Get(Scene scene, GameServices game, WalkerSize size)
    {
        if (_obstacles is null || game.Time.Time >= _nextLook)
        {
            var now = WalkObstacle.Collect(scene, turned: game.Physics3D is not PhysicsWorld3D);
            if (_obstacles is null || !SameAs(now))
            {
                (_obstacles, Version) = (now, Version + 1);
                _maps.Clear();
            }
            _nextLook = game.Time.Time + LookEvery;
        }
        int i = _maps.FindIndex(m => m.Size == size);
        var found = i >= 0 ? _maps[i] : (size, new WalkMap(scene, size, _obstacles));
        if (i >= 0) _maps.RemoveAt(i);
        else if (_maps.Count >= Kept) _maps.RemoveAt(_maps.Count - 1);
        _maps.Insert(0, found);
        return found.Item2;
    }

    private bool SameAs(List<WalkObstacle> now)
    {
        if (now.Count != _obstacles!.Count) return false;
        for (int i = 0; i < now.Count; i++) if (!now[i].Same(_obstacles[i])) return false;
        return true;
    }

    /// <summary>Finds a way, or returns null when the other walkers have used up this frame.</summary>
    public WalkWay? Find(GameServices game, WalkMap map, System.Numerics.Vector3 from, System.Numerics.Vector3 to)
    {
        if (_frame != game.Time.FrameCount) (_frame, _searched) = (game.Time.FrameCount, 0);
        if (_searched >= MaxSearchedPerFrame) return null;
        long before = map.Searched;
        var way = map.Find(from, to);
        _searched += map.Searched - before;
        return way;
    }
}
