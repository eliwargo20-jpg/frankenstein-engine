using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics3D;

namespace Tessera.Navigation;

/// <summary>
/// The triangles of a model as things to walk on or around. They are put into squares of the ground when somebody first comes near, so a
/// big level costs nothing until a character needs its way there.
/// </summary>
internal sealed class ModelParts(ModelSurface surface, Matrix4x4 place)
{
    private WalkObstacle[]? _triangles;
    private Dictionary<(int, int), List<int>> _squares = [];
    private float _side = 1;
    private int[] _seen = [];
    private int _look;

    public ModelSurface Surface => surface;

    public IEnumerable<WalkObstacle> Near(GameObject o, Vector2 min, Vector2 max)
    {
        if (_triangles is null) Sort(o);
        var found = new List<WalkObstacle>();
        _look++;
        for (int v = Square(min.Y); v <= Square(max.Y); v++)
            for (int u = Square(min.X); u <= Square(max.X); u++)
                if (_squares.TryGetValue((u, v), out var here))
                    foreach (int i in here)
                    {
                        if (_seen[i] == _look) continue;
                        _seen[i] = _look;
                        var t = _triangles![i];
                        if (t.Min.X <= max.X && t.Min.Z <= max.Y && t.Max.X >= min.X && t.Max.Z >= min.Y) found.Add(t);
                    }
        return found;
    }

    private int Square(float at) => (int)MathF.Floor(Math.Clamp(at / _side, -1e8f, 1e8f));

    private void Sort(GameObject o)
    {
        var points = Array.ConvertAll(surface.Points, p => Vector3.Transform(p, place));
        var corners = surface.Corners;
        _triangles = new WalkObstacle[corners.Length / 3];
        _seen = new int[_triangles.Length];
        Vector2 from = new(float.MaxValue), to = new(float.MinValue);
        for (int i = 0; i < _triangles.Length; i++)
        {
            var t = _triangles[i] = WalkObstacle.Triangle(o, points[corners[i * 3]], points[corners[i * 3 + 1]], points[corners[i * 3 + 2]]);
            (from, to) = (Vector2.Min(from, new(t.Min.X, t.Min.Z)), Vector2.Max(to, new(t.Max.X, t.Max.Z)));
        }
        // Not more than about 64 by 64 squares, so that one huge triangle isn't in thousands of them.
        _side = MathF.Max(0.5f, MathF.Max(to.X - from.X, to.Y - from.Y) / 64);
        if (!float.IsFinite(_side)) { _triangles = []; return; }
        for (int i = 0; i < _triangles.Length; i++)
            for (int v = Square(_triangles[i].Min.Z); v <= Square(_triangles[i].Max.Z); v++)
                for (int u = Square(_triangles[i].Min.X); u <= Square(_triangles[i].Max.X); u++)
                {
                    if (!_squares.TryGetValue((u, v), out var here)) _squares[(u, v)] = here = [];
                    here.Add(i);
                }
    }
}
