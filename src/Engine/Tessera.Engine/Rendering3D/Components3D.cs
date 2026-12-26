using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Rendering3D;

/// <summary>Draws a 3D mesh: a built-in shape or a model file (glTF/GLB/OBJ), with a material.</summary>
[ComponentInfo("MeshRenderer", Category = "3D",
    Description = "Draws a 3D mesh: a built-in shape, or a model from Assets/ (.gltf, .glb, .obj). The material sets color, texture, metallic and roughness.")]
public sealed class MeshRenderer : Component
{
    [Property("Built-in shape, used when no model is set. Cube, Sphere and Plane are 1 unit wide; Capsule is 2 units tall.")]
    public PrimitiveShape Shape { get; set; } = PrimitiveShape.Cube;

    [Property("Model asset id (.gltf, .glb or .obj in Assets/). Overrides 'shape'.", AssetType = AssetType.Model)]
    public AssetRef Model { get; set; }

    [Property("Degrees the model is turned around its middle. Most characters in .glb files look backward here: 180 makes them walk forward.", Min = -360, Max = 360)]
    public float ModelTurn { get; set; }

    [Property("Material id (Materials/*.material.json). Empty = the model's own colors, or white.", AssetType = AssetType.Material)]
    public AssetRef Material { get; set; }

    [Property("Tint multiplied with the material color.")]
    public Color Color { get; set; } = Color.White;

    [Property("Off = it can't be seen and has no shadow. Physics still works.")]
    public bool Visible { get; set; } = true;

    [Property("Casts shadows from shadow-casting lights.")]
    public bool CastShadows { get; set; } = true;
}

/// <summary>Kind of light.</summary>
public enum LightType
{
    /// <summary>Sunlight: parallel rays along the object's forward direction (-Z after rotation). Can cast shadows.</summary>
    Directional,
    /// <summary>A bulb: light in all directions, fading out at 'range'.</summary>
    Point,
    /// <summary>A cone along the object's forward direction, 'spotAngle' wide, fading out at 'range'.</summary>
    Spot,
    /// <summary>Light that reaches every surface equally (fills shadows). Position and rotation don't matter.</summary>
    Ambient,
}

/// <summary>A light for 3D scenes. Directional and spot lights shine along the object's forward axis (local -Z).</summary>
[ComponentInfo("Light", Category = "3D",
    Description = "Lights 3D meshes. Directional (sun, can cast shadows), Point (bulb), Spot (cone) or Ambient (fill). Rotate the object to aim directional and spot lights (rotation x = -45 points 45° down).")]
public sealed class Light : Component
{
    [Property("Directional, Point, Spot or Ambient.")]
    public LightType LightType { get; set; } = LightType.Directional;

    [Property("Light color.")]
    public Color Color { get; set; } = Color.White;

    [Property("Brightness multiplier.", Min = 0)]
    public float Intensity { get; set; } = 1f;

    [Property("Distance at which point and spot lights fade to nothing.", Min = 0.01)]
    public float Range { get; set; } = 10f;

    [Property("Full cone angle of spot lights, in degrees.", Min = 1, Max = 179)]
    public float SpotAngle { get; set; } = 45f;

    [Property("Casts shadows (directional lights; the first one with shadows is used).")]
    public bool CastShadows { get; set; } = true;
}

/// <summary>One mesh draw for a 3D renderer: mesh, world matrix, sub-mesh and resolved material.</summary>
public readonly record struct MeshDraw(Mesh Mesh, SubMesh Part, Matrix4x4 World, SurfaceData Surface, bool CastShadows, GameObject Object)
{
    /// <summary>The box around the whole mesh, in the world.</summary>
    public BoundingBox Bounds { get; init; }
    /// <summary>How the skeleton stands, for a model that is animated.</summary>
    public ModelPose? Pose { get; init; }
    /// <summary>The points of the mesh as they stand now.</summary>
    public Vector3[] Points => Pose?.Corners().Points ?? Mesh.Positions;
}

/// <summary>Material values after combining the material, the model's own color and the renderer tint.</summary>
public readonly record struct SurfaceData(Color BaseColor, string? TextureId, Vector2 Tiling, float Metallic, float Roughness, Color Emissive, bool Unlit)
{
    /// <summary>The picture that came with the model. Used when there is no material.</summary>
    public ModelPicture? Picture { get; init; }
}

/// <summary>A light in world space. Colors are already multiplied by intensity.</summary>
public readonly record struct LightData(LightType Type, Vector3 Color, Vector3 Position, Vector3 Direction, float Range, float CosOuter, float CosInner, bool CastShadows);

