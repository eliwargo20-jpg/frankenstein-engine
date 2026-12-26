using System.Numerics;
using System.Text;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Rendering3D;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class MeshAndImportTests
{
    [Fact]
    public void Primitives_AreClosedAndFaceOutward()
    {
        foreach (var shape in Enum.GetValues<PrimitiveShape>())
        {
            var m = MeshPrimitives.Get(shape);
            Assert.True(m.TriangleCount > 0, shape.ToString());
            Assert.All(m.Normals, n => Assert.InRange(n.Length(), 0.99f, 1.01f));
            if (shape == PrimitiveShape.Plane) continue;
            // Outward winding: every face normal points away from the center.
            for (int i = 0; i < m.Indices.Length; i += 3)
            {
                var a = m.Positions[m.Indices[i]]; var b = m.Positions[m.Indices[i + 1]]; var c = m.Positions[m.Indices[i + 2]];
                var face = Vector3.Cross(b - a, c - a);
                if (face.LengthSquared() < 1e-12f) continue; // degenerate pole triangles
                Assert.True(Vector3.Dot(face, (a + b + c) / 3) > -1e-4f, $"{shape} triangle {i / 3} faces inward");
            }
        }
        Assert.Equal(12, MeshPrimitives.Get(PrimitiveShape.Cube).TriangleCount);
        Assert.Equal(new Vector3(1, 1, 1), MeshPrimitives.Get(PrimitiveShape.Cube).Bounds.Size);
        Assert.Equal(2f, MeshPrimitives.Get(PrimitiveShape.Capsule).Bounds.Size.Y, 3);
    }

    [Fact]
    public void Obj_TriangulatesPolygons_NegativeIndices_AndMtlColors()
    {
        using var tmp = new TempDir();
        tmp.File("m.mtl", "newmtl Red\nKd 1 0 0\n");
        var path = tmp.File("m.obj", "mtllib m.mtl\nv 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvn 0 0 1\nusemtl Red\nf -4//1 -3//1 -2//1 -1//1\n");
        var issues = new IssueList();
        var mesh = ModelImporter.Load(path, issues);
        Assert.NotNull(mesh);
        Assertions.NoErrors(issues.Items);
        Assert.Equal(2, mesh!.TriangleCount);
        Assert.Equal(1f, mesh.Materials[0].BaseColor.R);
        Assert.Equal(0f, mesh.Materials[0].BaseColor.G);

        var bad = tmp.File("bad.obj", "v 0 0 0\nf 1 2 3\n");
        issues = new IssueList();
        Assert.Null(ModelImporter.Load(bad, issues));
        Assertions.HasIssue(issues.Items, Model3DIssueCodes.InvalidModel);
    }

    [Fact]
    public void Gltf_EmbeddedBuffer_NodeTransforms_AndGlb()
    {
        // One triangle, translated by its node.
        var data = new MemoryStream();
        foreach (var f in new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }) data.Write(BitConverter.GetBytes(f));
        foreach (var i in new ushort[] { 0, 1, 2, 0 }) data.Write(BitConverter.GetBytes(i)); // padded
        var bytes = data.ToArray();
        string Json(string uri) => $$"""
            { "asset": { "version": "2.0" }, "scene": 0, "scenes": [ { "nodes": [0] } ],
              "nodes": [ { "mesh": 0, "translation": [10, 0, 0] } ],
              "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0 }, "indices": 1 } ] } ],
              "buffers": [ { "byteLength": {{bytes.Length}} {{uri}} } ],
              "bufferViews": [ { "buffer": 0, "byteOffset": 0, "byteLength": 36 }, { "buffer": 0, "byteOffset": 36, "byteLength": 6 } ],
              "accessors": [ { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" },
                             { "bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR" } ],
              "skins": [ { "joints": [0] } ] }
            """;
        using var tmp = new TempDir();
        var gltf = tmp.File("t.gltf", Json($", \"uri\": \"data:application/octet-stream;base64,{Convert.ToBase64String(bytes)}\""));
        var issues = new IssueList();
        var mesh = ModelImporter.Load(gltf, issues);
        Assert.True(mesh is not null, string.Join("\n", issues.Items));
        Assert.Equal(10f, mesh!.Bounds.Min.X, 4);
        Assertions.HasIssue(issues.Items, Model3DIssueCodes.Unsupported); // skins are reported, not fatal

        // Same content as GLB (JSON chunk + BIN chunk).
        var json = Encoding.UTF8.GetBytes(Json(""));
        var jsonPadded = json.Concat(Enumerable.Repeat((byte)' ', (4 - json.Length % 4) % 4)).ToArray();
        var glb = new MemoryStream();
        void U32(uint v) => glb.Write(BitConverter.GetBytes(v));
        U32(0x46546C67); U32(2); U32((uint)(12 + 8 + jsonPadded.Length + 8 + bytes.Length));
        U32((uint)jsonPadded.Length); U32(0x4E4F534A); glb.Write(jsonPadded);
        U32((uint)bytes.Length); U32(0x004E4942); glb.Write(bytes);
        var glbPath = Path.Combine(tmp.Path, "t.glb");
        File.WriteAllBytes(glbPath, glb.ToArray());
        issues = new IssueList();
        var fromGlb = ModelImporter.Load(glbPath, issues);
        Assert.True(fromGlb is not null, string.Join("\n", issues.Items));
        Assert.Equal(1, fromGlb!.TriangleCount);

        // External buffers must stay next to the model.
        var escape = tmp.File("e.gltf", Json(", \"uri\": \"../../secret.bin\""));
        issues = new IssueList();
        Assert.Null(ModelImporter.Load(escape, issues));
        Assertions.HasIssue(issues.Items, Model3DIssueCodes.InvalidModel);
    }

    [Fact]
    public void Materials_Validate_AndAreIndexedAsAssets()
    {
        using var tmp = new TempDir();
        var p = Projects.ProjectCreator.Create(tmp.Path, "Mats");
        tmp.File(Path.Combine(p.RootPath, "Materials", "Shiny.material.json"),
            """{ "formatVersion": 1, "id": "shiny", "name": "Shiny", "baseColor": "#FF0000", "metallic": 1, "roughness": 0.2, "texture": "nope" }""");
        tmp.File(Path.Combine(p.RootPath, "Materials", "Bad.material.json"),
            """{ "formatVersion": 1, "id": "bad", "roughness": 7 }""");
        var report = ProjectValidator.Validate(p.RootPath);
        Assertions.HasIssue(report.Issues, Model3DIssueCodes.MaterialTexture);
        Assertions.HasIssue(report.Issues, Model3DIssueCodes.InvalidMaterial);

        var (project, _) = Projects.ProjectLoader.Open(p.RootPath);
        Assert.Equal(AssetManagement.AssetType.Material, project!.Assets.Get("shiny")!.Type);
        var lib = MaterialLibrary.Load(p.RootPath, new IssueList());
        Assert.Equal(1f, lib.Get("shiny")!.Metallic);
        // Round trip.
        var again = Material.Deserialize(lib.Get("shiny")!.Serialize(), new IssueList())!;
        Assert.Equal(0.2f, again.Roughness, 4);
    }

    [Fact]
    public void ReservedPropertyNames_AreRejected()
    {
        var r = new ComponentRegistry();
        var ex = Assert.Throws<ArgumentException>(() => r.Register<BadTypeProperty>());
        Assert.Contains("reserved", ex.Message);
    }

    [ComponentInfo("BadTypeProperty")]
    public sealed class BadTypeProperty : Component
    {
        [Property("x")] public int Type { get; set; }
    }
}

