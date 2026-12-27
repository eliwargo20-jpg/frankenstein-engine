using System.Numerics;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Benchmarks;

/// <summary>
/// Makes the same large scene every time. Of 10 objects, 4 only stand there, 2 are moved by a component, 2 by a block script that also counts
/// and decides, 1 is animated and 1 falls with physics. All of them are drawn. Every tenth one is inside the object before it.
/// Used by the benchmark and by the performance tests.
/// </summary>
public static class LargeScenes
{
    public const string Mixed = "mixed", Still = "still", Scripts = "scripts", Bodies = "bodies", Animated = "animated", Resting = "resting", Search = "search";
    public static readonly string[] Kinds = [Mixed, Still, Scripts, Bodies, Animated, Resting, Search];

    private const string Script2D = """
        script "Busy"
        var count = 0
        var way = 1
        when gameStarts {
            forever {
                movement.moveBy(way * 0.02, 0)
                count += 1
                if count > 60 {
                    count = 0
                    way = 0 - way
                }
            }
        }
        when message("never") { count = 0 }
        """;

    private const string Script3D = """
        script "Busy"
        var count = 0
        var way = 1
        when gameStarts {
            forever {
                motion3d.moveBy(way * 0.02, 0, 0)
                count += 1
                if count > 60 {
                    count = 0
                    way = 0 - way
                }
            }
        }
        when message("never") { count = 0 }
        """;

    /// <summary>Everyone looks for the nearest other one in every frame, and goes there.</summary>
    private const string Search2D = """
        script "Search"
        var found = 0
        when gameStarts {
            forever {
                if objects.about("name", objects.nearest("Crowd", vectors.myPosition(), 3)) != "" { found += 1 }
                movement.moveBy(math.random(-1, 1) * 0.02, 0)
            }
        }
        """;

    private const string Spin3D = """
        script "Spin"
        when gameStarts { forever { motion3d.turn(0, 2, 0) } }
        """;

    /// <summary>Makes a project with one scene in an empty folder.</summary>
    /// <param name="exampleSheet">examples/PlatformerDemo, for its animated player.</param>
    public static GameProject Make(string folder, SceneDimension dimension, int objects, string what, string exampleSheet)
    {
        var project = ProjectCreator.Create(folder, "Large", "blank");
        foreach (var s in project.Scenes.ToList()) File.Delete(project.FullPath(s.RelativePath));
        foreach (var file in new[] { "Assets/Sprites/wick.png", "Assets/Sprites/wick.png.meta", "Animations/WickRun.anim.json" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(project.FullPath(file))!);
            File.Copy(Path.Combine(exampleSheet, file), project.FullPath(file));
        }
        bool deep = dimension == SceneDimension.ThreeD;
        Write(project, "busy", deep ? Script3D : Script2D);
        Write(project, "spin", Spin3D);
        if (what == Search) Write(project, "search", Search2D);

        var scene = new Scene("Large", "large") { Dimension = dimension };
        var camera = scene.CreateObject("Main Camera");
        int side = (int)MathF.Ceiling(MathF.Sqrt(objects));
        camera.AddComponent(new Camera { Projection = deep ? CameraProjection.Perspective : CameraProjection.Orthographic, OrthographicSize = side, FarClip = 1000 });
        camera.Transform!.Position = deep ? new(side, side * 1.5f, side * 3) : new(side, side, 10);
        if (deep) camera.Transform.Rotation = new(-40, 0, 0);
        var clip = AnimationClip.Deserialize(File.ReadAllText(project.FullPath("Animations/WickRun.anim.json")), new IssueList())!;

        if (deep)
        {
            var floor = scene.CreateObject("Floor");
            floor.Transform!.Position = new(side, -0.5f, side);
            floor.Transform.Scale = new(side * 4, 1, side * 4);
            floor.AddComponent(new MeshRenderer());
            floor.AddComponent(new BoxCollider3D());
        }
        if (!deep && what == Resting)
        {
            var ground = scene.CreateObject("Ground");
            ground.Transform!.Position = new(side, -1, 0);
            ground.AddComponent(new BoxCollider2D { Size = new(objects * 2, 1) });
        }
        GameObject? last = null;
        for (int i = 0; i < objects; i++)
        {
            int kind = what switch { Still => 0, Scripts => 6, Bodies or Resting => 9, Animated => 8, Search => 10, _ => i % 10 };
            var o = new GameObject($"Object {i}");
            o.AddComponent(new Transform { Position = deep ? new(i % side * 2, kind == 9 ? 2 : 0.5f, i / side * 2) : new(i % side * 2, i / side * 2, 0) });
            bool inside = i % 10 == 1 && last is not null && what == Mixed;
            if (inside) o.Transform!.Position = new(0.8f, 0.8f, 0);
            // Piles of five on the ground.
            if (what == Resting) o.Transform!.Position = deep ? new(i / 5 % side * 2, 0.5f + i % 5, i / 5 / side * 2) : new(i / 5 * 1.5f, i % 5 * 0.9f - 0.05f, 0);
            if (what == Search) o.Tag = "Crowd";
            scene.Add(o, inside ? last!.Id : null);
            last = o;
            var color = Color.FromBytes((byte)(80 + i * 37 % 150), (byte)(80 + i * 61 % 150), (byte)(80 + i * 89 % 150));
            if (deep)
            {
                o.AddComponent(new MeshRenderer { Shape = i % 3 == 0 ? PrimitiveShape.Sphere : PrimitiveShape.Cube, Color = color });
                if (kind is < 6 or 9 && !inside) o.AddComponent(new BoxCollider3D());
                if (kind is 4 or 5 && !inside) o.AddComponent(new Rigidbody3D { BodyType = BodyType3D.Kinematic, Velocity = new(0, 0.05f, 0) });
                if (kind == 8) o.AddComponent(new VisualScript { Script = new AssetRef("spin") });
                if (kind == 9) o.AddComponent(new Rigidbody3D());
            }
            else
            {
                o.AddComponent(new SpriteRenderer { Color = color, Size = new(0.9f, 0.9f), Sprite = kind == 8 ? new AssetRef(clip.Texture) : AssetRef.None });
                if (kind is < 4 or 9 && !inside) o.AddComponent(new BoxCollider2D { Size = new(0.9f, 0.9f) });
                if (kind is 4 or 5) o.AddComponent(new MovingPlatform2D { Travel = new(0.5f, 0), Speed = 0.5f });
                if (kind == 8) o.AddComponent(new SpriteAnimator { Clip = new AssetRef(clip.Id) });
                if (kind == 9) o.AddComponent(new Rigidbody2D());
            }
            if (kind == 10) o.AddComponent(new VisualScript { Script = new AssetRef("search") });
            if (kind is 6 or 7) o.AddComponent(new VisualScript { Script = new AssetRef("busy") });
        }
        project.SaveScene(scene);
        project.Settings.StartupScene = scene.Id;
        project.SaveSettings();
        return project;
    }

    private static void Write(GameProject project, string id, string code)
    {
        var read = BlockCode.Parse(code);
        if (read.Document is not { } doc || read.HasErrors) throw new InvalidOperationException(string.Join("\n", read.Issues));
        doc.Id = id;
        SafeFile.WriteAllText(project.FullPath($"{BlockScriptDocument.Folder}/{id}{BlockScriptDocument.FileExtension}"), doc.Serialize());
    }
}