/// <summary>
/// Collects what a 3D scene draws: meshes (with materials resolved) and lights. Shared by the OpenGL renderer, the
/// editor's software viewport and tests, so they all see the same scene.
/// </summary>
public sealed class RenderQueue3D
{
    public const int MaxLights = 8;

    public List<MeshDraw> Draws { get; } = new();
    public List<LightData> Lights { get; } = new();
    public Vector3 Ambient { get; private set; }
    public BoundingBox Bounds { get; private set; } = BoundingBox.Empty;
    /// <summary>True when the scene has no lights (a default sun and ambient light are added so meshes are visible).</summary>
    public bool UsedDefaultLights { get; private set; }

    public void Build(Scene scene, AssetDatabase? assets, MeshLibrary meshes, MaterialLibrary materials)
    {
        Draws.Clear();
        Lights.Clear();
        Bounds = BoundingBox.Empty;
        var ambient = Vector3.Zero;
        bool anyLight = false;
        var objects = scene.Objects;
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            if (!scene.IsActiveInHierarchy(o)) continue;
            var components = o.Components;
            for (int k = 0; k < components.Count; k++)
            {
                var c = components[k];
                if (c is MeshRenderer mr) { if (mr.Visible) AddMesh(scene, o, mr, assets, meshes, materials); }
                else if (c is Light l)
                {
                    anyLight = true;
                    var color = new Vector3(l.Color.R, l.Color.G, l.Color.B) * MathF.Max(0, l.Intensity);
                    if (l.LightType == LightType.Ambient) { ambient += color; continue; }
                    if (Lights.Count >= MaxLights) continue;
                    var world = scene.GetWorldMatrix(o);
                    var dir = Vector3.TransformNormal(-Vector3.UnitZ, world);
                    dir = dir.LengthSquared() > 1e-12f ? Vector3.Normalize(dir) : -Vector3.UnitY;
                    float half = Math.Clamp(l.SpotAngle, 1, 179) * 0.5f * MathF.PI / 180f;
                    Lights.Add(new LightData(l.LightType, color, world.Translation, dir, MathF.Max(0.01f, l.Range), MathF.Cos(half), MathF.Cos(half * 0.8f), l.CastShadows));
                }
            }
        }
        if (!anyLight)
        {
            UsedDefaultLights = true;
            Lights.Add(new LightData(LightType.Directional, new Vector3(1f, 0.97f, 0.92f), Vector3.Zero, Vector3.Normalize(new Vector3(-0.4f, -1f, -0.6f)), 1, 0, 0, true));
            ambient = new Vector3(0.25f, 0.27f, 0.32f);
        }
        else UsedDefaultLights = false;
        Ambient = ambient;
    }

    private void AddMesh(Scene scene, GameObject o, MeshRenderer mr, AssetDatabase? assets, MeshLibrary meshes, MaterialLibrary materials)
    {
        Mesh? mesh = null;
        if (!mr.Model.IsEmpty && assets is not null) mesh = meshes.Get(assets, mr.Model.Id);
        mesh ??= MeshPrimitives.Get(mr.Shape);
        var world = scene.GetWorldMatrix(o);
        if (mr.ModelTurn != 0 && float.IsFinite(mr.ModelTurn)) world = Matrix4x4.CreateRotationY(mr.ModelTurn * MathF.PI / 180) * world;
        var pose = mesh.Rig is null ? null : o.GetComponent<Animation.ModelAnimator>()?.PoseFor(mesh);
        var bounds = (pose?.Bounds ?? mesh.Bounds).Transform(world);
        Bounds = Bounds.Include(bounds);
        var mat = materials.Get(mr.Material.Id);
        foreach (var part in mesh.SubMeshes)
        {
            var own = part.MaterialIndex < mesh.Materials.Count ? mesh.Materials[part.MaterialIndex] : null;
            var baseColor = mat?.BaseColor ?? own?.BaseColor ?? Color.White;
            baseColor = new Color(baseColor.R * mr.Color.R, baseColor.G * mr.Color.G, baseColor.B * mr.Color.B, baseColor.A * mr.Color.A);
            var surface = new SurfaceData(baseColor, mat is { Texture.IsEmpty: false } ? mat.Texture.Id : null, mat?.Tiling ?? Vector2.One,
                mat?.Metallic ?? own?.Metallic ?? 0, mat?.Roughness ?? own?.Roughness ?? 0.6f, mat?.Emissive ?? Color.Black, mat?.Unlit ?? false) { Picture = mat is null ? own?.Picture : null };
            Draws.Add(new MeshDraw(mesh, part, world, surface, mr.CastShadows, o) { Bounds = bounds, Pose = pose });
        }
    }
}
