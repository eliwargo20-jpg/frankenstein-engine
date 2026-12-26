using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Tessera.Core;

namespace Tessera.Projects;

/// <summary>
/// Makes the robot of the 3D character template: a .glb file with a skeleton of eleven bones and the animations Idle, Walk, Jump, Fall,
/// Cheer and Wave. It is made here and not copied from anywhere, so everybody may use it. Like most glTF characters it looks toward +Z and stands on 0.
/// </summary>
internal static class RobotModel
{
    private const int Hips = 0, Spine = 1, Head = 2, ArmL = 3, HandL = 4, ArmR = 5, HandR = 6, LegL = 7, FootL = 8, LegR = 9, FootR = 10;

    private static readonly (string Name, int Parent, Vector3 At)[] Bones =
    [
        ("Hips", -1, new(0, 0.72f, 0)), ("Spine", Hips, new(0, 0.1f, 0)), ("Head", Spine, new(0, 0.46f, 0)),
        ("Left Arm", Spine, new(0.31f, 0.36f, 0)), ("Left Hand", ArmL, new(0, -0.27f, 0)),
        ("Right Arm", Spine, new(-0.31f, 0.36f, 0)), ("Right Hand", ArmR, new(0, -0.27f, 0)),
        ("Left Leg", Hips, new(0.13f, 0, 0)), ("Left Foot", LegL, new(0, -0.34f, 0)),
        ("Right Leg", Hips, new(-0.13f, 0, 0)), ("Right Foot", LegR, new(0, -0.34f, 0)),
    ];

    private static readonly (string Name, Color Color, float Metallic, float Roughness)[] Paints =
        [("Body", Color.Parse("#4FB9B0"), 0.2f, 0.4f), ("Joints", Color.Parse("#5B6F84"), 0.5f, 0.5f), ("Face", Color.Parse("#EDF2F5"), 0, 0.4f), ("Eyes", Color.Parse("#1B2836"), 0, 0.2f)];

    private sealed class Part
    {
        public readonly List<Vector3> Points = [], Normals = [];
        public readonly List<(byte A, byte B, float ShareOfB)> Follows = [];
        public readonly List<ushort> Corners = [];
    }

    private static Vector3 Place(int bone) => bone < 0 ? Vector3.Zero : Bones[bone].At + Place(Bones[bone].Parent);

    /// <summary>A box around a place relative to its bone. The top can be narrower than the bottom.</summary>
    private static void Box(Part part, int bone, Vector3 middle, Vector3 size, float top = 1)
    {
        var center = Place(bone) + middle;
        Vector3 Corner(int x, int y, int z) => center + new Vector3(x * size.X * (y > 0 ? top : 1), y * size.Y, z * size.Z * (y > 0 ? top : 1)) / 2;
        void Side(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int first = part.Points.Count;
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (var p in new[] { a, b, c, d }) { part.Points.Add(p); part.Normals.Add(normal); part.Follows.Add(((byte)bone, 0, 0)); }
            foreach (int i in new[] { 0, 1, 2, 0, 2, 3 }) part.Corners.Add((ushort)(first + i));
        }
        Side(Corner(-1, -1, 1), Corner(1, -1, 1), Corner(1, 1, 1), Corner(-1, 1, 1));
        Side(Corner(1, -1, -1), Corner(-1, -1, -1), Corner(-1, 1, -1), Corner(1, 1, -1));
        Side(Corner(1, -1, 1), Corner(1, -1, -1), Corner(1, 1, -1), Corner(1, 1, 1));
        Side(Corner(-1, -1, -1), Corner(-1, -1, 1), Corner(-1, 1, 1), Corner(-1, 1, -1));
        Side(Corner(-1, 1, 1), Corner(1, 1, 1), Corner(1, 1, -1), Corner(-1, 1, -1));
        Side(Corner(-1, -1, -1), Corner(1, -1, -1), Corner(1, -1, 1), Corner(-1, -1, 1));
    }

