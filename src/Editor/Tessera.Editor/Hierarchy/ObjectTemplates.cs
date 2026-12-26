using System.Numerics;
using Avalonia.Controls;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Tilemaps;

namespace Tessera.Editor.Hierarchy;

/// <summary>A ready-made object the Create menus can add: a label, the new object's name and its components.</summary>
/// <param name="Label">Menu text.</param>
/// <param name="ObjectName">Name given to the created object (made unique by the scene).</param>
/// <param name="Configure">Adds the components. Runs inside the undoable create step; null = empty object.</param>
/// <param name="SeparatorBefore">Draw a menu separator before this entry.</param>
public sealed record ObjectTemplate(string Label, string ObjectName, Action<GameObject, EditorSession>? Configure, bool SeparatorBefore = false)
{
    /// <summary>Name of the submenu it is in, or null.</summary>
    public string? Group { get; init; }
    /// <summary>What it is for, in a few words.</summary>
    public string? Tip { get; init; }

    /// <summary>Creates the object as one undo step and selects it.</summary>
    public GameObject Create(EditorSession session, string? parentId)
    {
        if (Group == ObjectTemplates.Group3D && session.Scene.Dimension != SceneDimension.ThreeD)
            Debugging.Log.Warn("editor", $"'{Label}' was added, but it can't be seen: this is a 2D scene. Turn on Advanced Mode and press \"3D\" above the scene.");
        return session.CreateObject(ObjectName, parentId, Configure is null ? null : o => Configure(o, session));
    }
}

/// <summary>
/// The object templates shared by the hierarchy "+" menu, the "Create Child" context menu and Edit ▸ Create. Every
/// template only uses built-in components with their default values (plus the sizes noted below), so what is created
/// here is exactly what an equivalent hand-written scene file would contain.
/// </summary>
public static class ObjectTemplates
{
    /// <summary>Fills a Create menu with all templates.</summary>
    public static void AddTo(ItemCollection menu, Action<ObjectTemplate> create)
    {
        MenuItem? group = null;
        foreach (var template in All)
        {
            if (template.SeparatorBefore) menu.Add(new Separator());
            var item = new MenuItem { Header = template.Label };
            if (template.Tip is not null) ToolTip.SetTip(item, template.Tip);
            item.Click += (_, _) => create(template);
            if (template.Group is null) { menu.Add(item); continue; }
            if (group?.Header as string != template.Group) menu.Add(group = new MenuItem { Header = template.Group });
            group!.Items.Add(item);
        }
    }

    public const string Group3D = "3D Object";

    /// <summary>A 3D shape with a collider of the same size.</summary>
    private static ObjectTemplate Shape(string label, string name, string tip, PrimitiveShape shape, string color, Vector3 scale, float height, string tag = "", float? mass = null) => new(label, name, (o, _) =>
    {
        o.Tag = tag;
        o.Transform!.Position = new(0, height, 0);
        o.Transform.Scale = scale;
        o.AddComponent(new MeshRenderer { Shape = shape, Color = Color.Parse(color) });
        if (mass is { } kg) o.AddComponent(new Rigidbody3D { Mass = kg, CanRotate = shape != PrimitiveShape.Capsule });
        if (shape == PrimitiveShape.Sphere) o.AddComponent(new SphereCollider3D { Bounciness = 0.4f });
        else if (shape == PrimitiveShape.Capsule) o.AddComponent(new CapsuleCollider3D { Friction = 0 }); // or it holds on to walls when it jumps
        else o.AddComponent(new BoxCollider3D());
    }) { Group = Group3D, Tip = tip };

