using System.Numerics;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Navigation;
using Tessera.Physics2D;
using Tessera.SceneManagement;

namespace Tessera.Editor.SceneEditor;

/// <summary>
/// Where the selected character can walk from where it stands, for the scene views. It uses the same map as the game, and is worked out
/// again when something solid, the character or its settings have changed.
/// </summary>
public sealed class WalkableGround
{
    /// <summary>Squares to look at: about a hall of 40 x 40 for a character as big as a person. Bigger levels are shown around it.</summary>
    private const int Most = 80_000;

    private List<WalkObstacle> _obstacles = [];
    private WalkMap? _map;
    private WalkerSize _size;
    private Vector3 _from;
    private Scene? _scene;

    /// <summary>Lines over the ground, from one end to the other.</summary>
    public IReadOnlyList<(Vector3 A, Vector3 B)> Lines { get; private set; } = [];
    /// <summary>How far apart the lines are. In 2D they touch each other.</summary>
    public float Width { get; private set; }
    /// <summary>What the view says about it, or null when nothing that walks is selected.</summary>
    public string? Hint { get; private set; }

    public void Update(EditorSession session)
    {
        var scene = session.Scene;
        if (session.Selected is not { } o || o.Scene != scene || o.GetComponent<PathWalker>() is not { } walker) { (Lines, Hint, _map) = ([], null, null); return; }
        bool flat = scene.Dimension != SceneDimension.ThreeD;
        var physics = session.Project.Settings.Physics;
        if (flat && o.GetComponent<Rigidbody2D>() is { BodyType: BodyType2D.Dynamic, GravityScale: not 0 } && physics.Gravity != Vector2.Zero)
        {
            (Lines, _map) = ([], null);
            Hint = $"{o.Name} is pulled down by gravity, so it only walks left and right. To find ways around walls, set the Gravity Scale of its Rigidbody2D to 0.";
            return;
        }
        if (!flat)
        {
            // Models that nobody has drawn yet would be missing.
            var assets = session.Project.Assets;
            foreach (var other in scene.Objects)
                if (other.GetComponent<Tessera.Physics3D.ModelCollider3D>() is not null && other.GetComponent<Tessera.Rendering3D.MeshRenderer>() is { Model.IsEmpty: false } looks)
                    looks.Refresh(assets, Tessera.Rendering3D.MeshLibrary.Shared(assets));
        }
        var obstacles = WalkObstacle.Collect(scene, physics.Realistic3D);
        var size = walker.SizeOf(scene, o);
        var from = PathWalker.FeetOf(scene, o);
        bool same = _map is not null && _scene == scene && size == _size && obstacles.Count == _obstacles.Count && obstacles.Zip(_obstacles).All(p => p.First.Same(p.Second));
        if (!same) (_map, _obstacles, _size, _scene) = (new WalkMap(scene, size, obstacles), obstacles, size, scene);
        if (!same || from != _from)
        {
            _from = from;
            int every = flat ? 1 : 3;
            Lines = _map!.Reached(from, Most, every, both: !flat);
            Width = _map.CellSize * every;
        }
        Hint = Lines.Count > 0 ? $"{o.Name} can walk on the marked ground." : $"{o.Name} can't walk here: it stands in something solid, or on nothing.";
    }
}