    /// <summary>A round limb from its bone down past the next one. Points near the joint follow both bones, so it bends softly.</summary>
    private static void Limb(Part part, int upper, int lower, float length, float radius)
    {
        const int Around = 10, Rings = 11;
        var top = Place(upper);
        float joint = Place(lower).Y;
        int first = part.Points.Count;
        for (int r = 0; r < Rings; r++)
        {
            float y = top.Y - length * r / (Rings - 1), size = radius * (1 - 0.25f * r / (Rings - 1));
            float share = Math.Clamp((joint + 0.08f - y) / 0.16f, 0, 1);
            for (int a = 0; a < Around; a++)
            {
                var (sin, cos) = MathF.SinCos(a * MathF.Tau / Around);
                part.Points.Add(new Vector3(top.X + cos * size, y, top.Z + sin * size));
                part.Normals.Add(new Vector3(cos, 0, sin));
                part.Follows.Add(((byte)upper, (byte)lower, share));
            }
        }
        for (int r = 0; r + 1 < Rings; r++)
            for (int a = 0; a < Around; a++)
            {
                int here = first + r * Around + a, next = first + r * Around + (a + 1) % Around;
                foreach (int i in new[] { here, next, next + Around, here, next + Around, here + Around }) part.Corners.Add((ushort)i);
            }
    }

    private static Part[] Build()
    {
        var parts = Paints.Select(_ => new Part()).ToArray();
        var (body, joints, face, eyes) = (parts[0], parts[1], parts[2], parts[3]);
        Box(joints, Hips, new(0, 0.02f, 0), new(0.4f, 0.16f, 0.26f));
        Box(body, Spine, new(0, 0.2f, 0), new(0.46f, 0.4f, 0.32f), 1.08f);
        Box(face, Spine, new(0, 0.22f, 0.165f), new(0.2f, 0.14f, 0.03f));
        Box(joints, Spine, new(0, 0.43f, 0), new(0.14f, 0.08f, 0.14f));
        Box(body, Head, new(0, 0.19f, 0), new(0.42f, 0.34f, 0.36f), 0.9f);
        Box(face, Head, new(0, 0.19f, 0.175f), new(0.32f, 0.2f, 0.03f));
        foreach (int side in new[] { -1, 1 })
        {
            Box(eyes, Head, new(side * 0.08f, 0.2f, 0.195f), new(0.06f, 0.09f, 0.02f));
            Box(joints, Head, new(side * 0.215f, 0.19f, 0), new(0.05f, 0.12f, 0.12f));
        }
        Box(joints, Head, new(0, 0.42f, 0), new(0.03f, 0.13f, 0.03f));
        Box(face, Head, new(0, 0.5f, 0), new(0.08f, 0.08f, 0.08f));
        foreach (var (arm, hand) in new[] { (ArmL, HandL), (ArmR, HandR) })
        {
            Limb(joints, arm, hand, 0.48f, 0.07f);
            Box(body, arm, new(0, 0, 0), new(0.17f, 0.17f, 0.18f));
            Box(face, hand, new(0, -0.24f, 0), new(0.13f, 0.13f, 0.13f));
        }
        foreach (var (leg, foot) in new[] { (LegL, FootL), (LegR, FootR) })
        {
            Limb(joints, leg, foot, 0.64f, 0.09f);
            Box(body, foot, new(0, -0.32f, 0.05f), new(0.19f, 0.12f, 0.32f), 0.85f);
        }
        return parts;
    }

    /// <summary>Keys of one bone: a time and how far it is turned, in degrees. Turning around X swings forward when it is negative.</summary>
    private sealed record Turns(int Bone, params (float Time, float X, float Y, float Z)[] Keys);
    /// <summary>Keys of where the hips are, relative to where they belong.</summary>
    private sealed record Moves(params (float Time, float X, float Y, float Z)[] Keys);

