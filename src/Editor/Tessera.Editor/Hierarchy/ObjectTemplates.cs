using System.Numerics;
using Avalonia.Controls;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Rendering2D;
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
    public GameObject Create(EditorSession session, string? parentId) =>
        session.CreateObject(ObjectName, parentId, Configure is null ? null : o => Configure(o, session));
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
        .. UiDesigner.UiTemplates.All,
    ];
}
