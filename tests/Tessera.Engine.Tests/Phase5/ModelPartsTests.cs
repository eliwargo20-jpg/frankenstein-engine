using System.Numerics;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Engine.Tests.Workflows;
using Tessera.EntityComponentSystem;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;
using static Tessera.Engine.Tests.Phase5.ModelAnimationTests;

namespace Tessera.Engine.Tests.Phase5;

/// <summary>What a character in a game needs: hiding parts of its model, holding things, and an animation on one part of the body.</summary>
[Collection("CSharpScripts")]
public sealed class ModelPartsTests
{
    /// <summary>The strip of <see cref="ModelAnimationTests"/>, whose "Tip" at x = 1 turns by 90° in a second, with a sword and a hat on it.</summary>
    private static Maker Armed()
    {
        var m = Strip();
        int p = m.Numbers("VEC3", 0, 0, 0, 0.2f, 0, 0, 0, 0.5f, 0);
        m.Set("nodes", """
            [ { "name": "Root", "children": [1] }, { "name": "Tip", "translation": [1, 0, 0], "children": [3, 4] }, { "name": "Body", "mesh": 0, "skin": 0 },
              { "name": "Sword, long", "mesh": 1 }, { "name": "Hat", "mesh": 1, "translation": [0, 1, 0] } ]
            """);
        var meshes = (System.Text.Json.Nodes.JsonArray)m.Root["meshes"]!;
        meshes.Add(System.Text.Json.Nodes.JsonNode.Parse($$"""{ "primitives": [ { "attributes": { "POSITION": {{p}} } } ] }"""));
        return m;
    }

    private static void AddModel(GameOnDisk g, string id, byte[] file, string extension)
    {
        File.WriteAllBytes(g.Project.FullPath($"Assets/{id}{extension}"), file);
        File.WriteAllText(g.Project.FullPath($"Assets/{id}{extension}.meta"), new AssetMeta { Id = id, Type = AssetType.Model }.Serialize());
    }

    private static GameOnDisk Disk(bool turning = false)
    {
        var g = new GameOnDisk(SceneDimension.ThreeD);
        using var tmp = new TempDir();
        AddModel(g, "armed", File.ReadAllBytes(Armed().Save(tmp)), ".gltf");
        AddModel(g, "robot", RobotModel.Glb(), ".glb");
        g.Project.Settings.Physics.Realistic3D = turning;
        g.Project.SaveSettings();
        g.Project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        return g;
    }

    private static GameObject Armed(GameOnDisk g, float turn = 0) =>
        g.Object("Me", 0, 0, 0, new MeshRenderer { Model = new AssetRef("armed"), ModelTurn = turn }, new ModelAnimator { BlendSeconds = 0 });

    private static Vector3 At(GameOnDisk g, string name) => g.Run.Scene.GetWorldMatrix(g.Get(name)).Translation;
    private static ModelAnimator Player(GameOnDisk g, string name = "Me") => g.Get(name).GetComponent<ModelAnimator>()!;

    // ---- parts of the model

    [Fact]
    public void Parts_HaveNames_AndAreHidden_WithTheirShadow()
    {
        using var g = Disk();
        var mesh = MeshLibrary.Shared(g.Project.Assets).Get(g.Project.Assets, "armed")!;
        Assert.Equal(["Sword  long", "Hat", "Body"], mesh.PartNames);
        Assert.Equal(["Root", "Tip"], mesh.Rig!.BodyParts); // nobody attaches something to a hat by mistake
        var me = Armed(g);
        var renderer = me.GetComponent<MeshRenderer>()!;
        string?[] Drawn()
        {
            var queue = new RenderQueue3D();
            queue.Build(g.Scene, g.Project.Assets, MeshLibrary.Shared(g.Project.Assets), new MaterialLibrary());
            return queue.Draws.Select(d => d.Part.Part).ToArray();
        }
        Assert.Equal(3, Drawn().Length);
        renderer.HiddenParts = "hat";
        Assert.Equal(["Sword  long", "Body"], Drawn());
        renderer.ShowPart("Sword  long", false);
        renderer.ShowPart("Sword  long", false);
        Assert.Equal("hat, Sword  long", renderer.HiddenParts);
        Assert.Equal(["Body"], Drawn());
        renderer.ShowPart("HAT", true);
        Assert.Equal(["Hat", "Body"], Drawn());
        g.SaveAndReopen();
        Assert.Equal("Sword  long", g.Scene.FindByName("Me")!.GetComponent<MeshRenderer>()!.HiddenParts);
    }