    private static readonly (string Name, Turns[] Turns, Moves Hips)[] Animations =
    [
        ("Idle",
            [
                new(Spine, (0, 0, 0, 0), (1, 2, 0, 0), (2, 0, 0, 0)), new(Head, (0, 0, -6, 0), (1, -2, 6, 0), (2, 0, -6, 0)),
                new(ArmL, (0, 0, 0, 6), (1, -4, 0, 9), (2, 0, 0, 6)), new(ArmR, (0, 0, 0, -6), (1, -4, 0, -9), (2, 0, 0, -6)),
                new(HandL, (0, -12, 0, 0), (2, -12, 0, 0)), new(HandR, (0, -12, 0, 0), (2, -12, 0, 0)),
            ],
            new((0, 0, 0, 0), (1, 0, -0.01f, 0), (2, 0, 0, 0))),
        ("Walk",
            [
                new(LegL, (0, -32, 0, 0), (0.35f, 28, 0, 0), (0.7f, -32, 0, 0)), new(LegR, (0, 28, 0, 0), (0.35f, -32, 0, 0), (0.7f, 28, 0, 0)),
                new(FootL, (0, 4, 0, 0), (0.35f, 14, 0, 0), (0.52f, 52, 0, 0), (0.7f, 4, 0, 0)), new(FootR, (0, 14, 0, 0), (0.17f, 52, 0, 0), (0.35f, 4, 0, 0), (0.7f, 14, 0, 0)),
                new(ArmL, (0, 30, 0, 6), (0.35f, -30, 0, 6), (0.7f, 30, 0, 6)), new(ArmR, (0, -30, 0, -6), (0.35f, 30, 0, -6), (0.7f, -30, 0, -6)),
                new(HandL, (0, -20, 0, 0), (0.35f, -45, 0, 0), (0.7f, -20, 0, 0)), new(HandR, (0, -45, 0, 0), (0.35f, -20, 0, 0), (0.7f, -45, 0, 0)),
                new(Spine, (0, 5, 5, 0), (0.35f, 5, -5, 0), (0.7f, 5, 5, 0)), new(Head, (0, -4, -4, 0), (0.35f, -4, 4, 0), (0.7f, -4, -4, 0)),
            ],
            new((0, 0, -0.05f, 0), (0.175f, 0, 0, 0), (0.35f, 0, -0.05f, 0), (0.525f, 0, 0, 0), (0.7f, 0, -0.05f, 0))),
        ("Jump",
            [
                new(LegL, (0, -50, 0, 0), (0.6f, -44, 0, 0), (1.2f, -50, 0, 0)), new(LegR, (0, -12, 0, 0), (0.6f, -18, 0, 0), (1.2f, -12, 0, 0)),
                new(FootL, (0, 70, 0, 0), (1.2f, 70, 0, 0)), new(FootR, (0, 40, 0, 0), (1.2f, 40, 0, 0)),
                new(ArmL, (0, -30, 0, 75), (0.6f, -30, 0, 65), (1.2f, -30, 0, 75)), new(ArmR, (0, -30, 0, -75), (0.6f, -30, 0, -65), (1.2f, -30, 0, -75)),
                new(HandL, (0, -25, 0, 0), (1.2f, -25, 0, 0)), new(HandR, (0, -25, 0, 0), (1.2f, -25, 0, 0)), new(Spine, (0, 8, 0, 0), (1.2f, 8, 0, 0)),
            ],
            new((0, 0, 0, 0), (1.2f, 0, 0, 0))),
        ("Fall",
            [
                new(Hips, (0, 0, 0, 0), (0.25f, -25, 0, 0), (0.6f, -88, 0, 0), (1.2f, -88, 0, 0)),
                new(ArmL, (0, 0, 0, 10), (0.25f, -100, 0, 40), (0.7f, 10, 0, 80), (1.2f, 10, 0, 80)), new(ArmR, (0, 0, 0, -10), (0.25f, -100, 0, -40), (0.7f, 10, 0, -80), (1.2f, 10, 0, -80)),
                new(LegL, (0, 0, 0, 0), (0.25f, -40, 0, 0), (0.7f, -4, 0, 8), (1.2f, -4, 0, 8)), new(LegR, (0, 0, 0, 0), (0.25f, -20, 0, 0), (0.7f, -4, 0, -8), (1.2f, -4, 0, -8)),
                new(Head, (0, 0, 0, 0), (0.25f, 20, 0, 0), (0.7f, 0, 25, 0), (1.2f, 0, 25, 0)),
            ],
            new((0, 0, 0, 0), (0.25f, 0, 0.05f, -0.1f), (0.6f, 0, -0.55f, -0.3f), (1.2f, 0, -0.55f, -0.3f))),
        ("Cheer",
            [
                new(ArmL, (0, 0, 0, 10), (0.25f, 0, 0, 160), (0.55f, 0, 0, 140), (0.85f, 0, 0, 165), (1.15f, 0, 0, 140), (1.5f, 0, 0, 160)),
                new(ArmR, (0, 0, 0, -10), (0.25f, 0, 0, -160), (0.55f, 0, 0, -140), (0.85f, 0, 0, -165), (1.15f, 0, 0, -140), (1.5f, 0, 0, -160)),
                new(LegL, (0, 0, 0, 0), (0.25f, -20, 0, 6), (0.55f, 0, 0, 6), (0.85f, -20, 0, 6), (1.15f, 0, 0, 6), (1.5f, 0, 0, 6)),
                new(LegR, (0, 0, 0, 0), (0.25f, -20, 0, -6), (0.55f, 0, 0, -6), (0.85f, -20, 0, -6), (1.15f, 0, 0, -6), (1.5f, 0, 0, -6)),
                new(FootL, (0, 0, 0, 0), (0.25f, 40, 0, 0), (0.55f, 0, 0, 0), (0.85f, 40, 0, 0), (1.15f, 0, 0, 0), (1.5f, 0, 0, 0)),
                new(FootR, (0, 0, 0, 0), (0.25f, 40, 0, 0), (0.55f, 0, 0, 0), (0.85f, 40, 0, 0), (1.15f, 0, 0, 0), (1.5f, 0, 0, 0)),
                new(Head, (0, 0, 0, 0), (0.25f, -15, 0, 0), (0.85f, -15, 0, 8), (1.5f, -15, 0, 0)),
            ],
            new((0, 0, 0, 0), (0.25f, 0, 0.18f, 0), (0.55f, 0, 0, 0), (0.85f, 0, 0.18f, 0), (1.15f, 0, 0, 0), (1.5f, 0, 0, 0))),
        // Made to be played on the left arm only, while the rest walks or stands.
        ("Wave",
            [
                new(ArmL, (0, 0, 0, 10), (0.25f, 0, 0, 135), (1.55f, 0, 0, 135), (1.8f, 0, 0, 10)),
                new(HandL, (0, 0, 0, 0), (0.25f, 0, 0, 45), (0.5f, 0, 0, -15), (0.75f, 0, 0, 45), (1, 0, 0, -15), (1.25f, 0, 0, 45), (1.55f, 0, 0, 0), (1.8f, 0, 0, 0)),
            ],
            new((0, 0, 0, 0), (1.8f, 0, 0, 0))),
    ];