    /// <summary>All templates in menu order.</summary>
    public static IReadOnlyList<ObjectTemplate> All { get; } =
    [
        new("Character", "Player", (o, _) =>
        {
            o.Tag = "Player";
            o.AddComponent(new SpriteRenderer { Color = Color.FromBytes(0x4F, 0xA3, 0xF7), Order = 1 });
            o.AddComponent(new Rigidbody2D { GravityScale = 0 }); // stays where the blocks put it
            o.AddComponent(new BoxCollider2D());
        }) { Tip = "Someone to play as. It doesn't fall or move by itself: tell it what to do with blocks" },
        new("Coin", "Coin", (o, _) =>
        {
            var size = new Vector2(0.5f);
            o.Tag = "Coin";
            o.AddComponent(new SpriteRenderer { Size = size, Color = Color.FromBytes(0xF2, 0xB8, 0x3C) });
            o.AddComponent(new BoxCollider2D { Size = size, IsTrigger = true });
        }) { Tip = "Something to collect. Characters pass through it, and its blocks can notice the touch" },
        new("Empty Object", "GameObject", null, SeparatorBefore: true),
        new("Sprite", "Sprite", (o, _) => o.AddComponent(new SpriteRenderer())),
        new("Text", "Text", (o, _) => o.AddComponent(new TextRenderer { Text = "Hello!" })),
        new("Score Text (on screen)", "Score Text", (o, _) =>
        {
            o.AddComponent(new TextRenderer { Text = "Score: {score}", Size = 0.6f, Anchor = TextAnchor.TopLeft });
            o.Transform!.Position = new Vector3(0.3f, -0.2f, 0); // a small margin from the corner
        }),
        new("Camera", "Camera", (o, _) => o.AddComponent(new Camera { Primary = false })),
        new("Physics Box", "Physics Box", (o, _) =>
        {
            o.AddComponent(new SpriteRenderer { Color = Color.FromBytes(0xE8, 0xA2, 0x4A) });
            o.AddComponent(new BoxCollider2D());
            o.AddComponent(new Rigidbody2D());
        }, SeparatorBefore: true),
        new("Static Platform", "Platform", (o, _) =>
        {
            var size = new Vector2(4, 0.5f);
            o.AddComponent(new SpriteRenderer { Size = size, Color = Color.FromBytes(0x6C, 0x7A, 0x89) });
            o.AddComponent(new BoxCollider2D { Size = size });
        }),
        new("Tilemap", "Tilemap", (o, s) =>
        {
            var map = new Tilemap();
            // Reuse the tileset of an existing Tilemap; otherwise only pick a sliced texture that looks like a tileset (in a
            // "tile" folder or named "tile..."). Never guess a character or animation sheet: leave it empty (solid squares)
            // and let the user choose in the inspector.
            var existing = s.Scene.Objects.Select(x => x.GetComponent<Tilemap>()).FirstOrDefault(t => t is not null && !t.Tileset.IsEmpty);
            if (existing is not null) map.Tileset = existing.Tileset;
            else
            {
                var sheet = s.Project.Assets.Assets
                    .Where(a => a.Type == AssetType.Texture && a.Meta.IsSpriteSheet && a.RelativePath.Contains("tile", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (sheet is not null) map.Tileset = new AssetRef(sheet.Id);
            }
            map.Resize(16, 9); // an empty 16 x 9 grid to paint into; it grows as you paint past the right/bottom edge
            o.AddComponent(map);
        }, SeparatorBefore: true),
        new("Particle Effect", "Effect", (o, s) => o.AddComponent(new ParticleSystem2D
        {
            // The first effect of the project, so there is something to see; the Inspector makes new ones.
            Effect = s.Project.Assets.Assets.Where(a => a.Type == AssetType.ParticleEffect).OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault() is { } e ? new AssetRef(e.Id) : AssetRef.None,
        })),
        new("Player (Platformer)", "Player", (o, _) =>
        {
            o.Tag = "Player";
            o.AddComponent(new SpriteRenderer { Color = Color.FromBytes(0x4F, 0xA3, 0xF7) });
            o.AddComponent(new Rigidbody2D());
            o.AddComponent(new BoxCollider2D());
            o.AddComponent(new PlatformerController2D());
        }, SeparatorBefore: true),
        Shape("Floor", "Floor", "Ground to stand on. Its top is at height 0", PrimitiveShape.Cube, "#6C7A89", new(20, 1, 20), -0.5f, "Ground"),
        Shape("Box", "Box", "A solid box that stays where it is. Make walls, steps and platforms with it", PrimitiveShape.Cube, "#A9B4C0", Vector3.One, 0.5f, "Ground"),
        Shape("Falling Box", "Falling Box", "A box that falls and can be pushed", PrimitiveShape.Cube, "#E8A24A", Vector3.One, 3, mass: 1),
        Shape("Ball", "Ball", "A ball that falls, bounces and can be pushed", PrimitiveShape.Sphere, "#F2B83C", Vector3.One, 3, "Ball", 1),
        Shape("3D Character", "Player", "Someone to play as. It falls, but doesn't move by itself: use blocks such as \"walk toward\"", PrimitiveShape.Capsule, "#4FA3F7", Vector3.One, 1, "Player", 1),
        new("3D Coin", "Coin", (o, _) =>
        {
            o.Tag = "Coin";
            o.Transform!.Position = new(0, 0.6f, 0);
            o.Transform.Scale = new(0.6f, 0.6f, 0.15f);
            o.AddComponent(new MeshRenderer { Shape = PrimitiveShape.Sphere, Color = Color.Parse("#F2B83C") });
            o.AddComponent(new SphereCollider3D { Radius = 0.7f, IsTrigger = true });
        }) { Group = Group3D, Tip = "Something to collect. Characters pass through it, and its blocks can notice the touch" },
        new("Sun", "Sun", (o, _) =>
        {
            o.Transform!.Position = new(0, 10, 0);
            o.Transform.Rotation = new(-55, -35, 0);
            o.AddComponent(new Light());
        }) { Group = Group3D, Tip = "Light from far away, with shadows. Rotate it to change where the shadows fall" },
        new("Sky Light", "Sky Light", (o, _) => o.AddComponent(new Light { LightType = LightType.Ambient, Intensity = 0.4f, CastShadows = false })) { Group = Group3D, Tip = "A little light everywhere, so that shadows are not black" },
        new("Lamp", "Lamp", (o, _) =>
        {
            o.Transform!.Position = new(0, 3, 0);
            o.AddComponent(new Light { LightType = LightType.Point, Color = Color.Parse("#FFE2A8"), CastShadows = false });
        }) { Group = Group3D, Tip = "Light in all directions that gets weaker with distance" },
        new("3D Camera", "Camera", (o, _) =>
        {
            o.Transform!.Position = new(0, 5, 10);
            o.Transform.Rotation = new(-25, 0, 0);
            o.AddComponent(new Camera { Projection = CameraProjection.Perspective, Primary = false });
        }) { Group = Group3D, Tip = "Another camera. The block \"look through camera\" switches to it" },
        .. UiDesigner.UiTemplates.All,
    ];
}
