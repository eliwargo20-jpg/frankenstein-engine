using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;

namespace Tessera.Projects;

/// <summary>
/// Makes the level of the first-person template: a .glb file with a garden, two hills, a fence and a house with three rooms. It is made
/// here and not copied from anywhere, so everybody may use it. The door is at z = 0, and the house is behind it, toward -Z.
/// </summary>
internal static class HouseModel
{
    /// <summary>The garden goes this far to every side.</summary>
    public const float Half = 20;
    public static readonly Vector3 HillTop = new(-13.5f, 2.2f, 4), SmallHillTop = new(14, 1.2f, -12);

    /// <summary>The windows: the middle and the size of the glass.</summary>
    public static readonly (Vector3 Place, Vector3 Size)[] Windows =
    [
        (new(-3.5f, 1.55f, -0.15f), new(2, 1.3f, 0.05f)), (new(3.5f, 1.55f, -0.15f), new(2, 1.3f, 0.05f)),
        (new(-5.85f, 1.55f, -2.5f), new(0.05f, 1.3f, 2)), (new(3.5f, 1.55f, -9.85f), new(2, 1.3f, 0.05f)),
    ];

    private const float Tall = 3;

    private static readonly (string Name, Color Color, float Roughness)[] Paints =
    [
        ("Grass", Color.Parse("#6FA35A"), 1), ("Walls", Color.Parse("#E6DCC8"), 0.95f), ("Wood", Color.Parse("#9A6B43"), 0.8f),
        ("Roof", Color.Parse("#A5503F"), 0.9f), ("Stone", Color.Parse("#7C8792"), 0.95f),
    ];

    private sealed class Part
    {
        public readonly List<Vector3> Points = [], Normals = [];
        public readonly List<ushort> Corners = [];

