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

    [Property("Names of the model's parts that are not drawn, with commas between them, such as \"Shield, Helmet\".")]
    public string HiddenParts { get; set; } = "";

    [Property("Material id (Materials/*.material.json). Empty = the model's own colors, or white.", AssetType = AssetType.Material)]
    public AssetRef Material { get; set; }

    [Property("Tint multiplied with the material color.")]
    public Color Color { get; set; } = Color.White;

    [Property("Off = it can't be seen and has no shadow. Physics still works.")]
    public bool Visible { get; set; } = true;

    [Property("Casts shadows from shadow-casting lights.")]
    public bool CastShadows { get; set; } = true;

    internal Matrix4x4 TurnMatrix => float.IsFinite(ModelTurn) ? Matrix4x4.CreateRotationY(ModelTurn * MathF.PI / 180) : Matrix4x4.Identity;

    private string? _hiddenFrom;
    private string[] _hidden = [];
    private (string? Id, Mesh? Mesh) _shown;

    private string[] Hidden
    {
        get
        {
            if (!ReferenceEquals(_hiddenFrom, HiddenParts))
            {
                _hiddenFrom = HiddenParts;
                _hidden = (HiddenParts ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            return _hidden;
        }
    }

    /// <summary>The names in <see cref="HiddenParts"/>.</summary>
    public IReadOnlyList<string> HiddenNames => Hidden;

    /// <summary>True when this part of the model is not drawn.</summary>
    public bool IsPartHidden(string? part)
    {
        if (string.IsNullOrEmpty(HiddenParts) || part is null) return false;
        foreach (var name in Hidden) if (string.Equals(name, part, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Hides a part of the model, or shows it again.</summary>
    public void ShowPart(string part, bool show)
    {
        part = part.Trim();
        if (part.Length == 0 || IsPartHidden(part) != show) return;
        HiddenParts = string.Join(", ", show ? Hidden.Where(n => !string.Equals(n, part, StringComparison.OrdinalIgnoreCase)) : Hidden.Append(part));
    }

    /// <summary>Reads the model again when its file has changed.</summary>
    public Mesh? Refresh(AssetDatabase assets, MeshLibrary meshes)
    {
        if (Model.IsEmpty) return null;
        _shown = (Model.Id, meshes.Get(assets, Model.Id));
        return _shown.Mesh;
    }

    private (Mesh? Mesh, float Turn, string? Hidden, Physics3D.ModelSurface? Made) _surface;

    /// <summary>The triangles to collide with. Null when the model isn't there or, in the editor, hasn't been drawn yet.</summary>
    internal Physics3D.ModelSurface? Surface
    {
        get
        {
            var mesh = Model.IsEmpty ? MeshPrimitives.Get(Shape) : Shown;
            if (mesh is null) return null;
            if (_surface.Mesh != mesh || _surface.Turn != ModelTurn || _surface.Hidden != HiddenParts)
                _surface = (mesh, ModelTurn, HiddenParts, Physics3D.ModelSurface.From(mesh, this));
            return _surface.Made;
        }
    }

    /// <summary>The model as it was last drawn or needed. Null when there is none, or in the editor before the scene was drawn.</summary>
    internal Mesh? Shown => Model.IsEmpty ? null : _shown.Mesh is { } mesh && _shown.Id == Model.Id ? mesh : Game is { Assets: { } assets } game ? Refresh(assets, MeshLibrary.For(game)) : null;
}

/// <summary>Files from different programs use different units, so some models are a hundred times too big or too small.</summary>
public static class ModelSize
{
    /// <summary>A scale for a new object with this model: 1, or a power of ten that brings it to the size of things in a scene.</summary>
    public static float ScaleFor(Mesh mesh)
    {
        var size = mesh.Bounds.Size;
        double largest = Math.Max(size.X, Math.Max(size.Y, size.Z)), scale = 1;
        if (!double.IsFinite(largest) || largest <= 0) return 1;
        // A level of 40 units is fine as it is. A fox of 155 units is not.
        if (largest > 50) while (largest * scale > 5) scale /= 10;
        else if (largest < 0.05) while (largest * scale < 0.5 && scale < 1e6) scale *= 10;
        return (float)scale;
    }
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
    /// <summary>Only its shadow is drawn: the player in a first-person game.</summary>
    public bool ShadowOnly { get; init; }
    /// <summary>Things behind it can be seen through it.</summary>
    public bool SeeThrough => Surface.BaseColor.A < 0.999f;
    /// <summary>False for something that is faded out completely, and for one that only has a shadow.</summary>
    public bool InPicture => !ShadowOnly && Surface.BaseColor.A > 0.002f;
    /// <summary>Clear glass has no shadow.</summary>
    public bool HasShadow => CastShadows && Surface.BaseColor.A >= 0.5f;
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

    /// <param name="camera">The camera of the game, if the picture is for it: what it looks out of is not drawn.</param>
    public void Build(Scene scene, AssetDatabase? assets, MeshLibrary meshes, MaterialLibrary materials, Camera? camera = null)
    {
        _inside = camera?.Inside;
        _camera = camera?.GameObject;
        Draws.Clear();
        Lights.Clear();
        Bounds = BoundingBox.Empty;
        var ambient = Vector3.Zero;
        bool anyLight = false;
        var objects = scene.Objects;
        // Where something attached to a model is depends on that model, which may come later in the list.
        if (assets is not null)
            for (int i = 0; i < objects.Count; i++)
                if (objects[i].Anchor is not null) scene.Find(objects[i].ParentId)?.GetComponent<MeshRenderer>()?.Refresh(assets, meshes);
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
        if (!mr.Model.IsEmpty && assets is not null) mesh = mr.Refresh(assets, meshes);
        mesh ??= MeshPrimitives.Get(mr.Shape);
        var world = scene.GetWorldMatrix(o);
        if (mr.ModelTurn != 0 && float.IsFinite(mr.ModelTurn)) world = mr.TurnMatrix * world;
        var pose = mesh.Rig is null ? null : o.GetComponent<Animation.ModelAnimator>()?.PoseFor(mesh);
        var bounds = (pose?.Bounds ?? mesh.Bounds).Transform(world);
        Bounds = Bounds.Include(bounds);
        var mat = materials.Get(mr.Material.Id);
        bool shadowOnly = _inside is not null && IsPartOfPlayer(scene, o);
        foreach (var part in mesh.SubMeshes)
        {
            if (mr.IsPartHidden(part.Part)) continue;
            var own = part.MaterialIndex < mesh.Materials.Count ? mesh.Materials[part.MaterialIndex] : null;
            var baseColor = mat?.BaseColor ?? own?.BaseColor ?? Color.White;
            baseColor = new Color(baseColor.R * mr.Color.R, baseColor.G * mr.Color.G, baseColor.B * mr.Color.B, baseColor.A * mr.Color.A);
            var surface = new SurfaceData(baseColor, mat is { Texture.IsEmpty: false } ? mat.Texture.Id : null, mat?.Tiling ?? Vector2.One,
                mat?.Metallic ?? own?.Metallic ?? 0, mat?.Roughness ?? own?.Roughness ?? 0.6f, mat?.Emissive ?? Color.Black, mat?.Unlit ?? false) { Picture = mat is null ? own?.Picture : null };
            Draws.Add(new MeshDraw(mesh, part, world, surface, mr.CastShadows, o) { Bounds = bounds, Pose = pose, ShadowOnly = shadowOnly });
        }
    }

    private GameObject? _inside, _camera;

    /// <summary>The player, and what it wears or has inside. What the camera carries, such as a weapon in the picture, is drawn.</summary>
    private bool IsPartOfPlayer(Scene scene, GameObject o)
    {
        for (GameObject? at = o; at is not null && at != _camera; at = scene.Find(at.ParentId))
            if (at == _inside) return true;
        return false;
    }

    /// <summary>
    /// The see-through parts, in the order to draw them after everything else: from far to near. The parts of one object stay together,
    /// because they are drawn in two rounds: first only how far away they are, then the picture. So one never sees the inside of a faded robot.
    /// </summary>
    public IEnumerable<IReadOnlyList<MeshDraw>> SeeThrough(Vector3 eye) => SeeThroughPlaces(eye).Select(g => g.Select(i => Draws[i]).ToList());

    /// <summary>Like <see cref="SeeThrough"/>, with the places in <see cref="Draws"/>.</summary>
    public IEnumerable<IReadOnlyList<int>> SeeThroughPlaces(Vector3 eye) => Enumerable.Range(0, Draws.Count).Where(i => Draws[i] is { SeeThrough: true, InPicture: true })
        .GroupBy(i => Draws[i].Object).Select(g => g.ToList()).OrderByDescending(g => Vector3.DistanceSquared(Draws[g[0]].Bounds.Center, eye));
}
