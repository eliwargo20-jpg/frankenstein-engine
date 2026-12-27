using System.Numerics;
using Silk.NET.OpenGL;
using Tessera.AssetManagement;
using Tessera.Debugging;
using Tessera.Rendering.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;

namespace Tessera.Rendering.Rendering3D;

/// <summary>
/// Forward renderer for 3D scenes (OpenGL 3.3): one pass per mesh part with up to 8 lights, "PBR-lite" shading
/// (Lambert diffuse, GGX specular with Schlick Fresnel from metallic/roughness), base color textures with tiling,
/// emissive, unlit materials, sRGB-correct lighting, and a 2048² shadow map for the first shadow-casting directional
/// light (3×3 PCF). Meshes are uploaded once and cached. The points of animated models are moved in the vertex shaders: the bones of
/// all of them are in one texture, which is filled once per frame.
/// </summary>
public sealed unsafe class SceneRenderer3D : IDisposable
{
    private const int ShadowSize = 2048;

    private readonly GL _gl;
    private readonly AssetDatabase _assets;
    private readonly TextureCache _textures;
    private readonly RenderQueue3D _queue = new();
    private readonly Dictionary<Mesh, GpuMesh> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly uint _program, _shadowProgram;
    private readonly uint _shadowFbo, _shadowTex;
    private readonly Texture2D _white;
    private readonly Dictionary<string, int> _uniforms = new();
    private readonly int _shadowMvp, _shadowFirstBone, _shadowBones;
    private readonly uint _boneTex;
    private readonly Dictionary<ModelPose, int> _firstBone = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ModelRig, GpuMesh> _rigs = new(ReferenceEqualityComparer.Instance);
    private Matrix4x4[] _bones = new Matrix4x4[BonesPerRow];
    /// <summary>Four texels hold a bone, so a row of the texture is 1024 wide, which every graphics card allows.</summary>
    private const int BonesPerRow = 256;
    private const int MaxBoneRows = 1024;

