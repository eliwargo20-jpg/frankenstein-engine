using System.Numerics;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.SceneEditor;
using Tessera.EntityComponentSystem;
using Tessera.Navigation;
using Tessera.Physics2D;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>The scene views show where the selected character can walk.</summary>
public sealed class WalkableGroundTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-ground-" + Guid.NewGuid().ToString("N"));
    public void Dispose() => Directory.Delete(_dir, true);

    private EditorSession Open(string template)
    {
        Directory.CreateDirectory(_dir);
        var project = ProjectLoader.Open(ProjectCreator.Create(_dir, "Game", template).RootPath).Project!;
        return new EditorSession(project, project.LoadScene(project.Scenes[0].Id, new IssueList())!);
    }

    private static bool Marked(WalkableGround g, float x, float z) => g.Lines.Any(l =>
        MathF.Min(l.A.X, l.B.X) - 0.3f <= x && x <= MathF.Max(l.A.X, l.B.X) + 0.3f && MathF.Min(l.A.Z, l.B.Z) - 0.3f <= z && z <= MathF.Max(l.A.Z, l.B.Z) + 0.3f);

    [AvaloniaFact]
    public void TheYard_IsMarkedAroundTheBoxes_AndFollowsChanges()
    {
        var s = Open("character");
        var ground = new WalkableGround();
        ground.Update(s);
        Assert.Null(ground.Hint);
        Assert.Empty(ground.Lines);
        s.Select(s.Scene.FindByName("Guard"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ground.Update(s);
        Console.WriteLine($"yard: {clock.ElapsedMilliseconds} ms, {ground.Lines.Count} lines");
        Assert.Equal("Guard can walk on the marked ground.", ground.Hint);
        Assert.InRange(ground.Lines.Count, 60, 1500);
        Assert.True(Marked(ground, 0, 0) && Marked(ground, 7, 4.5f));
        Assert.False(Marked(ground, 7, 2) || Marked(ground, -7, -1)); // not in a box, and not on top of it either
        Assert.All(ground.Lines, l => Assert.InRange(l.A.Y, -0.01f, 0.05f));
        var before = ground.Lines;
        ground.Update(s);
        Assert.Same(before, ground.Lines); // nothing is done again
        s.Scene.FindByName("Right Box")!.Transform!.Position = new(4, 0.6f, 2);
        ground.Update(s);
        Assert.True(Marked(ground, 7, 2) && !Marked(ground, 4, 2));
        s.Selected!.Transform!.Position = new(4, 0, 2);
        ground.Update(s);
        Assert.Empty(ground.Lines);
        Assert.Contains("stands in something solid", ground.Hint);
    }

    [AvaloniaFact]
    public void InsideAModel_TheRoomsAndHillsAreMarked_ButNotTheWalls()
    {
        var s = Open("first-person");
        var ground = new WalkableGround();
        s.Select(s.Scene.FindByName("Ghost"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ground.Update(s);
        Console.WriteLine($"house: {clock.ElapsedMilliseconds} ms, {ground.Lines.Count} lines");
        Assert.Equal("Ghost can walk on the marked ground.", ground.Hint);
        Assert.True(Marked(ground, 3, -8) && Marked(ground, -3, -8) && Marked(ground, 0, -2.5f) && Marked(ground, 0, 6) && Marked(ground, -13.5f, 4), "rooms, garden and hill");
        Assert.Contains(ground.Lines, l => l.A.Y > 2);
        Assert.DoesNotContain(ground.Lines, l => l.A.Y > 2.6f); // not on the roof
        Assert.DoesNotContain(ground.Lines, l => MathF.Abs(l.A.X) < 0.2f && l.A.Z is > -9 and < -5.5f); // the wall between the back rooms
    }

    [AvaloniaFact]
    public void In2D_TheFreeGroundIsFilled_AndGravityIsExplained()
    {
        var s = Open("blank");
        var wall = s.Scene.CreateObject("Wall");
        wall.AddComponent(new BoxCollider2D { Size = new(4, 1) });
        var bot = s.Scene.CreateObject("Bot");
        bot.Transform!.Position = new(0, 1.2f, 0);
        bot.AddComponent(new Rigidbody2D { GravityScale = 0 });
        bot.AddComponent(new CircleCollider2D { Radius = 0.4f });
        bot.AddComponent(new PathWalker());
        s.Select(bot);
        var view = new SceneViewport { Width = 600, Height = 400 };
        var window = new Avalonia.Controls.Window { Width = 600, Height = 400, Content = view };
        view.Attach(s);
        window.Show();
        window.CaptureRenderedFrame()?.Dispose();
        Assert.Equal("Bot can walk on the marked ground.", view.Ground.Hint);
        bool Free(float x, float y) => view.Ground.Lines.Any(l => l.A.X - 0.1f <= x && x <= l.B.X + 0.1f && MathF.Abs(l.A.Y - y) <= view.Ground.Width);
        Assert.True(Free(0, 1.2f) && Free(0, -1.2f));
        Assert.False(Free(0, 0.6f));
        bot.GetComponent<Rigidbody2D>()!.GravityScale = 1;
        view.InvalidateVisual();
        window.CaptureRenderedFrame()?.Dispose();
        Assert.Empty(view.Ground.Lines);
        Assert.Contains("only walks left and right", view.Ground.Hint);
        window.Close();
    }
}