        public void Face(params ReadOnlySpan<Vector3> corners)
        {
            int first = Points.Count;
            var normal = Vector3.Normalize(Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]));
            foreach (var p in corners) { Points.Add(p); Normals.Add(normal); }
            for (int i = 2; i < corners.Length; i++) { Corners.Add((ushort)first); Corners.Add((ushort)(first + i - 1)); Corners.Add((ushort)(first + i)); }
        }

        /// <summary>A box between two corners.</summary>
        public void Box(Vector3 low, Vector3 high)
        {
            Vector3 P(int x, int y, int z) => new(x == 0 ? low.X : high.X, y == 0 ? low.Y : high.Y, z == 0 ? low.Z : high.Z);
            Face(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1));
            Face(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0));
            Face(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1));
            Face(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0));
            Face(P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), P(0, 1, 0));
            Face(P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1));
        }

        /// <summary>A wall along x or z with doors and windows in it, given from left to right.</summary>
        public void Wall(bool alongX, float from, float to, float side1, float side2, params ReadOnlySpan<(float From, float To, float Bottom, float Top)> holes)
        {
            void Piece(float a, float b, float bottom, float top)
            {
                if (b - a < 1e-3f || top - bottom < 1e-3f) return;
                if (alongX) Box(new(a, bottom, side1), new(b, top, side2));
                else Box(new(side1, bottom, a), new(side2, top, b));
            }
            float at = from;
            foreach (var h in holes)
            {
                Piece(at, h.From, 0, Tall);
                Piece(h.From, h.To, 0, h.Bottom);
                Piece(h.From, h.To, h.Top, Tall);
                at = h.To;
            }
            Piece(at, to, 0, Tall);
        }
    }

    /// <summary>How high the grass is at a place.</summary>
    public static float GroundAt(float x, float z)
    {
        static float Hill(float x, float z, Vector3 top, float radius)
        {
            float far = Vector2.Distance(new(x, z), new(top.X, top.Z)) / radius;
            return far >= 1 ? 0 : top.Y * (1 + MathF.Cos(far * MathF.PI)) / 2;
        }
        return Hill(x, z, HillTop, 6) + Hill(x, z, SmallHillTop, 5);
    }

    private static Part[] Build()
    {
        Part grass = new(), walls = new(), wood = new(), roof = new(), stone = new();

        const int Squares = 80;
        const float Side = Half * 2 / Squares;
        for (int z = 0; z <= Squares; z++)
            for (int x = 0; x <= Squares; x++)
            {
                float px = x * Side - Half, pz = z * Side - Half;
                grass.Points.Add(new(px, GroundAt(px, pz), pz));
                grass.Normals.Add(Vector3.Normalize(new(GroundAt(px - 0.1f, pz) - GroundAt(px + 0.1f, pz), 0.2f, GroundAt(px, pz - 0.1f) - GroundAt(px, pz + 0.1f))));
            }
        for (int z = 0; z < Squares; z++)
            for (int x = 0; x < Squares; x++)
            {
                int a = z * (Squares + 1) + x, b = a + 1, c = a + Squares + 1, d = c + 1;
                foreach (int i in new[] { c, d, b, c, b, a }) grass.Corners.Add((ushort)i);
            }

        walls.Wall(true, -6, 6, -0.3f, 0, (-4.5f, -2.5f, 0.9f, 2.2f), (-0.8f, 0.8f, 0, 2.3f), (2.5f, 4.5f, 0.9f, 2.2f));
        walls.Wall(true, -6, 6, -10, -9.7f, (2.5f, 4.5f, 0.9f, 2.2f));
        walls.Wall(false, -9.7f, -0.3f, -6, -5.7f, (-3.5f, -1.5f, 0.9f, 2.2f));
        walls.Wall(false, -9.7f, -0.3f, 5.7f, 6);
        walls.Wall(true, -5.7f, 5.7f, -5.2f, -5, (-4.2f, -2.8f, 0, 2.3f), (2.8f, 4.2f, 0, 2.3f));
        walls.Wall(false, -9.7f, -5.2f, -0.1f, 0.1f);

        wood.Box(new(-5.9f, -0.2f, -9.9f), new(5.9f, 0.04f, -0.05f));

        const float Eaves = Tall + 0.25f;
        Vector3 A(float x) => new(x, Eaves, 0.5f);
        Vector3 B(float x) => new(x, Eaves, -10.5f);
        Vector3 Ridge(float x) => new(x, 5, -5);
        roof.Face(A(-6.5f), A(6.5f), Ridge(6.5f), Ridge(-6.5f));
        roof.Face(B(6.5f), B(-6.5f), Ridge(-6.5f), Ridge(6.5f));
        roof.Face(A(6.5f), B(6.5f), Ridge(6.5f));
        roof.Face(B(-6.5f), A(-6.5f), Ridge(-6.5f));
        Vector3 Down(Vector3 p) => p with { Y = Tall };
        Vector3[] around = [A(-6.5f), A(6.5f), B(6.5f), B(-6.5f)];
        for (int i = 0; i < 4; i++) roof.Face(Down(around[i]), Down(around[(i + 1) % 4]), around[(i + 1) % 4], around[i]);
        walls.Face(Down(B(-6.5f)), Down(B(6.5f)), Down(A(6.5f)), Down(A(-6.5f))); // the ceiling
        // Nobody sees this board inside the roof. Without it, thin lines of sunlight would come in where the walls meet the ceiling.
        roof.Box(new(-6.45f, Tall + 0.1f, -10.45f), new(6.45f, Tall + 0.2f, 0.45f));

        const float Fence = 1.5f, Thick = 0.4f;
        stone.Box(new(-Half - Thick, -0.5f, Half - Thick), new(Half + Thick, Fence, Half + Thick));
        stone.Box(new(-Half - Thick, -0.5f, -Half - Thick), new(Half + Thick, Fence, -Half + Thick));
        stone.Box(new(-Half - Thick, -0.5f, -Half + Thick), new(-Half + Thick, Fence, Half - Thick));
        stone.Box(new(Half - Thick, -0.5f, -Half + Thick), new(Half + Thick, Fence, Half - Thick));
        return [grass, walls, wood, roof, stone];
    }

    /// <summary>The whole .glb file.</summary>
    public static byte[] Glb()
    {
        var data = new MemoryStream();
        JsonArray views = [], accessors = [], primitives = [];
        static JsonArray List(params float[] numbers) => new(numbers.Select(n => (JsonNode)(double)n).ToArray());
        int Store(byte[] bytes, int count, int kind, string type)
        {
            while (data.Length % 4 != 0) data.WriteByte(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = data.Length, ["byteLength"] = bytes.Length });
            data.Write(bytes);
            accessors.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = kind, ["count"] = count, ["type"] = type });
            return accessors.Count - 1;
        }
        static byte[] Bytes(List<Vector3> list) => list.SelectMany(v => new[] { v.X, v.Y, v.Z }).SelectMany(BitConverter.GetBytes).ToArray();

        var parts = Build();
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var (low, high) = (p.Points.Aggregate(Vector3.Min), p.Points.Aggregate(Vector3.Max));
            int points = Store(Bytes(p.Points), p.Points.Count, 5126, "VEC3");
            (accessors[points]!["min"], accessors[points]!["max"]) = (List(low.X, low.Y, low.Z), List(high.X, high.Y, high.Z));
            primitives.Add(new JsonObject
            {
                ["attributes"] = new JsonObject { ["POSITION"] = points, ["NORMAL"] = Store(Bytes(p.Normals), p.Normals.Count, 5126, "VEC3") },
                ["indices"] = Store(p.Corners.SelectMany(BitConverter.GetBytes).ToArray(), p.Corners.Count, 5123, "SCALAR"), ["material"] = i,
            });
        }
        static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        return GlbFile.Pack(new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = EngineInfo.ProductName },
            ["scene"] = 0, ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }), ["nodes"] = new JsonArray(new JsonObject { ["name"] = "House", ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject { ["name"] = "House", ["primitives"] = primitives }),
            ["materials"] = new JsonArray(Paints.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name,
                ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = List(Linear(m.Color.R), Linear(m.Color.G), Linear(m.Color.B), 1), ["metallicFactor"] = 0.0, ["roughnessFactor"] = (double)m.Roughness },
            }).ToArray()),
            ["accessors"] = accessors, ["bufferViews"] = views,
        }, data);
    }
}