public class Rendering3DTests
{
    private static (Scene Scene, RenderQueue3D Queue) CubeScene(bool withLight)
    {
        var scene = new Scene("R") { Dimension = SceneDimension.ThreeD };
        var cube = scene.CreateObject("Cube");
        cube.AddComponent(new MeshRenderer { Shape = PrimitiveShape.Cube, Color = new Color(1, 0, 0) });
        if (withLight)
        {
            var l = scene.CreateObject("Light");
            l.Transform!.Rotation = new Vector3(-45, 0, 0); // 45° down towards -Z: lights the top and the +Z face
            l.AddComponent(new Light { LightType = LightType.Directional, Intensity = 1 });
        }
        var q = new RenderQueue3D();
        q.Build(scene, null, new MeshLibrary(), new MaterialLibrary());
        return (scene, q);
    }

    [Fact]
    public void Queue_AddsDefaultLights_AndAimsDirectionalLights()
    {
        var (_, q) = CubeScene(withLight: false);
        Assert.True(q.UsedDefaultLights);
        Assert.Single(q.Draws);
        var (_, lit) = CubeScene(withLight: true);
        Assert.False(lit.UsedDefaultLights);
        var d = lit.Lights[0].Direction;
        Assert.True(MathF.Abs(d.Y + 0.7071f) < 0.01f && MathF.Abs(d.Z + 0.7071f) < 0.01f, $"rotation x = -45 should point down and forward (-Z), got {d}");
    }

