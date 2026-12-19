using System.Numerics;
using Silk.NET.OpenGL;
using Tessera.Core;
using Tessera.Rendering2D;

namespace Tessera.Rendering.Rendering2D;

/// <summary>
/// Batches textured quads into large vertex buffers and draws them with as few draw calls as possible (one per texture
/// change). Vertices are transformed on the CPU into world space; the shader applies the camera's view-projection.
/// </summary>
public sealed unsafe class SpriteBatch : IDisposable
{
    private const int MaxQuads = 4096;
    private const int FloatsPerVertex = 8; // x, y, u, v, r, g, b, a

    private const string VertexSource = """
        #version 330 core
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColor;
        uniform mat4 uViewProj;
        out vec2 vUv;
        out vec4 vColor;
        void main() {
            vUv = aUv;
            vColor = aColor;
            gl_Position = uViewProj * vec4(aPos, 0.0, 1.0);
        }
        """;

    private const string FragmentSource = """
        #version 330 core
        in vec2 vUv;
        in vec4 vColor;
        uniform sampler2D uTexture;
        uniform bool uDistanceField;
        uniform bool uMultiply;
        uniform bool uScreen;
        out vec4 FragColor;
        void main() {
            vec4 t = texture(uTexture, vUv);
            float soft = max(fwidth(t.r) * 0.7, 0.001); // about one screen pixel, whatever the size
            FragColor = uDistanceField ? vec4(vColor.rgb, vColor.a * smoothstep(0.5 - soft, 0.5 + soft, t.r)) : t * vColor;
            if (uMultiply) FragColor = vec4(mix(vec3(1.0), FragColor.rgb, FragColor.a), 1.0);
            if (uScreen) FragColor.rgb = clamp(FragColor.rgb, 0.0, 1.0) * FragColor.a;
        }
        """;

    private readonly GL _gl;
    private readonly uint _vao, _vbo, _ebo, _program;
    private readonly int _viewProjLocation, _distanceFieldLocation, _multiplyLocation, _screenLocation;
    private readonly float[] _vertices = new float[MaxQuads * 4 * FloatsPerVertex];
    private int _quadCount;
    private Texture2D? _currentTexture;
    private SpriteBlend _blend;
    private bool _begun;