    public SceneRenderer3D(GL gl, AssetDatabase assets, TextureCache? textures = null)
    {
        _gl = gl;
        _assets = assets;
        _textures = textures ?? new TextureCache(gl, assets);
        _white = Texture2D.CreateSolid(gl, 255, 255, 255, 255);
        _program = Link(VertexShader, FragmentShader);
        _shadowProgram = Link(ShadowVertex, ShadowFragment);
        _shadowMvp = gl.GetUniformLocation(_shadowProgram, "uMvp");
        _shadowFirstBone = gl.GetUniformLocation(_shadowProgram, "uFirstBone");
        _shadowBones = gl.GetUniformLocation(_shadowProgram, "uBones");
        _boneTex = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _boneTex);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Nearest);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, 0);

        _shadowTex = gl.GenTexture();
        gl.BindTexture(TextureTarget.Texture2D, _shadowTex);
        gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.DepthComponent24, ShadowSize, ShadowSize, 0, PixelFormat.DepthComponent, PixelType.Float, null);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)GLEnum.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToBorder);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToBorder);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareMode, (int)GLEnum.CompareRefToTexture);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareFunc, (int)GLEnum.Lequal);
        float[] border = [1, 1, 1, 1];
        fixed (float* b = border) gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureBorderColor, b);
        _shadowFbo = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _shadowTex, 0);
        gl.DrawBuffer(DrawBufferMode.None);
        gl.ReadBuffer(ReadBufferMode.None);
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public int LastDrawCalls { get; private set; }
    public int LastTriangles { get; private set; }
    public bool ShadowsEnabled { get; set; } = true;

    public void Render(Scene scene, int width, int height, MeshLibrary meshes, MaterialLibrary materials)
    {
        width = Math.Max(1, width); height = Math.Max(1, height);
        var camera = CameraMath.FindMainCamera(scene);
        var aspect = (float)width / height;
        Matrix4x4 view, proj;
        Vector3 eye;
        if (camera?.GameObject is { } camObj)
        {
            view = CameraMath.View(scene, camObj);
            proj = CameraMath.Projection(camera, aspect);
            eye = scene.GetWorldMatrix(camObj).Translation;
        }
        else
        {
            eye = new Vector3(0, 4, 10);
            view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
            proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, aspect, 0.1f, 1000);
        }
        var bg = camera?.BackgroundColor ?? new Core.Color(0.1f, 0.1f, 0.12f);
        _queue.Build(scene, _assets, meshes, materials, camera);
        LastDrawCalls = 0; LastTriangles = 0;
        UploadBones();

        // ---- shadow pass
        int shadowLight = ShadowsEnabled ? _queue.Lights.FindIndex(l => l.Type == LightType.Directional && l.CastShadows) : -1;
        Matrix4x4 lightViewProj = Matrix4x4.Identity;
        if (shadowLight >= 0 && !_queue.Bounds.IsEmpty)
        {
            lightViewProj = LightMatrix(_queue.Lights[shadowLight].Direction, _queue.Bounds);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
            _gl.Viewport(0, 0, ShadowSize, ShadowSize);
            _gl.Clear(ClearBufferMask.DepthBufferBit);
            _gl.Enable(EnableCap.DepthTest);
            _gl.Enable(EnableCap.CullFace);
            _gl.CullFace(TriangleFace.Front); // reduces acne on lit faces
            _gl.Enable(EnableCap.PolygonOffsetFill);
            _gl.PolygonOffset(1.5f, 2f);
            _gl.UseProgram(_shadowProgram);
            _gl.Uniform1(_shadowBones, 2);
            foreach (var d in _queue.Draws)
            {
                if (!d.HasShadow) continue;
                var mvp = d.World * lightViewProj;
                _gl.UniformMatrix4(_shadowMvp, 1, false, (float*)&mvp);
                DrawPart(d, _shadowFirstBone);
            }
            _gl.Disable(EnableCap.PolygonOffsetFill);
            _gl.CullFace(TriangleFace.Back);
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        // ---- main pass
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        _gl.ClearColor(bg.R, bg.G, bg.B, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.Enable(EnableCap.CullFace);
        _gl.CullFace(TriangleFace.Back);
        _gl.Disable(EnableCap.Blend);
        _gl.UseProgram(_program);

        var viewProj = view * proj;
        SetMatrix("uViewProj", viewProj);
        SetMatrix("uLightViewProj", lightViewProj);
        _gl.Uniform3(U("uEye"), eye.X, eye.Y, eye.Z);
        _gl.Uniform3(U("uAmbient"), _queue.Ambient.X, _queue.Ambient.Y, _queue.Ambient.Z);
        _gl.Uniform1(U("uLightCount"), _queue.Lights.Count);
        _gl.Uniform1(U("uShadowLight"), shadowLight);
        for (int i = 0; i < _queue.Lights.Count; i++)
        {
            var l = _queue.Lights[i];
            _gl.Uniform4(U($"uLightPos[{i}]"), l.Position.X, l.Position.Y, l.Position.Z, (float)(int)l.Type);
            _gl.Uniform4(U($"uLightDir[{i}]"), l.Direction.X, l.Direction.Y, l.Direction.Z, l.Range);
            _gl.Uniform4(U($"uLightColor[{i}]"), l.Color.X, l.Color.Y, l.Color.Z, l.CosOuter);
            _gl.Uniform1(U($"uLightInner[{i}]"), l.CosInner);
        }
        _gl.Uniform1(U("uTexture"), 0);
        _gl.Uniform1(U("uShadowMap"), 1);
        _gl.Uniform1(U("uBones"), 2);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _shadowTex);

        foreach (var d in _queue.Draws) if (d is { InPicture: true, SeeThrough: false }) Draw(d);
        // See-through things come last, from far to near, each one mixed with what is behind it.
        foreach (var thing in _queue.SeeThrough(eye))
        {
            _gl.ColorMask(false, false, false, false);
            foreach (var d in thing) Draw(d);
            _gl.ColorMask(true, true, true, true);
            _gl.Enable(EnableCap.Blend);
            _gl.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
            foreach (var d in thing) Draw(d);
            _gl.Disable(EnableCap.Blend);
        }
        _gl.Disable(EnableCap.CullFace);
        _gl.ActiveTexture(TextureUnit.Texture0);

        void Draw(MeshDraw d)
        {
            if (!d.Bounds.CanBeSeen(viewProj)) return; // it can still throw a shadow into the picture, see above
            var world = d.World;
            Matrix4x4.Invert(world, out var inv);
            var normalMatrix = Matrix4x4.Transpose(inv);
            SetMatrix("uModel", world);
            SetMatrix("uNormalMatrix", normalMatrix);
            var s = d.Surface;
            _gl.Uniform4(U("uBaseColor"), s.BaseColor.R, s.BaseColor.G, s.BaseColor.B, s.BaseColor.A);
            _gl.Uniform3(U("uEmissive"), s.Emissive.R, s.Emissive.G, s.Emissive.B);
            _gl.Uniform2(U("uTiling"), s.Tiling.X, s.Tiling.Y);
            _gl.Uniform2(U("uMetalRough"), s.Metallic, Math.Clamp(s.Roughness, 0.04f, 1f));
            _gl.Uniform1(U("uUnlit"), s.Unlit ? 1 : 0);
            var tex = s.TextureId is not null ? _textures.Get(s.TextureId) : s.Picture is { } own ? _textures.Get(own) : null;
            (tex ?? _white).Bind(0);
            if (tex is not null)
            {
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.Repeat);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.Repeat);
            }
            DrawPart(d, U("uFirstBone"));
        }
    }

    /// <summary>Orthographic light camera that covers the bounds of everything drawn.</summary>
    private static Matrix4x4 LightMatrix(Vector3 direction, BoundingBox bounds)
    {
        var center = bounds.Center;
        float radius = MathF.Max(bounds.Size.Length() * 0.5f, 0.5f);
        var up = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) > 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var eye = center - direction * radius * 2;
        var view = Matrix4x4.CreateLookAt(eye, center, up);
        var proj = Matrix4x4.CreateOrthographicOffCenter(-radius, radius, -radius, radius, 0.01f, radius * 4);
        return view * proj;
    }

    /// <summary>Puts the bones of every animated model of this frame into one texture.</summary>
    private void UploadBones()
    {
        _firstBone.Clear();
        int count = 0;
        foreach (var d in _queue.Draws)
        {
            if (d.Pose is not { } pose || _firstBone.ContainsKey(pose) || count + pose.Bones.Length > BonesPerRow * MaxBoneRows) continue;
            _firstBone[pose] = count;
            if (_bones.Length < count + pose.Bones.Length) Array.Resize(ref _bones, Math.Max(_bones.Length * 2, (count + pose.Bones.Length + BonesPerRow - 1) / BonesPerRow * BonesPerRow));
            pose.Bones.CopyTo(_bones.AsSpan(count));
            count += pose.Bones.Length;
        }
        if (count == 0) return;
        _gl.ActiveTexture(TextureUnit.Texture2);
        _gl.BindTexture(TextureTarget.Texture2D, _boneTex);
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        fixed (Matrix4x4* p = _bones)
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba32f, BonesPerRow * 4, (uint)((count + BonesPerRow - 1) / BonesPerRow), 0, PixelFormat.Rgba, PixelType.Float, p);
        _gl.ActiveTexture(TextureUnit.Texture0);
    }

    private void DrawPart(MeshDraw d, int firstBoneUniform)
    {
        int first = d.Pose is { } pose && _firstBone.TryGetValue(pose, out var f) ? f : -1;
        _gl.Uniform1(firstBoneUniform, first);
        var gpu = first >= 0 ? Upload(d.Mesh, d.Pose!.Rig) : Upload(d.Mesh);
        _gl.BindVertexArray(gpu.Vao);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)d.Part.Count, DrawElementsType.UnsignedInt, (void*)(d.Part.Start * sizeof(int)));
        LastDrawCalls++;
        LastTriangles += d.Part.Count / 3;
    }

    private sealed record GpuMesh(uint Vao, uint Vbo, uint Ebo);

    private GpuMesh Upload(Mesh mesh)
    {
        if (_meshes.TryGetValue(mesh, out var g)) return g;
        int n = mesh.Positions.Length;
        var data = new float[n * 8];
        for (int i = 0; i < n; i++)
        {
            var p = mesh.Positions[i]; var no = mesh.Normals[i]; var uv = mesh.UVs[i];
            int o = i * 8;
            data[o] = p.X; data[o + 1] = p.Y; data[o + 2] = p.Z;
            data[o + 3] = no.X; data[o + 4] = no.Y; data[o + 5] = no.Z;
            data[o + 6] = uv.X; data[o + 7] = uv.Y;
        }
        uint vao = _gl.GenVertexArray(), vbo = _gl.GenBuffer(), ebo = _gl.GenBuffer();
        _gl.BindVertexArray(vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (float* d = data) _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(data.Length * sizeof(float)), d, BufferUsageARB.StaticDraw);
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (int* ix = mesh.Indices) _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(mesh.Indices.Length * sizeof(int)), ix, BufferUsageARB.StaticDraw);
        uint stride = 8 * sizeof(float);
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)(3 * sizeof(float)));
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)(6 * sizeof(float)));
        _gl.BindVertexArray(0);
        g = new GpuMesh(vao, vbo, ebo);
        _meshes[mesh] = g;
        return g;
    }

    /// <summary>The points before a bone moves them, with their bones and weights.</summary>
    private GpuMesh Upload(Mesh mesh, ModelRig rig)
    {
        if (_rigs.TryGetValue(rig, out var g)) return g;
        const int Floats = 16;
        int n = rig.Points.Length;
        var data = new float[n * Floats];
        for (int i = 0; i < n; i++)
        {
            var (p, no, uv) = (rig.Points[i], rig.Normals[i], mesh.UVs[i]);
            ReadOnlySpan<float> corner = [p.X, p.Y, p.Z, no.X, no.Y, no.Z, uv.X, uv.Y];
            corner.CopyTo(data.AsSpan(i * Floats));
            for (int k = 0; k < 4; k++) (data[i * Floats + 8 + k], data[i * Floats + 12 + k]) = (rig.BoneOf[i * 4 + k], rig.Weights[i * 4 + k]);
        }
        uint vao = _gl.GenVertexArray(), vbo = _gl.GenBuffer(), ebo = _gl.GenBuffer();
        _gl.BindVertexArray(vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, vbo);
        fixed (float* d = data) _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(data.Length * sizeof(float)), d, BufferUsageARB.StaticDraw);
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, ebo);
        fixed (int* ix = mesh.Indices) _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(mesh.Indices.Length * sizeof(int)), ix, BufferUsageARB.StaticDraw);
        foreach (var (slot, size, at) in new[] { (0u, 3, 0), (1u, 3, 3), (2u, 2, 6), (3u, 4, 8), (4u, 4, 12) })
        {
            _gl.EnableVertexAttribArray(slot);
            _gl.VertexAttribPointer(slot, size, VertexAttribPointerType.Float, false, Floats * sizeof(float), (void*)(at * sizeof(float)));
        }
        _gl.BindVertexArray(0);
        return _rigs[rig] = new GpuMesh(vao, vbo, ebo);
    }

    private int U(string name)
    {
        if (!_uniforms.TryGetValue(name, out var loc)) _uniforms[name] = loc = _gl.GetUniformLocation(_program, name);
        return loc;
    }

    private void SetMatrix(string name, Matrix4x4 m) => _gl.UniformMatrix4(U(name), 1, false, (float*)&m);

    private uint Link(string vs, string fs)
    {
        uint Compile(ShaderType type, string src)
        {
            var s = _gl.CreateShader(type);
            _gl.ShaderSource(s, src);
            _gl.CompileShader(s);
            _gl.GetShader(s, ShaderParameterName.CompileStatus, out var ok);
            if (ok == 0) throw new InvalidOperationException($"{type} failed to compile: {_gl.GetShaderInfoLog(s)}");
            return s;
        }
        var v = Compile(ShaderType.VertexShader, vs);
        var f = Compile(ShaderType.FragmentShader, fs);
        var p = _gl.CreateProgram();
        _gl.AttachShader(p, v); _gl.AttachShader(p, f);
        _gl.BindAttribLocation(p, 0, "aPos");
        _gl.BindAttribLocation(p, 1, "aNormal");
        _gl.BindAttribLocation(p, 2, "aUv");
        _gl.BindAttribLocation(p, 3, "aBones");
        _gl.BindAttribLocation(p, 4, "aWeights");
        _gl.LinkProgram(p);
        _gl.GetProgram(p, ProgramPropertyARB.LinkStatus, out var linked);
        if (linked == 0) throw new InvalidOperationException($"3D shader failed to link: {_gl.GetProgramInfoLog(p)}");
        _gl.DeleteShader(v); _gl.DeleteShader(f);
        return p;
    }

    public void Dispose()
    {
        foreach (var g in _meshes.Values.Concat(_rigs.Values))
        {
            _gl.DeleteVertexArray(g.Vao);
            _gl.DeleteBuffer(g.Vbo);
            _gl.DeleteBuffer(g.Ebo);
        }
        _meshes.Clear();
        _rigs.Clear();
        _gl.DeleteTexture(_boneTex);
        _gl.DeleteProgram(_program);
        _gl.DeleteProgram(_shadowProgram);
        _gl.DeleteFramebuffer(_shadowFbo);
        _gl.DeleteTexture(_shadowTex);
        _white.Dispose();
    }

    /// <summary>For both vertex shaders: what the bones of an animated model do to a point.</summary>
    private const string BoneShader = """
        layout(location = 3) in vec4 aBones;
        layout(location = 4) in vec4 aWeights;
        uniform int uFirstBone; // -1 = not animated
        uniform sampler2D uBones;
        mat4 bone(float index)
        {
            int i = uFirstBone + int(index + 0.5);
            ivec2 at = ivec2((i % 256) * 4, i / 256);
            return mat4(texelFetch(uBones, at, 0), texelFetch(uBones, at + ivec2(1, 0), 0), texelFetch(uBones, at + ivec2(2, 0), 0), texelFetch(uBones, at + ivec2(3, 0), 0));
        }
        mat4 bones()
        {
            if (uFirstBone < 0) return mat4(1.0);
            return bone(aBones.x) * aWeights.x + bone(aBones.y) * aWeights.y + bone(aBones.z) * aWeights.z + bone(aBones.w) * aWeights.w;
        }
        """;

    private const string ShadowVertex = "#version 330 core\n" + BoneShader + """

        layout(location = 0) in vec3 aPos;
        uniform mat4 uMvp;
        void main() { gl_Position = uMvp * (bones() * vec4(aPos, 1.0)); }
        """;

    private const string ShadowFragment = """
        #version 330 core
        void main() { }
        """;

    private const string VertexShader = "#version 330 core\n" + BoneShader + """

        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        uniform mat4 uModel;
        uniform mat4 uNormalMatrix;
        uniform mat4 uViewProj;
        uniform mat4 uLightViewProj;
        uniform vec2 uTiling;
        out vec3 vWorld;
        out vec3 vNormal;
        out vec2 vUv;
        out vec4 vLightSpace;
        void main()
        {
            mat4 pose = bones();
            vec4 world = uModel * (pose * vec4(aPos, 1.0));
            // Right for bones with different sizes too, like ModelRig.Move.
            vec3 normal = aNormal;
            if (uFirstBone >= 0)
            {
                vec3 x = pose[0].xyz, y = pose[1].xyz, z = pose[2].xyz;
                normal = normalize(cross(y, z) * aNormal.x + cross(z, x) * aNormal.y + cross(x, y) * aNormal.z) * (dot(x, cross(y, z)) < 0.0 ? -1.0 : 1.0);
            }
            vWorld = world.xyz;
            vNormal = (uNormalMatrix * vec4(normal, 0.0)).xyz;
            vUv = aUv * uTiling;
            vLightSpace = uLightViewProj * world;
            gl_Position = uViewProj * world;
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec3 vWorld;
        in vec3 vNormal;
        in vec2 vUv;
        in vec4 vLightSpace;
        out vec4 outColor;
        uniform sampler2D uTexture;
        uniform sampler2DShadow uShadowMap;
        uniform vec4 uBaseColor;
        uniform vec3 uEmissive;
        uniform vec2 uMetalRough;
        uniform int uUnlit;
        uniform vec3 uEye;
        uniform vec3 uAmbient;
        uniform int uLightCount;
        uniform int uShadowLight;
        uniform vec4 uLightPos[8];   // xyz position, w type (0 dir, 1 point, 2 spot)
        uniform vec4 uLightDir[8];   // xyz direction, w range
        uniform vec4 uLightColor[8]; // rgb color*intensity, w cos(outer half angle)
        uniform float uLightInner[8];

        vec3 toLinear(vec3 c) { return pow(c, vec3(2.2)); }

        float shadow(vec3 n, vec3 l)
        {
            // System.Numerics projections give depth in 0..1 and x/y in -1..1.
            vec3 p = vLightSpace.xyz / vLightSpace.w;
            vec2 uv = p.xy * 0.5 + 0.5;
            if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || p.z > 1.0) return 1.0;
            // GL stores window depth (ndc * 0.5 + 0.5); the projection's ndc depth is 0..1, so convert before comparing.
            float depth = p.z * 0.5 + 0.5;
            float bias = max(0.0008 * (1.0 - dot(n, l)), 0.0002);
            vec2 texel = 1.0 / vec2(textureSize(uShadowMap, 0));
            float sum = 0.0;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    sum += texture(uShadowMap, vec3(uv + vec2(x, y) * texel, depth - bias));
            return sum / 9.0;
        }

        void main()
        {
            vec4 tex = texture(uTexture, vUv);
            vec3 albedo = toLinear(uBaseColor.rgb * tex.rgb);
            if (uUnlit == 1) { outColor = vec4(pow(albedo, vec3(1.0 / 2.2)), uBaseColor.a); return; }
            vec3 n = normalize(vNormal);
            if (!gl_FrontFacing) n = -n;
            vec3 v = normalize(uEye - vWorld);
            float metallic = uMetalRough.x, rough = uMetalRough.y;
            float a = rough * rough;
            vec3 f0 = mix(vec3(0.04), albedo, metallic);
            vec3 ambient = toLinear(uAmbient);
            // Ambient: diffuse fill plus a rough stand-in for reflected surroundings, so metals are not black.
            vec3 fAmb = f0 + (max(vec3(1.0 - rough), f0) - f0) * pow(1.0 - max(dot(n, v), 0.0), 5.0);
            vec3 color = ambient * albedo * (1.0 - metallic) + ambient * fAmb * (1.2 - rough * 0.6);
            for (int i = 0; i < uLightCount; i++)
            {
                int type = int(uLightPos[i].w + 0.5);
                vec3 l; float atten = 1.0;
                if (type == 0) l = -uLightDir[i].xyz;
                else
                {
                    vec3 d = uLightPos[i].xyz - vWorld;
                    float dist = length(d);
                    float range = uLightDir[i].w;
                    if (dist > range) continue;
                    l = d / max(dist, 1e-4);
                    float x = dist / range;
                    atten = (1.0 - x * x); atten *= atten;
                    if (type == 2)
                    {
                        float c = dot(-l, uLightDir[i].xyz);
                        atten *= clamp((c - uLightColor[i].w) / max(uLightInner[i] - uLightColor[i].w, 1e-4), 0.0, 1.0);
                    }
                }
                float ndl = max(dot(n, l), 0.0);
                if (ndl <= 0.0) continue;
                vec3 h = normalize(l + v);
                float ndh = max(dot(n, h), 0.0), ndv = max(dot(n, v), 1e-4), vdh = max(dot(v, h), 0.0);
                float d = ndh * ndh * (a * a - 1.0) + 1.0;
                float D = a * a / (3.14159 * d * d);
                float k = (rough + 1.0) * (rough + 1.0) / 8.0;
                float G = (ndv / (ndv * (1.0 - k) + k)) * (ndl / (ndl * (1.0 - k) + k));
                vec3 F = f0 + (1.0 - f0) * pow(1.0 - vdh, 5.0);
                vec3 spec = D * G * F / max(4.0 * ndv * ndl, 1e-4);
                vec3 kd = (1.0 - F) * (1.0 - metallic);
                float sh = (i == uShadowLight) ? shadow(n, l) : 1.0;
                color += (kd * albedo / 3.14159 + spec) * toLinear(uLightColor[i].rgb) * 3.14159 * ndl * atten * sh;
            }
            color += toLinear(uEmissive);
            color = color / (color + vec3(1.0)) * 1.6; // gentle tone mapping that keeps mid-tones close to the base color
            outColor = vec4(pow(clamp(color, 0.0, 1.0), vec3(1.0 / 2.2)), uBaseColor.a);
        }
        """;
}
