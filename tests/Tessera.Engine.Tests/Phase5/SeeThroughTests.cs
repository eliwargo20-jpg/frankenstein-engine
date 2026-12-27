using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase5;

/// <summary>Glass, ghosts and things that fade out in 3D.</summary>
public sealed class SeeThroughTests
{
    private static readonly Color Black = new(0, 0, 0);

    private static GameObject Pane(Scene scene, MaterialLibrary materials, float z, Color color, float width = 4)
    {
        var material = new Material { BaseColor = color, Unlit = true };
        materials.Add(material);
        var o = scene.CreateObject("z" + z);
        o.Transform!.Position = new(0, 0, z);
        o.Transform.Scale = new(width, width, 0.1f);
        o.AddComponent(new MeshRenderer { Material = new AssetRef(material.Id) });
        return o;
    }

    private static (int R, int G, int B) Middle(Scene scene, MaterialLibrary materials, float eyeZ = 5)
    {
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), materials);
        return Middle(queue, eyeZ);
    }

    private static (int R, int G, int B) Middle(RenderQueue3D queue, float eyeZ)
    {
        var r = new SoftwareRenderer3D();
        r.Resize(41, 41);
        var eye = new Vector3(0, 0, eyeZ);
        r.Render(queue, Matrix4x4.CreateLookAt(eye, Vector3.Zero, Vector3.UnitY), Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100), eye, Black);
        uint p = r.Pixels[20 * 41 + 20];
        return ((int)(p >> 16) & 255, (int)(p >> 8) & 255, (int)p & 255);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(-5)]
    public void GlassMixesWithWhatIsBehindIt_FromBothSides_WhateverTheOrder(float eye)
    {
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        var materials = new MaterialLibrary();
        // The glass is first in the list, so drawing in that order would hide the wall behind it.
        Pane(scene, materials, 0, new Color(1, 0, 0, 0.5f));
        Pane(scene, materials, -2 * MathF.Sign(eye), new Color(0, 0, 1));
        var (r, g, b) = Middle(scene, materials, eye);
        Assert.InRange(r, 125, 130);
        Assert.Equal(0, g);
        Assert.InRange(b, 125, 130);
    }

    [Theory]
    [InlineData(5, 64, 128)]
    [InlineData(-5, 128, 64)]
    public void TwoPanes_AreMixedFromFarToNear(float eye, int red, int green)
    {
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        var materials = new MaterialLibrary();
        Pane(scene, materials, 1, new Color(0, 1, 0, 0.5f));
        Pane(scene, materials, -1, new Color(1, 0, 0, 0.5f));
        var (r, g, _) = Middle(scene, materials, eye);
        Assert.InRange(r, red - 3, red + 3);
        Assert.InRange(g, green - 3, green + 3);
    }

    [Fact]
    public void SomethingSolidInFrontHidesGlass_AndSomethingFadedOutIsGone()
    {
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        var materials = new MaterialLibrary();
        var front = Pane(scene, materials, 1, new Color(0, 1, 0));
        Pane(scene, materials, 0, new Color(1, 0, 0, 0.5f));
        Assert.Equal((0, 255, 0), Middle(scene, materials));
        front.GetComponent<MeshRenderer>()!.Color = new Color(1, 1, 1, 0);
        var (r, g, _) = Middle(scene, materials);
        Assert.InRange(r, 125, 130);
        Assert.Equal(0, g);
    }

    [Fact]
    public void AFadedThing_DoesntShowItsInside()
    {
        // A box with a second one inside, in one object: only the outside may be mixed in.
        var scene = new Scene("s") { Dimension = SceneDimension.ThreeD };
        var materials = new MaterialLibrary();
        var o = Pane(scene, materials, 0, new Color(1, 0, 0, 0.5f));
        o.Transform!.Scale = new(4, 4, 4);
        var queue = new RenderQueue3D();
        queue.Build(scene, null, new MeshLibrary(), materials);
        var inner = queue.Draws[0];
        queue.Draws.Insert(0, inner with { World = Matrix4x4.CreateScale(0.5f) * inner.World, Surface = inner.Surface with { BaseColor = new Color(0, 1, 0, 0.5f) } });
        var (r, g, _) = Middle(queue, 8);
        Assert.InRange(r, 125, 130);
        Assert.Equal(0, g);
        Assert.Equal(2, Assert.Single(queue.SeeThrough(Vector3.Zero)).Count);
        Assert.All(queue.Draws, d => Assert.True(d.HasShadow));
    }

    [Theory]
    [InlineData("BLEND", 0.25f)]
    [InlineData("OPAQUE", 1f)]
    [InlineData(null, 1f)]
    public void AModelIsOnlySeeThroughWhenItsMaterialSaysSo(string? mode, float solid)
    {
        using var tmp = new TempDir();
        var points = string.Concat(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }.SelectMany(BitConverter.GetBytes).Select(b => (char)b)).Select(c => (byte)c).ToArray();
        var file = Path.Combine(tmp.Path, "m.gltf");
        File.WriteAllText(file, $$"""
            { "asset": { "version": "2.0" }, "scenes": [{ "nodes": [0] }], "nodes": [{ "mesh": 0 }],
              "meshes": [{ "primitives": [{ "attributes": { "POSITION": 0 }, "material": 0 }] }],
              "materials": [{ {{(mode is null ? "" : $"\"alphaMode\": \"{mode}\",")}} "pbrMetallicRoughness": { "baseColorFactor": [1, 1, 1, 0.25] } }],
              "accessors": [{ "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [1, 1, 0] }],
              "bufferViews": [{ "buffer": 0, "byteLength": 36 }], "buffers": [{ "byteLength": 36, "uri": "data:application/octet-stream;base64,{{Convert.ToBase64String(points)}}" }] }
            """);
        var issues = new IssueList();
        var mesh = ModelImporter.Load(file, issues);
        Assert.True(mesh is not null, string.Join("\n", issues.Items));
        Assert.Equal(solid, mesh!.Materials[0].BaseColor.A, 0.001);
    }

    [Fact]
    public void AnObjFileCanHaveGlass()
    {
        using var tmp = new TempDir();
        File.WriteAllText(Path.Combine(tmp.Path, "m.mtl"), "newmtl glass\nd 0.4\nKd 1 0 0\nnewmtl other\nKd 0 1 0\nTr 0.3\nnewmtl zero\nKd 0 0 1\nd 0\n");
        File.WriteAllText(Path.Combine(tmp.Path, "m.obj"), "mtllib m.mtl\nv 0 0 0\nv 1 0 0\nv 0 1 0\nusemtl glass\nf 1 2 3\nusemtl other\nf 1 2 3\nusemtl zero\nf 1 2 3\n");
        var mesh = ModelImporter.Load(Path.Combine(tmp.Path, "m.obj"), new IssueList())!;
        Assert.Equal(0.4f, mesh.Materials.First(m => m.Name == "glass").BaseColor.A, 0.001);
        Assert.Equal(1f, mesh.Materials.First(m => m.Name == "glass").BaseColor.R, 0.001);
        Assert.Equal(0.7f, mesh.Materials.First(m => m.Name == "other").BaseColor.A, 0.001);
        Assert.Equal(1f, mesh.Materials.First(m => m.Name == "zero").BaseColor.A, 0.001);
    }
}