    [Fact]
    public void SoftwareRenderer_DrawsLitCube_WithDepthAndCulling()
    {
        var (_, q) = CubeScene(withLight: true);
        var r = new SoftwareRenderer3D();
        r.Resize(64, 64);
        var eye = new Vector3(0, 2, 3);
        var view = Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 1, 0.1f, 100);
        r.Render(q, view, proj, eye, Color.Black);
        uint center = r.Pixels[32 * 64 + 32];
        uint corner = r.Pixels[0];
        Assert.Equal(0xFF000000u, corner);                  // background
        Assert.NotEqual(0xFF000000u, center);               // cube
        Assert.True(((center >> 16) & 0xFF) > 100 && (center & 0xFF) * 5 < ((center >> 16) & 0xFF), $"expected red, got {center:X8}");
        Assert.InRange(r.TrianglesDrawn, 1, 6);              // only the visible (front-facing) half of the cube's 12 triangles

        // Camera inside nothing but behind the cube: still visible from the other side.
        var back = new Vector3(0, 0, -3);
        r.Render(q, Matrix4x4.CreateLookAt(back, Vector3.Zero, Vector3.UnitY), proj, back, new Color(0, 0, 1));
        Assert.NotEqual(0xFF0000FFu, r.Pixels[32 * 64 + 32]); // the unlit back side is dark, not the blue background

        // Near-plane clipping: camera inside the cube draws nothing of it (all faces are back faces) and does not crash.
        r.Render(q, Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY), proj, Vector3.Zero, Color.Black);
    }
}

public class Physics3DTests
{
    private static (Scene Scene, SceneRunner Runner, InputState Keys) World(bool turning)
    {
        var scene = new Scene("P") { Dimension = SceneDimension.ThreeD };
        var ground = scene.CreateObject("Ground");
        ground.Transform!.Scale = new Vector3(20, 1, 20);
        ground.AddComponent(new BoxCollider3D { Size = new Vector3(1, 0.2f, 1), Center = new Vector3(0, -0.1f, 0) });
        var keys = new InputState();
        var services = new GameServices(new ActionInput(keys, InputMap.CreateDefault()));
        services.Physics3D = turning ? new RigidWorld3D(scene, new Vector3(0, -20, 0)) : new PhysicsWorld3D(scene, new Vector3(0, -20, 0));
        return (scene, new SceneRunner(scene, services), keys);
    }

