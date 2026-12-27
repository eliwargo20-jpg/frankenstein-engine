using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics3D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Games seen through the eyes of the player: looking around, holding the mouse, and letting go of it.</summary>
public sealed class FirstPersonTests
{
    private static GameOnDisk Game(bool withComponent = true, string? script = null)
    {
        var g = new GameOnDisk(SceneDimension.ThreeD);
        foreach (var old in g.Scene.Objects.Where(o => o.GetComponent<Camera>() is not null).ToList()) g.Scene.Remove(old.Id);
        g.Object("Ground", 0, -0.5f, 0, new BoxCollider3D { Size = new(60, 1, 60) });
        var hero = g.Object("Hero", 0, 1, 0, new MeshRenderer { Shape = PrimitiveShape.Capsule }, new Rigidbody3D(), new CapsuleCollider3D { Radius = 0.4f, Height = 2 }, new CharacterController3D { MoveSpeed = 4 });
        var camera = g.Object("Camera", 9, 9, 9, new Camera { Projection = CameraProjection.Perspective, Primary = true });
        if (withComponent) camera.AddComponent(new FirstPersonCamera { Target = new EntityRef(hero.Id) });
        if (script is not null) g.Script(hero, "hero", script);
        return g;
    }

    private static GameObject Find(GameOnDisk g, string name) => g.Run.Scene.Objects.First(o => o.Name == name);

    [Fact]
    public void TheMouseLooksAround_AndWalkingGoesWhereOneLooks()
    {
        using var g = Game();
        g.Play().Frames(2);
        Assert.True(g.Keys.IsMouseLocked);
        Assert.True(Vector3.Distance(g.At("Camera"), g.At("Hero") + new Vector3(0, 0.6f, 0)) < 0.03f, $"{g.At("Camera")}"); // 1.6 above its feet
        g.Frames(30, () => g.Keys.AddMouseMove(new(25, 0))); // 90 degrees to the right
        g.Frames(1);
        Assert.InRange(Find(g, "Camera").Transform!.Rotation.Y, -90.1f, -86);
        Assert.Equal(Find(g, "Camera").Transform!.Rotation.Y, Find(g, "Hero").Transform!.Rotation.Y, 0.01);
        var from = g.At("Hero");
        g.Keys.SetKey(Key.W, true);
        g.Frames(60);
        g.Keys.SetKey(Key.W, false);
        var way = g.At("Hero") - from;
        Assert.True(way.X is > 3.5f and < 4.05f, $"{way} camera {Find(g, "Camera").Transform!.Rotation} body {Find(g, "Hero").GetComponent<Rigidbody3D>()!.Velocity}");
        Assert.InRange(MathF.Abs(way.Z), 0, 0.3f);
        Assert.True(Vector3.Distance(g.At("Camera"), g.At("Hero") + new Vector3(0, 0.6f, 0)) < 0.05f);
        // Walking sideways doesn't turn the player away from where they look.
        g.Keys.SetKey(Key.D, true);
        g.Frames(20);
        Assert.InRange(Find(g, "Hero").Transform!.Rotation.Y, -90.1f, -86);
    }

    [Fact]
    public void OneCannotLookFurtherThanStraightUp_AndAStickWorksToo()
    {
        using var g = Game();
        g.Play().Frames(2);
        g.Frames(60, () => g.Keys.AddMouseMove(new(0, -100)));
        Assert.Equal(85, Find(g, "Camera").Transform!.Rotation.X, 0.01);
        g.Keys.SetGamepadAxis(0, GamepadAxis.RightY, -1);
        g.Frames(30);
        Assert.InRange(Find(g, "Camera").Transform!.Rotation.X, 0, 10);
        g.Keys.SetGamepadAxis(0, GamepadAxis.RightY, 0.05f); // a stick that isn't quite in the middle
        float now = Find(g, "Camera").Transform!.Rotation.X;
        g.Frames(30);
        Assert.Equal(now, Find(g, "Camera").Transform!.Rotation.X, 0.001);
    }

