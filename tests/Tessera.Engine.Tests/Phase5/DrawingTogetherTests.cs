using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering.Rendering3D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests.Phase5;

/// <summary>Which 3D things share a draw call. (The pictures themselves need a graphics card: see TESTING.md.)</summary>
public sealed class DrawingTogetherTests
{
    private static List<int[]> Groups(Scene scene, MaterialLibrary materials, bool textured = true, bool together = true)
    {
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), materials);
        using var batches = new InstanceBatches(null!); // grouping needs no graphics card
        // Twice, because everything is used again for the next picture.
        for (int round = 0; round < 2; round++)
        {
            batches.Clear();
            for (int i = 0; i < queue.Draws.Count; i++) batches.Add(queue.Draws[i], i, textured, together, animated: false);
        }
        return batches.All.Select(b => b.Draws.ToArray()).ToList();
    }

    private static void Shape(Scene scene, PrimitiveShape shape, Color color, string? material = null)
    {
        var o = scene.CreateObject("Shape");
        o.Transform!.Position = new Vector3(scene.Objects.Count, 0, 0);
        o.AddComponent(new MeshRenderer { Shape = shape, Color = color, Material = material is null ? default : new AssetRef(material) });
    }

    [Fact]
    public void EqualShapes_AreOneDrawCall_WhateverTheirColorAndPlace()
    {
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        for (int i = 0; i < 100; i++) Shape(scene, i % 2 == 0 ? PrimitiveShape.Cube : PrimitiveShape.Sphere, new Color(i / 100f, 0, 0));
        var groups = Groups(scene, new MaterialLibrary());
        Assert.Equal(2, groups.Count);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * 2), groups[0]); // in the order of the scene
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i * 2 + 1), groups[1]);
    }

    [Fact]
    public void DifferentPictures_AreNotMixed_ButTheirShadowsAreDrawnTogether()
    {
        var materials = new MaterialLibrary();
        materials.Add(new Material { Id = "bricks", Texture = new AssetRef("bricks.png") });
        materials.Add(new Material { Id = "grass", Texture = new AssetRef("grass.png") });
        materials.Add(new Material { Id = "shiny", Metallic = 1, Roughness = 0.1f });
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        foreach (var m in new[] { "bricks", "grass", "bricks", "shiny", null }) Shape(scene, PrimitiveShape.Cube, Color.White, m);
        Assert.Equal([[0, 2], [1], [3, 4]], Groups(scene, materials));
        Assert.Equal([[0, 1, 2, 3, 4]], Groups(scene, materials, textured: false));
    }

    [Fact]
    public void SeeThroughThings_StayApart_BecauseTheirOrderMatters()
    {
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        for (int i = 0; i < 3; i++) Shape(scene, PrimitiveShape.Cube, new Color(1, 1, 1, 0.5f));
        Assert.Equal([[0], [1], [2]], Groups(scene, new MaterialLibrary(), together: false));
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), new MaterialLibrary());
        Assert.Equal([2, 1, 0], queue.SeeThroughPlaces(new Vector3(-5, 0, 0)).SelectMany(p => p)); // far to near
    }
}