    private static void Run(SceneRunner r, InputState keys, int frames, Action<int>? before = null)
    {
        for (int i = 0; i < frames; i++) { before?.Invoke(i); r.Update(1f / 60f); keys.NextFrame(); }
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Box_FallsAndRests_StackStaysStacked(bool turning)
    {
        var (scene, runner, keys) = World(turning);
        var boxes = new List<GameObject>();
        for (int i = 0; i < 3; i++)
        {
            var b = scene.CreateObject($"Box{i}");
            b.Transform!.Position = new Vector3(0.1f * i, 0.5f + i * 1.05f + 2, 0);
            b.AddComponent(new Rigidbody3D());
            b.AddComponent(new BoxCollider3D());
            boxes.Add(b);
        }
        Run(runner, keys, 180);
        for (int i = 0; i < 3; i++)
        {
            Assert.InRange(boxes[i].Transform!.Position.Y, 0.5f + i - 0.05f, 0.5f + i + 0.1f);
            Assert.True(boxes[i].GetComponent<Rigidbody3D>()!.Velocity.Length() < 0.5f);
        }
        Assert.True(boxes[0].GetComponent<Rigidbody3D>()!.IsGrounded);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Sphere_RollsOffNothing_TriggersFire_RaycastHits(bool turning)
    {
        var (scene, runner, keys) = World(turning);
        var ball = scene.CreateObject("Ball");
        ball.Transform!.Position = new Vector3(0, 3, 0);
        ball.AddComponent(new Rigidbody3D());
        ball.AddComponent(new SphereCollider3D { Radius = 0.5f });
        var zone = scene.CreateObject("Zone");
        zone.Transform!.Position = new Vector3(0, 1, 0);
        zone.AddComponent(new BoxCollider3D { IsTrigger = true });
        var probe = zone.AddComponent(new TriggerProbe());
        Run(runner, keys, 120);
        Assert.InRange(ball.Transform.Position.Y, 0.45f, 0.6f);
        Assert.True(probe.Entered >= 1);

        var hit = runner.Services.Physics3D!.Raycast(new Vector3(5, 10, 5), -Vector3.UnitY, 50);
        Assert.NotNull(hit);
        Assert.Equal("Ground", hit!.Value.Object.Name);
        Assert.InRange(hit.Value.Point.Y, -0.01f, 0.01f);
        Assert.Contains(ball, runner.Services.Physics3D.OverlapSphere(new Vector3(0, 0.5f, 0), 0.6f));
    }

    private sealed class TriggerProbe : Component
    {
        public int Entered;
        public override void OnTriggerEnter3D(Collision3D other) => Entered++;
    }

    [Fact]
    public void CharacterController_JumpsAsHigh_WhenItRunsIntoAWall()
    {
        float Peak(bool wall)
        {
            var (scene, runner, keys) = World(turning: true);
            if (wall) scene.CreateObject("Wall").AddComponent(new BoxCollider3D { Size = new(20, 20, 1), Center = new(0, 5, -1.05f) });
            var p = scene.CreateObject("Player");
            p.Transform!.Position = new Vector3(0, 1, 0);
            p.AddComponent(new Rigidbody3D());
            p.AddComponent(new CapsuleCollider3D()); // with the friction that every shape has
            p.AddComponent(new CharacterController3D { CameraRelative = false });
            Run(runner, keys, 30, _ => keys.SetKey(Key.W, true));
            float top = 0;
            Run(runner, keys, 40, i => { keys.SetKey(Key.W, true); keys.SetKey(Key.Space, i == 1); top = MathF.Max(top, p.Transform.Position.Y); });
            return top;
        }
        Assert.True(Peak(false) > 1.8f);
        Assert.Equal(Peak(false), Peak(true), 0.05f);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void CharacterController_WalksForward_AndJumps(bool turning)
    {
        var (scene, runner, keys) = World(turning);
        var p = scene.CreateObject("Player");
        p.Transform!.Position = new Vector3(0, 1, 0);
        p.AddComponent(new Rigidbody3D());
        p.AddComponent(new BoxCollider3D { Size = new Vector3(1, 2, 1), Friction = 0 });
        p.AddComponent(new CharacterController3D { CameraRelative = false });
        Run(runner, keys, 30);
        Run(runner, keys, 60, i => keys.SetKey(Key.W, i < 59));
        Assert.True(p.Transform.Position.Z < -3, $"should walk towards -Z, at {p.Transform.Position}");
        Assert.InRange(MathF.Abs(p.Transform.Rotation.Y) % 360, 0, 5); // faces -Z
        float groundY = p.Transform.Position.Y;
        float maxY = groundY;
        Run(runner, keys, 40, i => { keys.SetKey(Key.Space, i == 1); maxY = MathF.Max(maxY, p.Transform.Position.Y); });
        Assert.True(maxY > groundY + 0.8f, $"should jump: ground {groundY}, peak {maxY}");
    }
}

public class Hello3DExampleTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void Hello3D_IsValid_AndSettles(bool turning)
    {
        _ = ComponentRegistry.Default;
        var path = Path.Combine(Assertions.RepoRoot(), "examples", "Hello3D");
        var report = ProjectValidator.Validate(path);
        var relevant = report.Issues.Where(i => !(i.Code == IssueCodes.MissingFolder && i.Message.Contains("Builds"))).ToList();
        Assert.True(relevant.Count == 0, string.Join("\n", relevant));

        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = path }, issues);
        Assert.NotNull(game);
        game!.Project.Settings.Physics.Realistic3D = turning; // not saved
        if (turning) foreach (var body in game.Scene.Objects.Where(o => o.Name != "Player").Select(o => o.GetComponent<Rigidbody3D>()).OfType<Rigidbody3D>()) body.CanRotate = true;
        var keys = new InputState();
        var runner = new SceneRunner(game!.Scene, GameLauncher.CreateServices(game.Project, game.Scene, keys));
        for (int i = 0; i < 180; i++) { runner.Update(1f / 60f); keys.NextFrame(); }

        var scene = game.Scene;
        foreach (var crate in scene.Objects.Where(o => o.Name.StartsWith("Crate")))
            Assert.True(crate.Transform!.Position.Y > 0.4f && crate.Transform.Position.Y < 3.6f, $"{crate.Name} at {crate.Transform.Position}");
        var player = scene.Objects.Single(o => o.Name == "Player");
        Assert.True(player.GetComponent<Rigidbody3D>()!.IsGrounded);
        Assert.InRange(player.Transform!.Position.Y, 0.7f, 0.9f); // capsule (scale 0.8 → 1.6 tall) standing on y = 0

        // Both models load.
        var meshes = MeshLibrary.For(runner.Services);
        Assert.NotNull(meshes.Get(game.Project.Assets, "model-crystal"));
        Assert.NotNull(meshes.Get(game.Project.Assets, "model-ramp"));
    }
}