    public SpriteBatch(GL gl)
    {
        _gl = gl;
        WhiteTexture = Texture2D.CreateSolid(gl, 255, 255, 255, 255);
        _program = CreateProgram();
        _viewProjLocation = _gl.GetUniformLocation(_program, "uViewProj");
        _distanceFieldLocation = _gl.GetUniformLocation(_program, "uDistanceField");
        _multiplyLocation = _gl.GetUniformLocation(_program, "uMultiply");
        _screenLocation = _gl.GetUniformLocation(_program, "uScreen");

        _vao = _gl.GenVertexArray();
        _gl.BindVertexArray(_vao);
        _vbo = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_vertices.Length * sizeof(float)), null, BufferUsageARB.DynamicDraw);

        var indices = new uint[MaxQuads * 6];
        for (uint q = 0, v = 0, i = 0; q < MaxQuads; q++, v += 4)
        {
            indices[i++] = v; indices[i++] = v + 1; indices[i++] = v + 2;
            indices[i++] = v + 2; indices[i++] = v + 3; indices[i++] = v;
        }
        _ebo = _gl.GenBuffer();
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
        fixed (uint* p = indices)
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(indices.Length * sizeof(uint)), p, BufferUsageARB.StaticDraw);

        uint stride = FloatsPerVertex * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)(2 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, (void*)(4 * sizeof(float)));
        _gl.BindVertexArray(0);
    }

    /// <summary>1x1 white texture used for untextured (solid color) sprites.</summary>
    public Texture2D WhiteTexture { get; }

    /// <summary>Number of draw calls issued since the last <see cref="ResetCounts"/>.</summary>
    public int DrawCalls { get; private set; }

    /// <summary>Number of quads submitted since the last <see cref="ResetCounts"/>.</summary>
    public int QuadsDrawn { get; private set; }

    /// <summary>Starts counting draw calls and quads for a new frame (a frame can have several Begin/End passes).</summary>
    public void ResetCounts()
    {
        DrawCalls = 0;
        QuadsDrawn = 0;
    }

    public void Begin(Matrix4x4 viewProjection)
    {
        if (_begun) throw new InvalidOperationException("SpriteBatch.Begin called twice without End.");
        _begun = true;
        _gl.UseProgram(_program);
        _gl.UniformMatrix4(_viewProjLocation, 1, false, (float*)&viewProjection);
        _gl.Enable(EnableCap.Blend);
        ApplyBlend(SpriteBlend.Alpha);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Disable(EnableCap.CullFace);
    }

    /// <summary>How the next quads are mixed with what is already drawn. Starts as Alpha with every <see cref="Begin"/>.</summary>
    public SpriteBlend Blend
    {
        get => _blend;
        set
        {
            if (_blend == value) return;
            Flush();
            ApplyBlend(value);
        }
    }

    private void ApplyBlend(SpriteBlend blend)
    {
        _blend = blend;
        _gl.Uniform1(_multiplyLocation, blend == SpriteBlend.Multiply ? 1 : 0);
        _gl.Uniform1(_screenLocation, blend == SpriteBlend.Screen ? 1 : 0);
        if (blend == SpriteBlend.Multiply) _gl.BlendFunc(BlendingFactor.DstColor, BlendingFactor.Zero);
        else if (blend == SpriteBlend.Screen) _gl.BlendFunc(BlendingFactor.One, BlendingFactor.OneMinusSrcColor);
        else _gl.BlendFunc(BlendingFactor.SrcAlpha, blend == SpriteBlend.Additive ? BlendingFactor.One : BlendingFactor.OneMinusSrcAlpha);
    }

    /// <summary>Queues a quad given its 4 world-space corners (BL, BR, TR, TL).</summary>
    public void Draw(Texture2D? texture, ReadOnlySpan<Vector2> corners, Color color, bool flipX = false, bool flipY = false)
        => Draw(texture, corners, color, new Vector4(0, 0, 1, 1), flipX, flipY);

    /// <summary>
    /// Queues a quad with a texture sub-region. <paramref name="uv"/> = (left, top, right, bottom) in 0..1 texture space
    /// (v = 0 is the top row of the image).
    /// </summary>
    public void Draw(Texture2D? texture, ReadOnlySpan<Vector2> corners, Color color, Vector4 uv, bool flipX = false, bool flipY = false)
    {
        if (!_begun) throw new InvalidOperationException("Call Begin before Draw.");
        texture ??= WhiteTexture;
        if (_currentTexture != texture || _quadCount == MaxQuads) Flush();
        _currentTexture = texture;

        float u0 = flipX ? uv.Z : uv.X, u1 = flipX ? uv.X : uv.Z;
        // Images are stored top row first: the quad's bottom edge samples the region's bottom (uv.W).
        float vb = flipY ? uv.Y : uv.W, vt = flipY ? uv.W : uv.Y;
        int o = _quadCount * 4 * FloatsPerVertex;
        Put(ref o, corners[0], u0, vb, color);
        Put(ref o, corners[1], u1, vb, color);
        Put(ref o, corners[2], u1, vt, color);
        Put(ref o, corners[3], u0, vt, color);
        _quadCount++;
        QuadsDrawn++;
    }

    private void Put(ref int o, Vector2 p, float u, float v, Color c)
    {
        _vertices[o++] = p.X; _vertices[o++] = p.Y;
        _vertices[o++] = u; _vertices[o++] = v;
        _vertices[o++] = c.R; _vertices[o++] = c.G; _vertices[o++] = c.B; _vertices[o++] = c.A;
    }

    public void End()
    {
        Flush();
        _begun = false;
        _currentTexture = null;
    }

    private void Flush()
    {
        if (_quadCount == 0 || _currentTexture is null) return;
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        fixed (float* p = _vertices)
            _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(_quadCount * 4 * FloatsPerVertex * sizeof(float)), p);
        _currentTexture.Bind();
        _gl.Uniform1(_distanceFieldLocation, _currentTexture.IsDistanceField ? 1 : 0);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)(_quadCount * 6), DrawElementsType.UnsignedInt, (void*)0);
        _quadCount = 0;
        DrawCalls++;
    }

    private uint CreateProgram()
    {
        uint Compile(ShaderType type, string src)
        {
            var s = _gl.CreateShader(type);
            _gl.ShaderSource(s, src);
            _gl.CompileShader(s);
            _gl.GetShader(s, ShaderParameterName.CompileStatus, out var ok);
            if (ok == 0) throw new InvalidOperationException($"{type} compile failed: {_gl.GetShaderInfoLog(s)}");
            return s;
        }
        var vs = Compile(ShaderType.VertexShader, VertexSource);
        var fs = Compile(ShaderType.FragmentShader, FragmentSource);
        var prog = _gl.CreateProgram();
        _gl.AttachShader(prog, vs);
        _gl.AttachShader(prog, fs);
        _gl.LinkProgram(prog);
        _gl.GetProgram(prog, ProgramPropertyARB.LinkStatus, out var linked);
        if (linked == 0) throw new InvalidOperationException($"Shader link failed: {_gl.GetProgramInfoLog(prog)}");
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        _gl.UseProgram(prog);
        _gl.Uniform1(_gl.GetUniformLocation(prog, "uTexture"), 0);
        return prog;
    }

    public void Dispose()
    {
        WhiteTexture.Dispose();
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteBuffer(_ebo);
        _gl.DeleteVertexArray(_vao);
        _gl.DeleteProgram(_program);
    }
}
