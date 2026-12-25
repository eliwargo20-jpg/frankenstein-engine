using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>What the block tests in <see cref="Audit.BlockBehaviourTests"/> can't say: curves, colors and the project's setting for loops.</summary>
[Collection("CSharpScripts")]
public sealed class TweenAndLoopTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-tween-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void EveryCurve_StartsAtTheStart_AndEndsAtTheEnd()
    {
        Assert.All(Easing.Names, n => { Assert.Equal(0, Easing.At(n, 0), 6); Assert.Equal(1, Easing.At(n, 1), 6); });
        Assert.Equal(0.5, Easing.At("evenly", 0.5));
        Assert.True(Easing.At("speeding up", 0.5) < 0.5 && Easing.At("slowing down", 0.5) > 0.5);
        Assert.Contains(Enumerable.Range(0, 100), i => Easing.At("past it and back", i / 100.0) > 1.05);
        Assert.All(Enumerable.Range(0, 101), i => Assert.InRange(Easing.At("with a bounce", i / 100.0), 0, 1));
        Assert.Equal(Easing.At(Easing.Smoothly, 0.3), Easing.At("a name from a newer version", 0.3));
    }

    private Scene Play(string code, int frames, Action<GameObject>? set = null, bool? fastLoops = null, Action<int, Scene>? each = null)
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        if (fastLoops is { } fast) { project.Settings.FastLoops = fast; project.SaveSettings(); }
        var read = BlockCode.Parse("script \"S\"\n" + code);
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = "s";
        File.WriteAllText(project.FullPath("VisualScripts/s" + BlockScriptDocument.FileExtension), read.Document.Serialize());
        var scene = new Scene("Main", project.Scenes[0].Id);
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        var me = scene.CreateObject("Me");
        me.AddComponent(new VisualScript { Script = new AssetRef("s") });
        set?.Invoke(me);
        project.SaveScene(scene);
        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        using var run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, new InputState()));
        for (int i = 0; i < frames; i++) { run.Update(1f / 60); each?.Invoke(i, run.Scene); }
        return run.Scene;
    }

    [Fact]
    public void ColorAndFade_ChangeTogether_WithoutDisturbingEachOther()
    {
        var scene = Play("when gameStarts { graphics.colorTo(\"#FF0000\", 0.5, \"evenly\", \"and go on\")\n graphics.fadeTo(50, 0.25, \"evenly\", \"and go on\") }", 40,
            o => o.AddComponent(new SpriteRenderer { Color = Color.White }),
            each: (i, s) => { if (i == 15) Assert.InRange(s.FindByName("Me")!.GetComponent<SpriteRenderer>()!.Color.G, 0.4f, 0.6f); });
        var c = scene.FindByName("Me")!.GetComponent<SpriteRenderer>()!.Color;
        Assert.Equal(new Color(1, 0, 0, 0.5f), c);
    }

    [Fact]
    public void HideShowAndColor_WorkOn3DShapes()
    {
        Rendering3D.MeshRenderer Shape(Scene s) => s.FindByName("Me")!.GetComponent<Rendering3D.MeshRenderer>()!;
        var scene = Play("when gameStarts { graphics.hide()\n graphics.setColor(\"#FF0000\")\n wait 0.2\n graphics.show()\n graphics.colorTo(\"#0000FF\", 0.2) }", 60,
            o => o.AddComponent(new Rendering3D.MeshRenderer()),
            each: (i, s) => { if (i == 5) Assert.Equal((false, "#FF0000"), (Shape(s).Visible, Shape(s).Color.ToHex())); });
        Assert.Equal((true, "#0000FF"), (Shape(scene).Visible, Shape(scene).Color.ToHex()));
    }

    [Fact]
    public void AFadingObject_CanLoseItsPicture()
    {
        var scene = Play("var r = 0\nwhen gameStarts { graphics.fadeTo(0, 0.5)\n r = 1 }", 40, o => o.AddComponent(new SpriteRenderer()),
            each: (i, s) => { if (i == 5) { var o = s.FindByName("Me")!; o.RemoveComponent(o.GetComponent<SpriteRenderer>()!); } });
        Assert.Equal(1, scene.FindByName("Me")!.GetComponent<VisualScript>()!.GetVariable("r").AsNumber());
    }

    [Theory, InlineData(true, 1000), InlineData(false, 5)]
    public void TheProject_SaysHowFastItsLoopsAre(bool fast, int turns)
    {
        var scene = Play("var q = 0\nwhen gameStarts { repeat 1000 { q += 1 } }", 5, fastLoops: fast);
        Assert.Equal(turns, scene.FindByName("Me")!.GetComponent<VisualScript>()!.GetVariable("q").AsNumber());
    }

    [Fact]
    public void NewProjectsHaveFastLoops_AndOlderOnesStayAsTheyAre()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        var text = File.ReadAllText(project.ProjectFilePath);
        Assert.Contains("\"fastLoops\": true", text);
        var issues = new IssueList();
        var old = ProjectSettings.Deserialize(text.Replace("\"fastLoops\": true,", ""), issues)!;
        Assert.Empty(issues.Items);
        Assert.False(old.FastLoops);
        Assert.DoesNotContain("fastLoops", old.Serialize());
        Assert.True(ProjectSettings.Deserialize(text, issues)!.FastLoops);
    }
}