    [Fact]
    public void ABlock_ChangesTheWeapon_AndSaysWhatDoesNotExist()
    {
        using var g = Disk();
        var me = Armed(g);
        me.GetComponent<MeshRenderer>()!.HiddenParts = "Hat";
        g.Script(me, "me", "when gameStarts {\n model.showPart(\"show\", \"hat\")\n model.showPart(\"hide\", \"Sword  long\")\n model.showPart(\"hide\", \"Bow\")\n model.showPart(\"hide\", \"Bow\")\n}");
        g.Play().Frames(3);
        var r = g.Get("Me").GetComponent<MeshRenderer>()!;
        Assert.False(r.IsPartHidden("Hat"));
        Assert.True(r.IsPartHidden("Sword  long"));
        Assert.Equal("Me: The model of 'Me' has no part 'Bow'. It has: Sword  long, Hat, Body.", Assert.Single(g.Problems));
    }

    // ---- holding things

    [Theory, InlineData(0), InlineData(180)]
    public void SomethingAttached_MovesAndTurnsWithTheBodyPart(float turn)
    {
        using var g = Disk();
        var hat = g.Object("Charm", 1, 0, 0, new AttachToModel { BodyPart = "tip" }); // before its parent in the list
        var me = Armed(g, turn);
        me.Transform!.Position = new(5, 2, 0);
        me.Transform.Scale = new(2, 2, 2);
        g.Scene.SetParent(hat.Id, me.Id);
        g.Object("Gem", 1, 0, 0).Transform!.Rotation = default;
        g.Scene.SetParent(g.Scene.FindByName("Gem")!.Id, hat.Id); // and something inside of it

        // In the editor, before the game starts.
        var queue = new RenderQueue3D();
        queue.Build(g.Scene, g.Project.Assets, MeshLibrary.Shared(g.Project.Assets), new MaterialLibrary());
        float side = turn == 0 ? 1 : -1;
        Near(new(5 + side * 4, 2, 0), g.Scene.GetWorldMatrix(hat).Translation);

        g.Play().Frames(30);
        float angle = (float)Player(g).Time * MathF.PI / 2;
        Assert.InRange(angle, 0.7f, 0.9f);
        Near(new(5 + side * 2 * (1 + MathF.Cos(angle)), 2 + 2 * MathF.Sin(angle), 0), At(g, "Charm"));
        Near(new(5 + side * 2 * (1 + 2 * MathF.Cos(angle)), 2 + 4 * MathF.Sin(angle), 0), At(g, "Gem"));
        // Blocks and handles that move it "in the world" do that too.
        Space3D.MoveTo(g.Run.Scene, g.Get("Charm"), new(7, 8, 9));
        Near(new(7, 8, 9), At(g, "Charm"));
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void ASkeletonOfAnotherSize_LeavesWhatItHoldsAsBigAsItIs()
    {
        using var g = Disk();
        using var tmp = new TempDir();
        var m = Armed();
        m.Root["nodes"]![0]!["scale"] = new System.Text.Json.Nodes.JsonArray(0.01, 0.01, 0.01);
        AddModel(g, "small", File.ReadAllBytes(m.Save(tmp)), ".gltf");
        var me = g.Object("Me", 0, 0, 0, new MeshRenderer { Model = new AssetRef("small") });
        var o = g.Object("Box", 0, 0, 0, new AttachToModel { BodyPart = "Tip" });
        g.Scene.SetParent(o.Id, me.Id);
        g.Play().Frames(2);
        Near(new(0.01f, 0, 0), At(g, "Box")); // no ModelAnimator: as the model stands by itself
        Assert.Equal(1, new Vector3(g.Run.Scene.GetWorldMatrix(g.Get("Box")).M11, g.Run.Scene.GetWorldMatrix(g.Get("Box")).M12, 0).Length(), 3);
        Assert.Empty(g.Problems);
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Blocks_PickUpAndLetGo_AndWhatIsHeldPushesNobody(bool turning)
    {
        using var g = Disk(turning);
        g.Object("Floor", 0, -3, 0, new BoxCollider3D { Size = new(40, 1, 40) });
        var me = Armed(g);
        me.GetComponent<ModelAnimator>()!.Speed = 0;
        me.AddComponent(new Rigidbody3D { GravityScale = 0 });
        me.AddComponent(new BoxCollider3D { Size = new(3, 1, 1) }); // the sword will be inside of it
        g.Object("Sword", 6, -2.2f, 0, new Rigidbody3D(), new BoxCollider3D()).Transform!.Scale = new(0.5f, 0.5f, 0.5f);
        g.Script(me, "me", """
            var hits = 0
            var place = 0
            when message("take") { model.attach("Sword", "Tip") }
            when message("drop") { model.release("Sword") }
            when message("ask") { place = model.placeOf("Tip") }
            when collision("") { hits = hits + 1 }
            """);
        g.Play().Frames(60);
        Assert.InRange(At(g, "Sword").Y, -2.3f, -2.2f); // lies on the floor
        g.Send("take");
        g.Frames(60);
        Near(new(1, 0, 0), At(g, "Sword"));
        Near(Vector3.Zero, At(g, "Me"));
        Assert.Equal(0.5f, g.Get("Sword").Transform!.Scale.X, 3);
        Assert.Equal(0, g.Number("Me", "hits"));
        // It follows, and a ray from the one who holds it doesn't hit it.
        g.Get("Me").Transform!.Position = new(0, 4, 0);
        g.Frames(10);
        Near(new(1, 4, 0), At(g, "Sword"), 0.01f);
        Assert.Null(g.Run.Scene.Services!.Physics3D!.Raycast(new(-5, 4, 0), Vector3.UnitX, 30, ignore: g.Get("Me")));
        g.Send("ask");
        g.Frames(2);
        Near(new(1, 4, 0), g.Value("Me", "place").AsVector(), 0.01f);
        g.Get("Me").Transform!.Position = new(-6, 4, 0); // out of its way
        g.Frames(2);
        g.Send("drop");
        g.Frames(2);
        Assert.Null(g.Get("Sword").ParentId);
        Assert.InRange(At(g, "Sword").Y, 3.8f, 4.01f);
        Assert.InRange(At(g, "Sword").X, -5.01f, -4.5f);
        g.Get("Me").Transform!.Position = new(-16, 4, 0);
        g.Frames(150);
        Assert.InRange(At(g, "Sword").Y, -2.3f, -2.2f);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void HoldingWhatCannotBeHeld_IsExplained_AndChangesNothing()
    {
        using var g = Disk();
        var me = Armed(g);
        g.Script(me, "me", "when gameStarts {\n model.attach(\"Box\", \"Foot\")\n model.attach(\"me\", \"Tip\")\n model.release(\"Box\")\n}");
        var box = g.Object("Box", 3, 0, 0);
        g.Script(box, "box", "when gameStarts { model.attach(\"Me\", \"Tip\") }");
        g.Play().Frames(3);
        Assert.Equal(["Me: The model of 'Me' has no body part 'Foot'. It has: Root, Tip.", "Me: 'Me' can't hold 'Me', because it is that object or is inside of it.", "Box: 'Box' has no animated 3D model, so it has no body parts."], g.Problems);
        Assert.Null(g.Get("Box").ParentId);
        Near(new(3, 0, 0), At(g, "Box"));
    }

    // ---- an animation on one part of the body

    private static Vector3[] Bones(GameOnDisk g, params string[] names)
    {
        var o = g.Get("Bot");
        return names.Select(n => new AttachToModel { BodyPart = n }.PlaceOn(o)).Select(m => m.Translation + m.Translation + new Vector3(m.M21, m.M22, m.M23)).ToArray();
    }

    private static GameOnDisk Bots(string code)
    {
        var g = Disk();
        foreach (var name in new[] { "Bot", "Plain" })
            g.Object(name, 0, 0, 0, new MeshRenderer { Model = new AssetRef("robot") }, new ModelAnimator { Animation = "Walk" });
        g.Script(g.Scene.FindByName("Bot")!, "bot", "var said = \"\"\nvar yes = false\n" + code);
        return g.Play();
    }

    [Fact]
    public void AnArm_PlaysAnotherAnimation_WhileTheRestWalksOn()
    {
        using var g = Bots("""
            when message("wave") { animation.playOn("Cheer", "once", "Left Arm") }
            when message("ask") { yes = animation.isPlayingOn("Left Arm") }
            when animation.whenFinished("Cheer") { said = "over" }
            """);
        Matrix4x4 Part(string who, string part) => new AttachToModel { BodyPart = part }.PlaceOn(g.Get(who));
        float Off(string part) => Vector3.Distance(Vector3.Transform(-Vector3.UnitY, Part("Bot", part)), Vector3.Transform(-Vector3.UnitY, Part("Plain", part)));
        g.Frames(20);
        Assert.Equal(0, Off("Left Hand"), 4);
        g.Send("wave");
        g.Frames(2);
        Assert.InRange(Off("Left Hand"), 0.001f, 0.5f); // it begins softly
        g.Frames(40);
        Assert.True(Off("Left Hand") > 0.8f, $"{Off("Left Hand")}");
        foreach (var part in new[] { "Hips", "Spine", "Head", "Right Arm", "Right Hand", "Left Leg", "Right Foot" }) Assert.Equal(0, Off(part), 4);
        Assert.Equal("Walk", Player(g, "Bot").CurrentClipId);
        g.Send("ask");
        g.Frames(2);
        Assert.True(g.Value("Bot", "yes").AsBool());
        Assert.Equal("", g.Value("Bot", "said").AsText());
        g.Frames(50);
        Assert.Equal("over", g.Value("Bot", "said").AsText());
        g.Frames(20);
        Assert.Equal(0, Off("Left Hand"), 4); // and walks with the others again
        Assert.False(Player(g, "Bot").IsPlayingOn(""));
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void PartsInsideParts_AndRepeating_AndStopping()
    {
        using var g = Bots("");
        var a = Player(g, "Bot");
        a.BlendSeconds = 0;
        int over = 0;
        a.PartEnded += _ => over++;
        Matrix4x4 Hand() => new AttachToModel { BodyPart = "Left Hand" }.PlaceOn(g.Get("Bot"));
        a.PlayOn("Left Hand", "Walk", once: false);
        a.PlayOn("Left Arm", "Cheer", once: false); // the hand still wins on the hand
        g.Frames(200);
        Assert.True(a.IsPlayingOn("Left Hand") && a.IsPlayingOn("left arm") && !a.IsPlayingOn("Head"));
        Assert.Equal(0, over);
        var both = Hand();
        a.StopOn("Left Hand");
        Assert.NotEqual(both, Hand());
        a.StopOn("");
        Assert.False(a.IsPlayingOn(""));
        // The same one again doesn't start again, but another one takes its place.
        a.PlayOn("Head", "Cheer", once: true);
        g.Frames(45);
        a.PlayOn("Head", "Cheer", once: true);
        g.Frames(50);
        Assert.Equal(1, over);
        a.PlayOn("Head", "Cheer", once: true);
        a.PlayOn("Head", "Fall", once: true);
        g.Frames(80);
        Assert.Equal(2, over);
        // Also when nothing else plays.
        a.Reset();
        a.PlayOnStart = false;
        a.PlayOn("Left Arm", "Cheer", once: true);
        g.Frames(20);
        Assert.NotEqual(both, Hand());
        a.PlayOn("Tail", "Cheer", once: true);
        a.PlayOn("Head", "Dance", once: true);
        a.PlayOn("Tail", "Cheer", once: true);
        Assert.Equal(2, g.Problems.Count);
        Assert.Contains("no body part 'Tail'. It has: Hips, Spine, Head, Left Arm", g.Problems[0]);
        Assert.Contains("no animation 'Dance'", g.Problems[1]);
    }

    // ---- checking

    [Fact]
    public void Checking_TellsWhatHangsOnNothing()
    {
        using var g = Disk();
        var me = Armed(g);
        var o = g.Object("Box", 0, 0, 0, new AttachToModel { BodyPart = "Tip" });
        string[] Check()
        {
            var issues = new IssueList();
            ProjectValidator.ValidateSceneContent(g.Scene, "s", g.Project.Assets, issues);
            return issues.Items.Select(i => i.Code).Where(c => c.StartsWith("TS20")).ToArray();
        }
        Assert.Equal(["TS2009"], Check());
        g.Scene.SetParent(o.Id, me.Id);
        Assert.Empty(Check());
        o.GetComponent<AttachToModel>()!.BodyPart = "Foot";
        me.GetComponent<MeshRenderer>()!.HiddenParts = "Hat, Bow";
        Assert.Equal(["TS2010", "TS2009"], Check());
    }
}