    /// <summary>The whole .glb file.</summary>
    public static byte[] Glb()
    {
        var data = new MemoryStream();
        var views = new JsonArray();
        var accessors = new JsonArray();
        int Store(byte[] bytes, int count, int componentType, string type, Action<JsonObject>? more = null)
        {
            while (data.Length % 4 != 0) data.WriteByte(0);
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = data.Length, ["byteLength"] = bytes.Length });
            data.Write(bytes);
            var accessor = new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            more?.Invoke(accessor);
            accessors.Add(accessor);
            return accessors.Count - 1;
        }
        static byte[] Bytes(IEnumerable<float> numbers) => numbers.SelectMany(BitConverter.GetBytes).ToArray();
        static JsonArray List(params float[] numbers) => new(numbers.Select(n => (JsonNode)(double)n).ToArray());

        var primitives = new JsonArray();
        var parts = Build();
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            int n = p.Points.Count;
            var (low, high) = (p.Points.Aggregate(Vector3.Min), p.Points.Aggregate(Vector3.Max));
            primitives.Add(new JsonObject
            {
                ["attributes"] = new JsonObject
                {
                    ["POSITION"] = Store(Bytes(p.Points.SelectMany(v => new[] { v.X, v.Y, v.Z })), n, 5126, "VEC3", a => { a["min"] = List(low.X, low.Y, low.Z); a["max"] = List(high.X, high.Y, high.Z); }),
                    ["NORMAL"] = Store(Bytes(p.Normals.SelectMany(v => new[] { v.X, v.Y, v.Z })), n, 5126, "VEC3"),
                    ["JOINTS_0"] = Store(p.Follows.SelectMany(f => new byte[] { f.A, f.B, 0, 0 }).ToArray(), n, 5121, "VEC4"),
                    ["WEIGHTS_0"] = Store(Bytes(p.Follows.SelectMany(f => new[] { 1 - f.ShareOfB, f.ShareOfB, 0, 0 })), n, 5126, "VEC4"),
                },
                ["indices"] = Store(p.Corners.SelectMany(BitConverter.GetBytes).ToArray(), p.Corners.Count, 5123, "SCALAR"),
                ["material"] = i,
            });
        }

        var nodes = new JsonArray();
        for (int i = 0; i < Bones.Length; i++)
        {
            var node = new JsonObject { ["name"] = Bones[i].Name, ["translation"] = List(Bones[i].At.X, Bones[i].At.Y, Bones[i].At.Z) };
            var children = Enumerable.Range(0, Bones.Length).Where(c => Bones[c].Parent == i).Select(c => (JsonNode)c).ToArray();
            if (children.Length > 0) node["children"] = new JsonArray(children);
            nodes.Add(node);
        }
        nodes.Add(new JsonObject { ["name"] = "Robot", ["mesh"] = 0, ["skin"] = 0 });
        int binds = Store(Bytes(Enumerable.Range(0, Bones.Length).SelectMany(i => { var at = Place(i); return new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -at.X, -at.Y, -at.Z, 1 }; })), Bones.Length, 5126, "MAT4");

        var animations = new JsonArray();
        foreach (var (name, turns, hips) in Animations)
        {
            var channels = new JsonArray();
            var samplers = new JsonArray();
            void Track(int node, string path, float[] times, IEnumerable<float> values, string type)
            {
                samplers.Add(new JsonObject
                {
                    ["input"] = Store(Bytes(times), times.Length, 5126, "SCALAR", a => { a["min"] = List(times[0]); a["max"] = List(times[^1]); }),
                    ["output"] = Store(Bytes(values), times.Length, 5126, type), ["interpolation"] = "LINEAR",
                });
                channels.Add(new JsonObject { ["sampler"] = samplers.Count - 1, ["target"] = new JsonObject { ["node"] = node, ["path"] = path } });
            }
            foreach (var t in turns)
                Track(t.Bone, "rotation", t.Keys.Select(k => k.Time).ToArray(), t.Keys.SelectMany(k =>
                {
                    const float Rad = MathF.PI / 180;
                    var q = Quaternion.CreateFromYawPitchRoll(k.Y * Rad, k.X * Rad, k.Z * Rad);
                    return new[] { q.X, q.Y, q.Z, q.W };
                }), "VEC4");
            var at = Bones[Hips].At;
            Track(Hips, "translation", hips.Keys.Select(k => k.Time).ToArray(), hips.Keys.SelectMany(k => new[] { at.X + k.X, at.Y + k.Y, at.Z + k.Z }), "VEC3");
            animations.Add(new JsonObject { ["name"] = name, ["channels"] = channels, ["samplers"] = samplers });
        }

        while (data.Length % 4 != 0) data.WriteByte(0);
        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = EngineInfo.ProductName },
            ["scene"] = 0, ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0, Bones.Length) }), ["nodes"] = nodes,
            ["meshes"] = new JsonArray(new JsonObject { ["name"] = "Robot", ["primitives"] = primitives }),
            ["skins"] = new JsonArray(new JsonObject { ["inverseBindMatrices"] = binds, ["skeleton"] = 0, ["joints"] = new JsonArray(Enumerable.Range(0, Bones.Length).Select(i => (JsonNode)i).ToArray()) }),
            ["materials"] = new JsonArray(Paints.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name,
                ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = List(m.Color.R, m.Color.G, m.Color.B, 1), ["metallicFactor"] = (double)m.Metallic, ["roughnessFactor"] = (double)m.Roughness },
            }).ToArray()),
            ["animations"] = animations, ["accessors"] = accessors, ["bufferViews"] = views, ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length }),
        };
        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        int padded = (json.Length + 3) / 4 * 4;
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + padded + 8 + data.Length));
        w.Write((uint)padded); w.Write(0x4E4F534Au); w.Write(json);
        for (int i = json.Length; i < padded; i++) w.Write((byte)' ');
        w.Write((uint)data.Length); w.Write(0x004E4942u); w.Write(data.ToArray());
        return file.ToArray();
    }
}
