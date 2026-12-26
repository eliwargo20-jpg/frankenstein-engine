using System.Numerics;

namespace Tessera.Rendering3D;

/// <summary>A picture that came inside or next to a model file: the PNG or JPG file as it was, and an id that is the same for the same picture.</summary>
public sealed record ModelPicture(string Id, byte[] File);

/// <summary>One part of a model's skeleton, and how it stands when nothing plays. Parents come before their children.</summary>
/// <param name="Fixed">Set when the file gave a matrix that can't be split into place, rotation and size. Such a part can't be animated.</param>
public sealed record ModelNode(string Name, int Parent, Vector3 Place, Quaternion Turn, Vector3 Size, Matrix4x4? Fixed = null)
{
    /// <summary>False for a mesh that only hangs on a body part, such as a sword or a helmet.</summary>
    public bool IsBodyPart { get; init; } = true;
}

/// <summary>What moves points of the mesh: a node, the step from the points' own space to the node's, and the box around the points it moves.</summary>
public readonly record struct ModelBone(int Node, Matrix4x4 Bind, BoundingBox Reach);

/// <summary>What a track of an animation changes.</summary>
public enum TrackKind { Place, Turn, Size }

/// <summary>How values between two keys are found.</summary>
public enum TrackSteps { Smooth, Jump, Curve }

/// <summary>The keys of one node. With <see cref="TrackSteps.Curve"/> every key has three values: the way in, the value and the way out.</summary>
public sealed record ModelTrack(int Node, TrackKind Kind, TrackSteps Steps, float[] Times, Vector4[] Values)
{
    public Vector4 At(float time)
    {
        int last = Times.Length - 1, per = Steps == TrackSteps.Curve ? 3 : 1, mid = per == 3 ? 1 : 0;
        if (time <= Times[0]) return Values[mid];
        if (time >= Times[last]) return Values[last * per + mid];
        int low = 0, high = last;
        while (high - low > 1) { int m = (low + high) / 2; if (Times[m] <= time) low = m; else high = m; }
        var a = Values[low * per + mid];
        if (Steps == TrackSteps.Jump) return a;
        var b = Values[high * per + mid];
        float span = Times[high] - Times[low], t = span > 0 ? (time - Times[low]) / span : 0;
        if (Steps == TrackSteps.Curve)
        {
            float t2 = t * t, t3 = t2 * t;
            return (2 * t3 - 3 * t2 + 1) * a + span * (t3 - 2 * t2 + t) * Values[low * 3 + 2] + (3 * t2 - 2 * t3) * b + span * (t3 - t2) * Values[high * 3];
        }
        if (Kind != TrackKind.Turn) return Vector4.Lerp(a, b, t);
        var q = Quaternion.Slerp(new Quaternion(a.X, a.Y, a.Z, a.W), new Quaternion(b.X, b.Y, b.Z, b.W), t);
        return new Vector4(q.X, q.Y, q.Z, q.W);
    }
}

