using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Engine.Tests.Workflows;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase5;

/// <summary>Skeletons and animations of .gltf and .glb files: reading, posing, blending, playing with blocks, and drawing.</summary>
[Collection("CSharpScripts")]
public sealed class ModelAnimationTests
{
    /// <summary>Makes small .gltf files. A strip of three points: bone 0 holds x = 0, bone 1 holds x = 2, and x = 1 follows both.</summary>
    internal sealed class Maker
    {
        private readonly MemoryStream _data = new();
        private readonly JsonArray _views = [], _accessors = [];
        public JsonObject Root { get; } = new() { ["asset"] = new JsonObject { ["version"] = "2.0" } };

        public int Numbers(string type, params float[] v) => Add(type, 5126, v.SelectMany(BitConverter.GetBytes).ToArray(), v.Length / Per(type));
        public int Bytes(string type, params byte[] v) => Add(type, 5121, v, v.Length / Per(type));
        public int Shorts(params ushort[] v) => Add("SCALAR", 5123, v.SelectMany(BitConverter.GetBytes).ToArray(), v.Length);
        private static int Per(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 16 };
        private int Add(string type, int component, byte[] bytes, int count)
        {
            while (_data.Length % 4 != 0) _data.WriteByte(0);
            _views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = _data.Length, ["byteLength"] = bytes.Length });
            _data.Write(bytes);
            _accessors.Add(new JsonObject { ["bufferView"] = _views.Count - 1, ["componentType"] = component, ["count"] = count, ["type"] = type });
            return _accessors.Count - 1;
        }
        public void Set(string key, string json) => Root[key] = JsonNode.Parse(json);
        public string Save(TempDir tmp, string name = "m.gltf")
        {
            Root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = _data.Length, ["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(_data.ToArray()) });
            Root["bufferViews"] = _views; Root["accessors"] = _accessors;
            return tmp.File(name, Root.ToJsonString());
        }
    }

    private static readonly float R = MathF.Sqrt(0.5f);

    internal static Maker Strip(string steps = "LINEAR", string name = "Bend")
    {
        var m = new Maker();
        int p = m.Numbers("VEC3", 0, 0, 0, 1, 0, 0, 2, 0, 0), n = m.Numbers("VEC3", 0, 0, 1, 0, 0, 1, 0, 0, 1), i = m.Shorts(0, 1, 2);
        int j = m.Bytes("VEC4", 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0), w = m.Numbers("VEC4", 1, 0, 0, 0, 0.5f, 0.5f, 0, 0, 0, 1, 0, 0);
        int bind = m.Numbers("MAT4", 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, /* */ 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, -1, 0, 0, 1);
        int t = m.Numbers("SCALAR", 0, 1);
        // Bone 1 (at x = 1) turns by 90 degrees around Z in a second.
        int v = steps == "CUBICSPLINE" ? m.Numbers("VEC4", 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, R, R, 0, 0, 0, 0) : m.Numbers("VEC4", 0, 0, 0, 1, 0, 0, R, R);
        m.Set("scenes", """[ { "nodes": [0, 2] } ]""");
        // The node of a skinned mesh doesn't move it.
        m.Set("nodes", """[ { "name": "Root", "children": [1] }, { "name": "Tip", "translation": [1, 0, 0] }, { "mesh": 0, "skin": 0, "translation": [50, 0, 0] } ]""");
        m.Set("meshes", $$"""[ { "primitives": [ { "attributes": { "POSITION": {{p}}, "NORMAL": {{n}}, "JOINTS_0": {{j}}, "WEIGHTS_0": {{w}} }, "indices": {{i}} } ] } ]""");
        m.Set("skins", $$"""[ { "joints": [0, 1], "inverseBindMatrices": {{bind}} } ]""");
        m.Set("animations", $$"""[ { "name": "{{name}}", "channels": [ { "sampler": 0, "target": { "node": 1, "path": "rotation" } } ], "samplers": [ { "input": {{t}}, "output": {{v}}, "interpolation": "{{steps}}" } ] } ]""");
        return m;
    }

    internal static Mesh Read(string path, params string[] problems)
    {
        var issues = new IssueList();
        var mesh = ModelImporter.Load(path, issues);
        Assert.True(mesh is not null, string.Join("\n", issues.Items));
        Assert.Equal(problems.Length, issues.Items.Count);
        foreach (var p in problems) Assert.Contains(issues.Items, i => i.Message.Contains(p));
        return mesh!;
    }

    internal static void Near(Vector3 expected, Vector3 actual, float off = 0.001f) => Assert.True(Vector3.Distance(expected, actual) <= off, $"{actual} is not {expected}");

    // ---- reading and posing

    [Theory, InlineData("LINEAR"), InlineData("CUBICSPLINE"), InlineData("STEP")]
    public void ABone_MovesThePoints_ThatFollowIt(string steps)
    {
        using var tmp = new TempDir();
        var mesh = Read(Strip(steps).Save(tmp));
        Near(new(2, 0, 0), mesh.Positions[2]); // at rest, and not at the node's place
        Assert.Equal(["Bend"], mesh.Rig!.Animations.Select(a => a.Name));
        Assert.Equal(1, mesh.Rig.Animations[0].Seconds, 4);

        var pose = new ModelPose(mesh, mesh.Rig);
        pose.Set(mesh.Rig.Animations[0], 1);
        Near(new(0, 0, 0), pose.Corners().Points[0]);
        Near(new(1, 1, 0), pose.Corners().Points[2]);
        Near(new(0, 0, 1), pose.Corners().Normals[2]);
        Assert.True(pose.Bounds.Max.Y >= 0.999f && pose.Bounds.Min.X <= 0.001f, $"{pose.Bounds}");

        pose.Set(mesh.Rig.Animations[0], 0.5f);
        var half = steps == "STEP" ? new Vector3(2, 0, 0) : new Vector3(1 + R, R, 0);
        Near(half, pose.Corners().Points[2], 0.002f);
        Near(new(2, 0, 0), mesh.Positions[2]); // the shared mesh stays as it is
    }

    [Fact]
    public void AMeshWithoutASkin_FollowsItsMovingNode_AlsoInsideAnother()
    {
        using var tmp = new TempDir();
        var m = new Maker();
        int p = m.Numbers("VEC3", 0, 0, 0, 1, 0, 0, 0, 1, 0), t = m.Numbers("SCALAR", 0, 2), v = m.Numbers("VEC3", 0, 0, 0, 0, 4, 0);
        m.Set("nodes", """[ { "name": "Lift", "children": [1] }, { "mesh": 0, "translation": [10, 0, 0], "scale": [2, 2, 2] } ]""");
        m.Set("scenes", """[ { "nodes": [0] } ]""");
        m.Set("meshes", $$"""[ { "primitives": [ { "attributes": { "POSITION": {{p}} } } ] } ]""");
        m.Set("animations", $$"""[ { "channels": [ { "sampler": 0, "target": { "node": 0, "path": "translation" } } ], "samplers": [ { "input": {{t}}, "output": {{v}} } ] } ]""");
        var mesh = Read(m.Save(tmp));
        Near(new(12, 0, 0), mesh.Positions[1]);
        Assert.Equal("Animation 1", mesh.Rig!.Animations[0].Name);
        var pose = new ModelPose(mesh, mesh.Rig);
        pose.Set(mesh.Rig.Animations[0], 1);
        Near(new(12, 2, 0), pose.Corners().Points[1]);
        Near(new(0, 0, 1), pose.Corners().Normals[1]); // worked out from the triangle
    }

    [Fact]
    public void AModelWithoutAnimations_HasNoRig_AndASkinStandsAsItsBonesDo()
    {
        using var tmp = new TempDir();
        var m = Strip();
        m.Root.Remove("animations");
        m.Root["nodes"]![1]!["translation"] = new JsonArray(1, 3, 0); // the bone stands higher than where it was bound
        var mesh = Read(m.Save(tmp));
        Assert.Null(mesh.Rig);
        Near(new(2, 3, 0), mesh.Positions[2]);
        Near(new(1, 1.5f, 0), mesh.Positions[1]);
    }

    [Fact]
    public void Names_AreShort_AndFoundInEveryWay_AndTwoOfThemDiffer()
    {
        using var tmp = new TempDir();
        var m = Strip(name: "Armature|Walk");
        var list = (JsonArray)m.Root["animations"]!;
        list.Add(JsonNode.Parse(list[0]!.ToJsonString().Replace("Armature|", "Other|")));
        list.Add(JsonNode.Parse(list[0]!.ToJsonString()));
        var rig = Read(m.Save(tmp)).Rig!;
        Assert.Equal(["Walk", "Other|Walk", "Armature|Walk 2"], rig.Animations.Select(a => a.Name));
        Assert.Same(rig.Animations[0], rig.Find("walk"));
        Assert.Same(rig.Animations[0], rig.Find("Armature|Walk"));
        Assert.Null(rig.Find("Run"));
        Assert.Null(rig.Find(null));
    }

    [Fact]
    public void DamagedFiles_AreReported_AndNeverStopTheEngine()
    {
        using var tmp = new TempDir();
        // Keys that go back in time: the animation is left out, the model stays.
        var m = Strip();
        m.Root["animations"]![0]!["samplers"]![0]!["input"] = m.Numbers("SCALAR", 1, 0);
        Assert.Null(Read(m.Save(tmp), "damaged part").Rig);
        // Too few values.
        m = Strip();
        m.Root["animations"]![0]!["samplers"]![0]!["output"] = m.Numbers("VEC4", 0, 0, 0, 1);
        Assert.Null(Read(m.Save(tmp), "damaged part").Rig);
        // A bone that doesn't exist.
        m = Strip();
        m.Root["meshes"]![0]!["primitives"]![0]!["attributes"]!["JOINTS_0"] = m.Bytes("VEC4", 9, 0, 0, 0, 9, 0, 0, 0, 9, 0, 0, 0);
        var issues = new IssueList();
        Assert.Null(ModelImporter.Load(m.Save(tmp), issues));
        Assertions.HasIssue(issues.Items, Model3DIssueCodes.InvalidModel);
        // Nodes that hold each other.
        m = Strip();
        m.Root["nodes"]![1]!["children"] = new JsonArray(0);
        Assert.NotNull(ModelImporter.Load(m.Save(tmp), new IssueList()));
        // Every part cut short or changed: an answer, never a crash.
        var good = Strip().Save(tmp);
        var text = File.ReadAllText(good);
        var random = new Random(5);
        for (int k = 0; k < 300; k++)
        {
            var bad = new StringBuilder(text);
            for (int c = 0; c < 3; c++) { int at = random.Next(bad.Length); if (char.IsDigit(bad[at])) bad[at] = (char)('0' + random.Next(10)); }
            ModelImporter.Load(tmp.File("bad.gltf", bad.ToString()), new IssueList());
        }
    }

    [Fact]
    public void Pictures_InsideAndNextToTheModel_AreUsed_AndOthersAreReported()
    {
        using var tmp = new TempDir();
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
        Maker With(string image)
        {
            var m = Strip();
            m.Set("images", $"[ {image} ]");
            m.Set("textures", """[ { "source": 0 } ]""");
            m.Set("materials", """[ { "pbrMetallicRoughness": { "baseColorTexture": { "index": 0 } } } ]""");
            m.Root["meshes"]![0]!["primitives"]![0]!["material"] = 0;
            return m;
        }
        File.WriteAllBytes(Path.Combine(tmp.Path, "my skin.png"), png);
        var beside = Read(With("""{ "uri": "my%20skin.png" }""").Save(tmp)).Materials[0].Picture;
        Assert.Equal(png, beside!.File);
        var inside = Read(With($$"""{ "uri": "data:image/png;base64,{{Convert.ToBase64String(png)}}" }""").Save(tmp)).Materials[0].Picture;
        Assert.Equal(beside.Id, inside!.Id); // the same picture is loaded once
        Assert.Null(Read(With("""{ "uri": "gone.png" }""").Save(tmp), "not next to the model").Materials[0].Picture);
        Assert.Null(Read(With("""{ "uri": "../../secret.png" }""").Save(tmp), "not next to the model").Materials[0].Picture);
        Assert.Null(Read(With("""{ "uri": "data:image/webp;base64,UklGRgAA" }""").Save(tmp), "only PNG and JPG").Materials[0].Picture);
    }

    [Fact]
    public void TheRobotOfTheTemplate_IsAGoodFile()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "Robot.glb");
        File.WriteAllBytes(path, RobotModel.Glb());
        var mesh = Read(path);
        Assert.Equal(["Idle", "Walk", "Jump", "Fall", "Cheer", "Wave"], mesh.Rig!.Animations.Select(a => a.Name));
        Assert.InRange(mesh.Bounds.Min.Y, -0.01f, 0.03f);
        foreach (var a in mesh.Rig.Animations)
        {
            var pose = new ModelPose(mesh, mesh.Rig);
            for (int i = 0; i <= 10; i++)
            {
                pose.Set(a, a.Seconds * i / 10);
                var (points, normals) = pose.Corners();
                Assert.All(points, p => Assert.True(pose.Bounds.Min.X - 0.001f <= p.X && p.X <= pose.Bounds.Max.X + 0.001f && pose.Bounds.Min.Y - 0.001f <= p.Y && p.Y <= pose.Bounds.Max.Y + 0.001f));
                Assert.All(normals, n => Assert.Equal(1, n.Length(), 3));
                Assert.True(points.Min(p => p.Y) > -0.12f, $"{a.Name} goes into the ground at {i}: {points.Min(p => p.Y)}");
            }
        }
    }

    // ---- playing

    /// <summary>A game with "Me", which has the strip and a script. Its tip is at (2, 0, 0) at rest.</summary>
    private static GameOnDisk Game(string code, Action<ModelAnimator>? set = null, bool model = true, bool animator = true)
    {
        var game = new GameOnDisk(SceneDimension.ThreeD);
        using var tmp = new TempDir();
        var m = Strip();
        ((JsonArray)m.Root["animations"]!).Add(JsonNode.Parse($$"""{ "name": "Still", "channels": [ { "sampler": 0, "target": { "node": 1, "path": "scale" } } ], "samplers": [ { "input": {{m.Numbers("SCALAR", 0, 2)}}, "output": {{m.Numbers("VEC3", 1, 1, 1, 1, 1, 1)}} } ] }"""));
        File.Copy(m.Save(tmp), game.Project.FullPath("Assets/strip.gltf"));
        File.WriteAllText(game.Project.FullPath("Assets/strip.gltf.meta"), new AssetMeta { Id = "strip", Type = AssetType.Model }.Serialize());
        var me = game.Object("Me", 0, 0, 0, new MeshRenderer { Model = new AssetRef(model ? "strip" : "") });
        if (animator) { var a = me.AddComponent(new ModelAnimator { BlendSeconds = 0 }); set?.Invoke(a); }
        game.Script(me, "me", "var n = 0\nvar said = \"\"\nvar yes = false\n" + code);
        return game.Play();
    }

    private static Vector3 Tip(GameOnDisk g)
    {
        var o = g.Get("Me");
        var mesh = MeshLibrary.For(g.Run.Scene.Services!).Get(g.Project.Assets, "strip")!;
        return o.GetComponent<ModelAnimator>()!.PoseFor(mesh)!.Corners().Points[2];
    }
    private static ModelAnimator Player(GameOnDisk g) => g.Get("Me").GetComponent<ModelAnimator>()!;

    [Fact]
    public void ItPlaysTheFirstAnimation_Repeats_AndSpeedAndStopWork()
    {
        using var g = Game("when message(\"slow\") { animation.setSpeed(0.5) }\nwhen message(\"stop\") { animation.stop() }");
        g.Frames(30);
        Assert.Equal("Bend", Player(g).CurrentClipId);
        Assert.InRange(Player(g).Time, 0.45, 0.55);
        Assert.InRange(Tip(g).Y, 0.6f, 0.8f);
        g.Frames(60);
        Assert.Equal(1, Player(g).Rounds);
        Assert.InRange(Player(g).Time, 0.45, 0.55);
        Player(g).Speed = 0.5f;
        g.Frames(30);
        Assert.InRange(Player(g).Time, 0.7, 0.8);
        Player(g).Stop();
        var y = Tip(g).Y;
        g.Frames(30);
        Assert.Equal(y, Tip(g).Y);
        Assert.False(Player(g).IsPlaying);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void Once_UntilDone_AndWhenOver_WorkWithBlocks()
    {
        using var g = Game("""
            when gameStarts {
              animation.playUntilDone("Bend")
              n = scene.timer()
              animation.playOnce("still")
              yes = animation.isPlaying()
            }
            when animation.whenFinished("Bend") { said = animation.current() }
            """, a => a.PlayOnStart = false);
        g.Frames(45);
        Assert.InRange(Player(g).Progress, 0.7f, 0.8f);
        Assert.Equal(0, g.Number("Me", "n"));
        g.Frames(30);
        Assert.InRange(g.Number("Me", "n"), 0.95, 1.1);
        Assert.Equal("Still", Player(g).CurrentClipId);
        Assert.True(g.Value("Me", "yes").AsBool());
        Assert.NotEqual("", g.Value("Me", "said").AsText());
        g.Frames(130);
        Assert.False(Player(g).IsPlaying);
        Assert.Equal(1, Player(g).Progress);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void ANewAnimation_FadesIn_FromHowTheModelStands()
    {
        using var g = Game("when gameStarts { animation.setBlend(0.5) }");
        g.Frames(50);
        var before = Tip(g);
        Player(g).Play("Still");
        Near(before, Tip(g), 0.01f);
        g.Frames(15);
        var middle = Tip(g).Y;
        Assert.InRange(middle, 0.3f, before.Y - 0.1f);
        // In the middle of one change another one starts, also without a jump.
        Player(g).Play("Bend");
        Assert.Equal(middle, Tip(g).Y, 2);
        g.Frames(40);
        Assert.InRange(Player(g).Time, 0.6, 0.72);
        float angle = (float)Player(g).Time * MathF.PI / 2;
        Near(new(1 + MathF.Cos(angle), MathF.Sin(angle), 0), Tip(g), 0.01f); // nothing of the old one is left
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void WhatIsMissing_IsSaidOnce_InPlainWords()
    {
        using (var g = Game("when gameStarts { logic.forever { animation.play(\"Run\") } }"))
        {
            g.Frames(10);
            Assert.Equal("The model of 'Me' has no animation 'Run'. It has: Bend, Still.", Assert.Single(g.Problems));
            Assert.Equal("Bend", Player(g).CurrentClipId);
        }
        using (var g = Game("when gameStarts { animation.play(\"Bend\") }", model: false))
        {
            g.Frames(10);
            Assert.Contains("no 3D model", Assert.Single(g.Problems));
        }
        using (var g = Game("when gameStarts { logic.forever {\n animation.play(\"Bend\")\n animation.setBlend(1)\n } }", animator: false))
        {
            g.Frames(10);
            Assert.Equal(2, g.Problems.Count);
            Assert.All(g.Problems, p => Assert.Contains("ModelAnimator", p));
        }
    }

    [Fact]
    public void ASpriteAnimation_ThatRepeats_CanBePlayedOnce()
    {
        var o = new Scene("S").CreateObject("Me");
        o.AddComponent(new SpriteRenderer());
        var animator = o.AddComponent(new SpriteAnimator());
        int over = 0;
        ((IAnimationPlayer)animator).Ended += _ => over++;
        animator.PlayClip(new AnimationClip { Id = "spin", Name = "Spin", Frames = [0, 1, 2], Fps = 30, Loop = true });
        animator.Advance(1);
        Assert.True(animator.IsPlaying && over == 0);
        animator.Play("spin", restart: false, once: true); // the same one, but now it ends
        animator.Advance(1);
        Assert.False(animator.IsPlaying);
        Assert.Equal(1, over);
        animator.Play("spin");
        animator.Play("unknown", restart: true, once: true); // changes nothing
        animator.Advance(1);
        Assert.True(animator.IsPlaying && over == 1);
        animator.Play("spin", restart: false, once: true);
        animator.Advance(1);
        Assert.Equal(1, animator.Progress);
        animator.Play("spin"); // and now it repeats again
        animator.Advance(1);
        Assert.True(animator.IsPlaying && over == 2);
    }

    // ---- projects

    [Fact]
    public void ImportingAModel_BringsTheFilesItNeeds_AndExistingOnesStay()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "blank");
        var source = Path.Combine(tmp.Path, "Down loads");
        Directory.CreateDirectory(Path.Combine(source, "textures"));
        File.WriteAllText(Path.Combine(source, "hero.gltf"), """{ "asset": { "version": "2.0" }, "buffers": [ { "uri": "scene%201.bin", "byteLength": 1 }, { "uri": "gone.bin" }, { "uri": "../out.bin" }, { "uri": "data:x;base64,AA==" } ], "images": [ { "uri": "textures/skin.png" }, { "uri": "notes.txt" } ] }""");
        foreach (var f in new[] { "scene 1.bin", "textures/skin.png", "notes.txt", "../out.bin" }) File.WriteAllText(Path.Combine(source, f), f);
        var entry = project.Assets.Import(Path.Combine(source, "hero.gltf"));
        Assert.Equal("Assets/hero/hero.gltf", entry.RelativePath);
        string[] Files() => Directory.GetFiles(project.FullPath("Assets"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(project.FullPath("Assets"), f).Replace('\\', '/')).Where(f => !f.EndsWith(".meta") && !f.StartsWith('.')).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["hero/hero.gltf", "hero/scene 1.bin", "hero/textures/skin.png"], Files());
        Assert.Equal("Assets/hero_1/hero.gltf", project.Assets.Import(Path.Combine(source, "hero.gltf")).RelativePath);
        var issues = new IssueList();
        project.Assets.Refresh(issues, createMissingMeta: false);
        Assert.Empty(issues.Items);

        File.WriteAllBytes(Path.Combine(source, "robot.glb"), RobotModel.Glb()); // one file needs no folder
        Assert.Equal("Assets/robot.glb", project.Assets.Import(Path.Combine(source, "robot.glb")).RelativePath);
        File.WriteAllText(Path.Combine(source, "old.gltf"), "{ damaged");
        Assert.Equal("Assets/old.gltf", project.Assets.Import(Path.Combine(source, "old.gltf")).RelativePath);
    }

    [Fact]
    public void Checking_TellsWhatAnAnimatorMisses()
    {
        using var tmp = new TempDir();
        var project = ProjectLoader.Open(ProjectCreator.Create(tmp.Path, "Game", "character").RootPath).Project!;
        var scene = project.LoadScene(project.Scenes[0].Id, new IssueList())!;
        string[] Check()
        {
            var issues = new IssueList();
            ProjectValidator.ValidateSceneContent(scene, "s", project.Assets, issues);
            return issues.Items.Select(i => i.Code).ToArray();
        }
        Assert.Empty(Check());
        scene.FindByName("Robot")!.GetComponent<ModelAnimator>()!.Animation = "Dance";
        Assert.Equal(["TS2008"], Check());
        scene.FindByName("Guard")!.GetComponent<MeshRenderer>()!.Model = default;
        Assert.Equal(["TS2008", "TS2007"], Check());
    }

    // ---- drawing

    [Fact]
    public void ThePicture_ShowsThePose_AndTheTurn_AndObjectsOfOneModelDiffer()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "blank");
        File.WriteAllBytes(project.FullPath("Assets/Robot.glb"), RobotModel.Glb());
        File.WriteAllText(project.FullPath("Assets/Robot.glb.meta"), new AssetMeta { Id = "robot", Type = AssetType.Model }.Serialize());
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        var scene = GameOnDisk.NewScene("S", SceneDimension.ThreeD);
        ModelAnimator Add(string animation, float x)
        {
            var o = scene.CreateObject(animation);
            o.Transform!.Position = new(x, 0, 0);
            o.AddComponent(new MeshRenderer { Model = new AssetRef("robot"), ModelTurn = x > 0 ? 180 : 0 });
            return o.AddComponent(new ModelAnimator { Animation = animation });
        }
        var idle = Add("Idle", -2);
        var fall = Add("Fall", 2);
        var queue = new RenderQueue3D();
        var library = new MeshLibrary();
        void Build() => queue.Build(scene, project.Assets, library, new MaterialLibrary());
        BoundingBox Of(ModelAnimator a) => queue.Draws.First(d => d.Object == a.GameObject).Bounds;
        Build();
        Assert.True(Of(idle).Max.Y > 1.4f && Of(fall).Max.Y > 1.4f);
        Assert.NotSame(queue.Draws[0].Pose, queue.Draws[^1].Pose);
        fall.PoseFor(queue.Draws[^1].Mesh);
        fall.Play("Fall", true, true);
        fall.Advance(1.1f);
        Build();
        Assert.True(Of(fall).Max.Y < 1.1f, $"{Of(fall).Max}");
        Assert.True(Of(idle).Max.Y > 1.4f);
        // It lies on its back, and the turned one lies the other way.
        var head = queue.Draws.Where(d => d.Object == fall.GameObject).SelectMany(d => d.Points.Select(p => Vector3.Transform(p, d.World))).MaxBy(p => MathF.Abs(p.Z));
        Assert.True(head.Z > 0.5f, $"{head}");
    }
}
