using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;
using Tessera.Rendering3D;

namespace Tessera.Rendering.Rendering3D;

/// <summary>
/// Puts mesh parts that differ only in place, color and material values into one draw call: a wood of a hundred equal trees is one call, not
/// a hundred. What differs per object goes into a buffer that the vertex shaders read from (attributes 5 to 14, see <see cref="Shader"/>).
/// Batches are drawn in the order of their first object, and the objects of a batch in the order of the scene.
/// </summary>
internal sealed unsafe class InstanceBatches(GL gl) : IDisposable
{
    /// <summary>For both vertex shaders: what is different for every object.</summary>
    public const string Shader = """
        layout(location = 5) in mat4 iModel;
        layout(location = 9) in vec4 iNormalX;  // columns of the normal matrix; w: the first bone, -1 = not animated
        layout(location = 10) in vec4 iNormalY;
        layout(location = 11) in vec4 iNormalZ;
        layout(location = 12) in vec4 iBaseColor;
        layout(location = 13) in vec4 iEmissive; // w: 1 = without light
        layout(location = 14) in vec4 iSurface;  // metal, roughness, tiling

        """;

    private const uint FirstSlot = 5;
    private const int Slots = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct Instance
    {
        public Matrix4x4 World;
        public Vector4 NormalX, NormalY, NormalZ, BaseColor, Emissive, Surface;
    }

    /// <summary>One draw call.</summary>
    internal sealed class Batch
    {
        public Mesh Mesh = null!;
        public SubMesh Part;
        public ModelRig? Rig;
        public string? TextureId;
        public ModelPicture? Picture;
        public int First;
        public readonly List<int> Draws = [];
    }

    private readonly record struct Key(Mesh Mesh, int Start, ModelRig? Rig, string? TextureId, ModelPicture? Picture);

    private uint _buffer; // made by the first upload, so that grouping can be tested without a graphics card
    private readonly Dictionary<Key, Batch> _byKey = [];
    private readonly List<Batch> _batches = [];
    private readonly Stack<Batch> _spare = new();
    private Instance[] _instances = new Instance[256];
    private int _count;

    /// <summary>The batches made since the last <see cref="Clear"/>, in drawing order.</summary>
    public IReadOnlyList<Batch> All => _batches;

    public void Clear()
    {
        foreach (var b in _batches)
        {
            b.Draws.Clear();
            (b.Mesh, b.Part, b.Rig, b.Picture) = (null!, default, null, null); // a mesh that is no longer used can go
            _spare.Push(b);
        }
        _batches.Clear();
        _byKey.Clear();
        _count = 0;
    }

    /// <param name="index">The draw's place in the queue.</param>
    /// <param name="together">False for see-through things: they have to be drawn one after the other.</param>
    public void Add(in MeshDraw d, int index, bool textured, bool together, bool animated)
    {
        var key = new Key(d.Mesh, d.Part.Start, animated ? d.Pose!.Rig : null, textured ? d.Surface.TextureId : null, textured && d.Surface.TextureId is null ? d.Surface.Picture : null);
        if (!together || !_byKey.TryGetValue(key, out var batch))
        {
            batch = _spare.TryPop(out var used) ? used : new Batch();
            (batch.Mesh, batch.Part, batch.Rig, batch.TextureId, batch.Picture) = (d.Mesh, d.Part, key.Rig, key.TextureId, key.Picture);
            _batches.Add(batch);
            if (together) _byKey[key] = batch;
        }
        batch.Draws.Add(index);
    }

    /// <summary>Hands everything that was added to the graphics card.</summary>
    public void Upload(ReadOnlySpan<MeshDraw> draws, Dictionary<ModelPose, int> firstBone, bool shadowsOnly)
    {
        foreach (var batch in _batches)
        {
            batch.First = _count;
            if (_instances.Length < _count + batch.Draws.Count) Array.Resize(ref _instances, Math.Max(_instances.Length * 2, _count + batch.Draws.Count));
            foreach (var index in batch.Draws)
            {
                ref readonly var d = ref draws[index];
                ref var i = ref _instances[_count++];
                i.World = d.World;
                i.NormalX.W = batch.Rig is not null ? firstBone[d.Pose!] : -1;
                if (shadowsOnly) continue;
                Matrix4x4.Invert(d.World, out var inv);
                var s = d.Surface;
                i.NormalX = new(inv.M11, inv.M21, inv.M31, i.NormalX.W);
                i.NormalY = new(inv.M12, inv.M22, inv.M32, 0);
                i.NormalZ = new(inv.M13, inv.M23, inv.M33, 0);
                i.BaseColor = new(s.BaseColor.R, s.BaseColor.G, s.BaseColor.B, s.BaseColor.A);
                i.Emissive = new(s.Emissive.R, s.Emissive.G, s.Emissive.B, s.Unlit ? 1 : 0);
                i.Surface = new(s.Metallic, Math.Clamp(s.Roughness, 0.04f, 1f), s.Tiling.X, s.Tiling.Y);
            }
        }
        if (_count == 0) return;
        if (_buffer == 0) _buffer = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
        fixed (Instance* p = _instances)
            gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_count * sizeof(Instance)), p, BufferUsageARB.StreamDraw);
    }

    /// <summary>Draws one batch. Its vertex array has to be bound.</summary>
    public void Draw(Batch batch)
    {
        // OpenGL 3.3 cannot start in the middle of a buffer of instances, so the attributes are pointed at the batch's first one.
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _buffer);
        for (int slot = 0; slot < Slots; slot++)
        {
            gl.EnableVertexAttribArray(FirstSlot + (uint)slot);
            gl.VertexAttribPointer(FirstSlot + (uint)slot, 4, VertexAttribPointerType.Float, false, (uint)sizeof(Instance), (void*)((nint)batch.First * sizeof(Instance) + slot * sizeof(Vector4)));
            gl.VertexAttribDivisor(FirstSlot + (uint)slot, 1);
        }
        gl.DrawElementsInstanced(PrimitiveType.Triangles, (uint)batch.Part.Count, DrawElementsType.UnsignedInt, (void*)(batch.Part.Start * sizeof(int)), (uint)batch.Draws.Count);
    }

    public void Dispose() { if (_buffer != 0) gl.DeleteBuffer(_buffer); }
}