/// <summary>An animation of a model, such as "Walk".</summary>
/// <param name="FullName">The name in the file. Some programs put the skeleton's name in front ("Armature|Walk").</param>
public sealed record ModelAnimation(string Name, string FullName, float Seconds, IReadOnlyList<ModelTrack> Tracks)
{
    public bool Matches(string? name) => string.Equals(Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(FullName, name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The skeleton and the animations of a model file. The points here are in their own space, before a bone moves them; the mesh itself has them
/// as the model stands when nothing plays. Never changes after loading and is shared; what is different for each object is in <see cref="ModelPose"/>.
/// </summary>
public sealed class ModelRig(IReadOnlyList<ModelNode> nodes, IReadOnlyList<ModelBone> bones, Vector3[] points, Vector3[] normals, ushort[] boneOf, float[] weights, IReadOnlyList<ModelAnimation> animations)
{
    /// <summary>More than this many bones are not animated.</summary>
    public const int MaxBones = 4096;

    public IReadOnlyList<ModelNode> Nodes { get; } = nodes;
    public IReadOnlyList<ModelBone> Bones { get; } = bones;
    public Vector3[] Points { get; } = points;
    public Vector3[] Normals { get; } = normals;
    /// <summary>Four bones for each point.</summary>
    public ushort[] BoneOf { get; } = boneOf;
    /// <summary>How much each of the four bones moves the point. They add up to 1.</summary>
    public float[] Weights { get; } = weights;
    public IReadOnlyList<ModelAnimation> Animations { get; } = animations;

    /// <summary>Where each node is in the model when nothing plays.</summary>
    internal Matrix4x4[] Rest { get; } = RestOf(nodes);

    /// <summary>The names of the body parts, such as "Left Hand". Something can be attached to them, or an animation played on one.</summary>
    public IReadOnlyList<string> BodyParts { get; } = nodes.Where(n => n.IsBodyPart).Select(n => n.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static Matrix4x4[] RestOf(IReadOnlyList<ModelNode> nodes)
    {
        var world = new Matrix4x4[nodes.Count];
        for (int i = 0; i < world.Length; i++)
        {
            var n = nodes[i];
            var local = n.Fixed ?? ModelPose.Local(n.Place, n.Turn, n.Size);
            world[i] = n.Parent < 0 ? local : local * world[n.Parent];
        }
        return world;
    }

    /// <summary>The number of a body part, or -1. Upper and lower case don't matter.</summary>
    public int FindPart(string? name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i < Nodes.Count; i++) if (string.Equals(Nodes[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>Marks a part and everything that hangs on it.</summary>
    internal bool[] From(int part)
    {
        var inside = new bool[Nodes.Count];
        for (int i = part; i < inside.Length; i++) inside[i] = i == part || Nodes[i].Parent >= 0 && inside[Nodes[i].Parent];
        return inside;
    }

    public ModelAnimation? Find(string? name)
    {
        foreach (var a in Animations) if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
        foreach (var a in Animations) if (a.Matches(name)) return a;
        return null;
    }

    /// <summary>Moves a point and its normal with a mix of bones. The normal is right for bones with different sizes too.</summary>
    internal static (Vector3 Point, Vector3 Normal) Move(ReadOnlySpan<Matrix4x4> bones, ReadOnlySpan<ushort> boneOf, ReadOnlySpan<float> weights, Vector3 point, Vector3 normal)
    {
        var m = bones[boneOf[0]] * weights[0];
        for (int i = 1; i < 4; i++) if (weights[i] > 0) m += bones[boneOf[i]] * weights[i];
        var x = new Vector3(m.M11, m.M12, m.M13); var y = new Vector3(m.M21, m.M22, m.M23); var z = new Vector3(m.M31, m.M32, m.M33);
        var n = Vector3.Cross(y, z) * normal.X + Vector3.Cross(z, x) * normal.Y + Vector3.Cross(x, y) * normal.Z;
        if (Vector3.Dot(x, Vector3.Cross(y, z)) < 0) n = -n;
        return (Vector3.Transform(point, m), n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY);
    }
}

/// <summary>An animation that plays on a part of the body only, on top of the one of the whole model.</summary>
/// <param name="Nodes">The nodes that it moves.</param>
/// <param name="Share">From 0 to 1: how much of it is seen.</param>
internal readonly record struct ModelLayer(ModelAnimation Animation, float Time, float Share, bool[] Nodes);

/// <summary>How the skeleton of one object stands right now.</summary>
public sealed class ModelPose(Mesh mesh, ModelRig rig)
{
    private readonly (Vector3 Place, Quaternion Turn, Vector3 Size)[] _now = Rest(rig);
    private readonly (Vector3 Place, Quaternion Turn, Vector3 Size)[] _from = Rest(rig);
    private readonly (Vector3 Place, Quaternion Turn, Vector3 Size)[] _whole = Rest(rig); // without what plays on a part only
    private readonly (Vector3 Place, Quaternion Turn, Vector3 Size)[] _layer = Rest(rig);
    private readonly Matrix4x4[] _world = [.. rig.Rest];
    private readonly Matrix4x4[] _bones = new Matrix4x4[rig.Bones.Count];
    private Vector3[]? _points, _normals;
    private bool _moved = true;

    public Mesh Mesh { get; } = mesh;
    public ModelRig Rig { get; } = rig;
    /// <summary>What moves the points: from their own space to the model's.</summary>
    public ReadOnlySpan<Matrix4x4> Bones => _bones;
    /// <summary>A box around the model as it stands now. It can be a little larger than needed.</summary>
    public BoundingBox Bounds { get; private set; } = mesh.Bounds;

    private static (Vector3, Quaternion, Vector3)[] Rest(ModelRig rig) => rig.Nodes.Select(n => (n.Place, n.Turn, n.Size)).ToArray();

    internal static Matrix4x4 Local(Vector3 place, Quaternion turn, Vector3 size) => Matrix4x4.CreateScale(size) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(place);

    /// <summary>Where a node is in the model now.</summary>
    internal Matrix4x4 PlaceOf(int node) => _world[node];

    /// <summary>The next <see cref="Set"/> can start from how the model stands now.</summary>
    public void Remember() => _whole.CopyTo(_from, 0);

    private void Read(ModelAnimation? animation, float time, (Vector3 Place, Quaternion Turn, Vector3 Size)[] into, bool[]? only)
    {
        for (int i = 0; i < into.Length; i++) { var n = Rig.Nodes[i]; into[i] = (n.Place, n.Turn, n.Size); }
        if (animation is null) return;
        foreach (var track in animation.Tracks)
        {
            if (only is not null && !only[track.Node]) continue;
            var v = track.At(time);
            ref var part = ref into[track.Node];
            if (track.Kind == TrackKind.Place) part.Place = new(v.X, v.Y, v.Z);
            else if (track.Kind == TrackKind.Size) part.Size = new(v.X, v.Y, v.Z);
            else { var q = new Quaternion(v.X, v.Y, v.Z, v.W); part.Turn = q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity; }
        }
    }

    private static (Vector3, Quaternion, Vector3) Mix((Vector3 Place, Quaternion Turn, Vector3 Size) a, (Vector3 Place, Quaternion Turn, Vector3 Size) b, float share) =>
        (Vector3.Lerp(a.Place, b.Place, share), Quaternion.Slerp(a.Turn, b.Turn, share), Vector3.Lerp(a.Size, b.Size, share));

    /// <summary>Stands like the animation at this time. Below 1, <paramref name="share"/> mixes it with what <see cref="Remember"/> kept.</summary>
    public void Set(ModelAnimation animation, float time, float share = 1) => Set(animation, time, share, []);

    /// <summary>The same with animations of body parts on top, in this order. Without an animation the rest stands as if nothing plays.</summary>
    internal void Set(ModelAnimation? animation, float time, float share, ReadOnlySpan<ModelLayer> layers)
    {
        Read(animation, time, _now, null);
        if (share < 1) for (int i = 0; i < _now.Length; i++) _now[i] = Mix(_from[i], _now[i], share);
        _now.CopyTo(_whole, 0);
        foreach (var layer in layers)
        {
            Read(layer.Animation, layer.Time, _layer, layer.Nodes);
            for (int i = 0; i < _now.Length; i++) if (layer.Nodes[i]) _now[i] = layer.Share >= 1 ? _layer[i] : Mix(_now[i], _layer[i], layer.Share);
        }

        for (int i = 0; i < _now.Length; i++)
        {
            var node = Rig.Nodes[i];
            var local = node.Fixed ?? Local(_now[i].Place, _now[i].Turn, _now[i].Size);
            _world[i] = node.Parent < 0 ? local : local * _world[node.Parent];
        }
        var bounds = BoundingBox.Empty;
        for (int i = 0; i < _bones.Length; i++)
        {
            var bone = Rig.Bones[i];
            _bones[i] = bone.Bind * _world[bone.Node];
            if (!bone.Reach.IsEmpty) bounds = bounds.Include(bone.Reach.Transform(_bones[i]));
        }
        Bounds = bounds;
        _moved = true;
    }

    /// <summary>The points and normals as they stand now, for what doesn't draw with the graphics card: the editor's view and picking.</summary>
    public (Vector3[] Points, Vector3[] Normals) Corners()
    {
        if (!_moved && _points is not null) return (_points, _normals!);
        int count = Rig.Points.Length;
        _points ??= new Vector3[count];
        _normals ??= new Vector3[count];
        for (int i = 0; i < count; i++)
            (_points[i], _normals[i]) = ModelRig.Move(_bones, Rig.BoneOf.AsSpan(i * 4, 4), Rig.Weights.AsSpan(i * 4, 4), Rig.Points[i], Rig.Normals[i]);
        _moved = false;
        return (_points, _normals);
    }
}