    [Fact]
    public void EscapeLetsGoOfTheMouse_AndAClickTakesItAgain()
    {
        using var g = Game();
        g.Play().Frames(2);
        g.Keys.SetKey(Key.Escape, true);
        g.Frames(1);
        g.Keys.SetKey(Key.Escape, false);
        Assert.False(g.Keys.IsMouseLocked);
        float now = Find(g, "Camera").Transform!.Rotation.Y;
        g.Frames(5, () => g.Keys.AddMouseMove(new(50, 0)));
        Assert.Equal(now, Find(g, "Camera").Transform!.Rotation.Y, 0.001);
        g.Keys.SetMouseButton(MouseButton.Left, true);
        g.Frames(1);
        Assert.True(g.Keys.IsMouseLocked);
    }

    [Fact]
    public void AClickOnAButtonDoesntTakeTheMouse()
    {
        using var g = Game();
        g.Object("Button", 0, 0, 0, new Tessera.UI.UiButton { Size = new(4, 4) });
        g.Play().Frames(2);
        g.Run.Services.ScreenSize = new(800, 600);
        g.Keys.SetMousePosition(new(400, 300));
        g.Keys.SetKey(Key.Escape, true);
        g.Frames(2);
        g.Keys.SetMouseButton(MouseButton.Left, true);
        g.Frames(2);
        Assert.False(g.Keys.IsMouseLocked);
    }

    [Fact]
    public void ThePlayerIsNotInTheOwnPicture_ButHasAShadow()
    {
        using var g = Game();
        var hat = g.Object("Hat", 0, 1, 0, new MeshRenderer());
        hat.ParentId = g.Scene.Objects.First(o => o.Name == "Hero").Id;
        g.Object("Tree", 0, 0, -5, new MeshRenderer());
        g.Play().Frames(2);
        var queue = new RenderQueue3D();
        queue.Build(g.Run.Scene, g.Project.Assets, new MeshLibrary(), new MaterialLibrary(), Find(g, "Camera").GetComponent<Camera>());
        Assert.Equal(["Hero", "Hat"], queue.Draws.Where(d => d.ShadowOnly).Select(d => d.Object.Name));
        Assert.Contains(queue.Draws, d => d.Object.Name == "Tree" && !d.ShadowOnly);
    }

    [Fact]
    public void BlocksStartAndEndTheView_AndHoldTheMouse()
    {
        using var g = Game(withComponent: false, """
            var right = 0
            var held = 0
            when gameStarts { camera.firstPerson("me", 1.5) }
            when gameStarts { forever { right += input.mouseMove("right") } }
            when message("menu") { input.lockMouse("free") }
            when message("on") { input.lockMouse("lock") }
            when message("above") { camera.followFrom("me", vectors.make(0, 5, 9)) }
            """);
        g.Play().Frames(3);
        Assert.True(g.Keys.IsMouseLocked);
        Assert.InRange(g.At("Camera").Y, 1.45f, 1.55f);
        g.Frames(4, () => g.Keys.AddMouseMove(new(10, 3)));
        g.Frames(1);
        Assert.Equal(40, g.Number("Hero", "right"), 0.001);
        g.Send("menu");
        g.Frames(2);
        Assert.False(g.Keys.IsMouseLocked);
        g.Send("on");
        g.Frames(2);
        Assert.True(g.Keys.IsMouseLocked);
        g.Send("above");
        g.Frames(120);
        Assert.False(g.Keys.IsMouseLocked);
        Assert.InRange(g.At("Camera").Y, 5.5f, 6.5f);
        Assert.Null(Find(g, "Camera").GetComponent<Camera>()!.Inside);
        Assert.Empty(g.Problems);
    }

    [Fact]
    public void ASimulatedScriptMovesTheMouse()
    {
        Assert.True(SimulatedInputScript.TryParse("MouseMove=4x-2@1-3", out var script, out _));
        Assert.Equal("MouseMove=4x-2@1-3", script!.ToString());
        var state = new InputState();
        var sum = Vector2.Zero;
        for (int f = 0; f < 6; f++) { script.Apply(state, f); sum += state.MouseMove; state.NextFrame(); }
        Assert.Equal(new Vector2(12, -6), sum);
        Assert.False(SimulatedInputScript.TryParse("MouseMove=4@1", out _, out var error));
        Assert.Contains("MouseMove=4x0", error);
    }
}
