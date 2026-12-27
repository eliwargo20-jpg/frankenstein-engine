using System.Globalization;
using System.Numerics;
using System.Text;
using Tessera.AssetManagement;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Writes small .obj files for tests: houses made of boxes, and hills.</summary>
public sealed class LevelModel
{
    private readonly StringBuilder _points = new(), _faces = new();
    private int _count;
    public int Triangles { get; private set; }

    private LevelModel Face(params Vector3[] corners)
    {
        foreach (var c in corners) _points.AppendLine(string.Create(CultureInfo.InvariantCulture, $"v {c.X} {c.Y} {c.Z}"));
        _faces.AppendLine("f " + string.Join(' ', Enumerable.Range(_count + 1, corners.Length)));
        _count += corners.Length;
        Triangles += corners.Length - 2;
        return this;
    }

    /// <summary>A closed box between two corners.</summary>
    public LevelModel Box(float x1, float y1, float z1, float x2, float y2, float z2)
    {
        Vector3 P(int x, int y, int z) => new(x == 0 ? x1 : x2, y == 0 ? y1 : y2, z == 0 ? z1 : z2);
        return Face(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)).Face(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0))
            .Face(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1)).Face(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0))
            .Face(P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), P(0, 1, 0)).Face(P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1));
    }

    /// <summary>The top and the four sides of a box, without its underside.</summary>
    public LevelModel OpenBox(float x1, float y1, float z1, float x2, float y2, float z2)
    {
        Vector3 P(int x, int y, int z) => new(x == 0 ? x1 : x2, y == 0 ? y1 : y2, z == 0 ? z1 : z2);
        return Face(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1)).Face(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0))
            .Face(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1)).Face(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0))
            .Face(P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), P(0, 1, 0));
    }

    /// <summary>A ground without an underside, cut into squares.</summary>
    public LevelModel Ground(float half, int squares, Func<float, float, float> height)
    {
        float side = half * 2 / squares;
        Vector3 P(int x, int z) => new(x * side - half, height(x * side - half, z * side - half), z * side - half);
        for (int z = 0; z < squares; z++)
            for (int x = 0; x < squares; x++) Face(P(x, z + 1), P(x + 1, z + 1), P(x + 1, z)).Face(P(x, z + 1), P(x + 1, z), P(x, z));
        return this;
    }

    /// <summary>A house, 6 by 6 and 3 high, with a door 1.2 wide in the wall at +z, and a wall inside with a door on the left.</summary>
    public static LevelModel House() => new LevelModel()
        .Box(-3, 0, 2.8f, -0.6f, 3, 3).Box(0.6f, 0, 2.8f, 3, 3, 3).Box(-0.6f, 2.2f, 2.8f, 0.6f, 3, 3)
        .Box(-3, 0, -3, 3, 3, -2.8f).Box(-3, 0, -2.8f, -2.8f, 3, 2.8f).Box(2.8f, 0, -2.8f, 3, 3, 2.8f)
        .Box(-1.4f, 0, -0.1f, 2.8f, 3, 0.1f).Box(-3, 3, -3, 3, 3.2f, 3);

    public void Save(GameOnDisk game, string name)
    {
        var path = game.Project.FullPath($"Assets/{name}.obj");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, _points.ToString() + _faces);
        File.WriteAllText(path + ".meta", new AssetMeta { Id = name, Type = AssetType.Model }.Serialize());
        game.Project.Assets.Refresh(new Validation.IssueList(), createMissingMeta: false);
    }
}
