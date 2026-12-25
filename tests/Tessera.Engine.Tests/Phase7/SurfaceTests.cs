using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>Materials in the editor's 3D view: pictures, light and new material files.</summary>
public class SurfaceTests
{
    /// <summary>A plane seen from straight above, 64 x 64 pixels, that fills the view.</summary>
    private static uint[] Draw(Material material, SurfacePicture? picture = null, Action<MeshRenderer>? change = null, bool light = true)
    {
        var scene = new Scene("S") { Dimension = SceneDimension.ThreeD };
        var o = scene.CreateObject("Plane");
        var renderer = new MeshRenderer { Shape = PrimitiveShape.Plane, Material = new AssetRef(material.Id) };
        change?.Invoke(renderer);
        o.AddComponent(renderer);
        var sun = scene.CreateObject("Sun");
        sun.Transform!.Rotation = new Vector3(-90, 0, 0);
        sun.AddComponent(new Light { LightType = light ? LightType.Directional : LightType.Ambient });
        var materials = new MaterialLibrary();
        materials.Add(material);
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), materials);
        var r = new SoftwareRenderer3D { Pictures = _ => picture };
        r.Resize(64, 64);
        var eye = new Vector3(0, 5, 0);
        r.Render(queue, Matrix4x4.CreateLookAt(eye, Vector3.Zero, -Vector3.UnitZ), Matrix4x4.CreateOrthographic(1, 1, 0.1f, 10), eye, Color.Black);
        return r.Pixels;
    }

    private static (int R, int G, int B) At(uint[] p, int x, int y) => ((int)(p[y * 64 + x] >> 16 & 255), (int)(p[y * 64 + x] >> 8 & 255), (int)(p[y * 64 + x] & 255));

    /// <summary>Red and green above, blue and white below.</summary>
    private static readonly ImagePixels Four = new(2, 2, [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]);
    private static Material Pictured(Vector2 tiling) => new() { Id = "m", Texture = new AssetRef("p"), Unlit = true, Tiling = tiling };

    [Fact]
    public void Pictures_AreShown_TheRightWayUp_AndRepeat()
    {
        var once = Draw(Pictured(Vector2.One), new SurfacePicture(Four, TextureFilter.Point));
        Assert.Equal(((255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)), (At(once, 5, 5), At(once, 58, 5), At(once, 5, 58), At(once, 58, 58)));
        var twice = Draw(Pictured(new Vector2(2, 1)), new SurfacePicture(Four, TextureFilter.Point));
        Assert.Equal(((255, 0, 0), (0, 255, 0), (255, 0, 0), (0, 255, 0)), (At(twice, 5, 5), At(twice, 24, 5), At(twice, 40, 5), At(twice, 60, 5)));
        var smooth = At(Draw(Pictured(Vector2.One), new SurfacePicture(Four, TextureFilter.Linear)), 32, 16);
        Assert.InRange(smooth.R, 120, 136); // halfway between red and green
        Assert.InRange(smooth.G, 120, 136);
    }

    [Fact]
    public void ThePictureIsMixedWithTheColor_AndAMissingOneLeavesItPlain()
    {
        var m = Pictured(Vector2.One);
        m.BaseColor = new Color(1, 0, 0);
        Assert.Equal((0, 0, 0), At(Draw(m, new SurfacePicture(Four, TextureFilter.Point)), 58, 5)); // green picture on red
        Assert.Equal((255, 0, 0), At(Draw(m), 58, 5));
    }

    [Fact]
    public void WithoutLight_TheColorIsExact_AndAHiddenShapeIsGone()
    {
        var m = new Material { Id = "m", Unlit = true, BaseColor = Color.FromBytes(40, 120, 200) };
        var (r, g, b) = At(Draw(m), 32, 32);
        Assert.InRange(r, 39, 41); Assert.InRange(g, 119, 121); Assert.InRange(b, 199, 201);
        Assert.Equal((0, 0, 0), At(Draw(m, change: x => x.Visible = false), 32, 32));
    }

    [Fact]
    public void AWhitePicture_ChangesNothing_WhateverTheSurface()
    {
        var white = new SurfacePicture(new ImagePixels(1, 1, [255, 255, 255, 255]), TextureFilter.Linear);
        foreach (var (metal, rough) in new[] { (0f, 1f), (0f, 0.2f), (1f, 0.3f), (0.5f, 0.5f) })
        {
            var m = new Material { Id = "m", BaseColor = Color.FromBytes(200, 90, 40), Metallic = metal, Roughness = rough, Texture = new AssetRef("p"), Emissive = Color.FromBytes(20, 0, 30) };
            var (with, without) = (At(Draw(m, white), 20, 20), At(Draw(m), 20, 20));
            Assert.InRange(Math.Abs(with.R - without.R) + Math.Abs(with.G - without.G) + Math.Abs(with.B - without.B), 0, 3);
        }
    }

    [Fact]
    public void MetalShinesInItsOwnColor_PlasticShinesWhite()
    {
        Material M(float metal) => new() { Id = "m", BaseColor = new Color(1, 0, 0), Metallic = metal, Roughness = 0.3f };
        Assert.True(At(Draw(M(0)), 32, 32).B > 60);
        Assert.True(At(Draw(M(1)), 32, 32).B < 5);
    }

    [Fact]
    public void NewMaterials_AreFoundAsAssets_AndBadNamesAreRefused()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game", "blank");
        var made = MaterialLibrary.Create(project, " Old Wood ");
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        Assert.Equal(("Materials/Old Wood.material.json", AssetType.Material), (project.Assets.Get(made.Id)!.RelativePath, project.Assets.Get(made.Id)!.Type));
        Assert.Contains("already", Assert.Throws<ArgumentException>(() => MaterialLibrary.Create(project, "Old Wood")).Message);
        Assert.Throws<ArgumentException>(() => MaterialLibrary.Create(project, "../x"));
        Assert.Throws<ArgumentException>(() => MaterialLibrary.Create(project, ""));
        Assert.True(ProjectValidator.Validate(project.RootPath).IsValid);
    }

    [Fact]
    public void CopiesOfAMaterial_KeepWhatTheFileHadExtra()
    {
        var m = Material.Deserialize("""{ "formatVersion": 1, "id": "a", "name": "A", "sparkle": 3 }""", new IssueList())!;
        var copy = m.Copy();
        copy.Roughness = 0.1f;
        Assert.False(copy.Same(m));
        Assert.Equal(0.6f, m.Roughness);
        Assert.Contains("sparkle", copy.Serialize());
    }
}
