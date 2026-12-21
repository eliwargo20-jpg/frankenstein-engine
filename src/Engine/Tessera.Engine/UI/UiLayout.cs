using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.UI;

/// <summary>Where one element is on the screen.</summary>
public sealed class UiPlaced
{
    internal UiPlaced(UiElement element, UiPlaced? parent) => (Element, Parent) = (element, parent);
    public UiElement Element { get; }
    /// <summary>The element it is in, or null when it is directly on the screen.</summary>
    public UiPlaced? Parent { get; }
    public UiRect Rect { get; internal set; }
    /// <summary>False when it, or something it is in, is hidden.</summary>
    public bool Visible { get; internal set; }
    /// <summary>False when it, or something it is in, is switched off.</summary>
    public bool Enabled { get; internal set; }
    /// <summary>Drawing layer: that of the outermost element.</summary>
    public int Layer { get; internal set; }
    /// <summary>Drawing order within the layer.</summary>
    public int Order { get; internal set; }
}

/// <summary>Where all elements of a scene are on a screen of a certain shape. The game, its mouse handling and the editor all use this.</summary>
public sealed class UiLayout
{
    private const int MaxDepth = 200;
    private readonly Dictionary<UiElement, UiPlaced> _byElement = new(ReferenceEqualityComparer.Instance);
    private readonly List<UiPlaced> _all = [];

    private UiLayout(UiRect screen) => Screen = screen;

    /// <summary>The whole screen.</summary>
    public UiRect Screen { get; }
    /// <summary>All elements of active objects, from the back to the front.</summary>
    public IReadOnlyList<UiPlaced> All => _all;
    public UiPlaced? Find(UiElement? element) => element is null ? null : _byElement.GetValueOrDefault(element);
    public UiPlaced? Find(GameObject? obj) => Find(obj?.GetComponent<UiElement>());

    /// <summary>Places every element of the scene.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="aspect">Width / height of the screen.</param>
    public static UiLayout Compute(Scene scene, float aspect)
    {
        var half = new Vector2(RenderQueue2D.ScreenHeight / 2 * aspect, RenderQueue2D.ScreenHeight / 2);
        var layout = new UiLayout(new UiRect(-half, half));
        List<GameObject>? found = null;
        foreach (var o in scene.Objects)
            if (o.GetComponent<UiElement>() is not null && scene.IsActiveInHierarchy(o)) (found ??= []).Add(o);
        if (found is null) return layout;

        // An object without an element (a folder) only shifts what is in it.
        var roots = new List<(GameObject, Vector2)>();
        var children = new Dictionary<GameObject, List<(GameObject, Vector2)>>(ReferenceEqualityComparer.Instance);
        foreach (var o in found)
        {
            var offset = Position(o);
            var parent = scene.Find(o.ParentId);
            for (int guard = 0; parent is not null && parent.GetComponent<UiElement>() is null && guard < MaxDepth; guard++)
            {
                offset += Position(parent);
                parent = scene.Find(parent.ParentId);
            }
            var list = roots;
            if (parent?.GetComponent<UiElement>() is not null && !children.TryGetValue(parent, out list!)) children[parent] = list = [];
            list.Add((o, offset));
        }
        layout.Place(roots, null, children, 0);
        return layout;
    }

    private static Vector2 Position(GameObject o) =>
        o.Transform is { } t && float.IsFinite(t.Position.X) && float.IsFinite(t.Position.Y) ? new Vector2(t.Position.X, t.Position.Y) : Vector2.Zero;

    private void Place(List<(GameObject Object, Vector2 Offset)> list, UiPlaced? parent, Dictionary<GameObject, List<(GameObject, Vector2)>> children, int depth)
    {
        if (depth > MaxDepth) return;
        foreach (var (o, offset) in list.OrderBy(i => i.Object.GetComponent<UiElement>()!.Layer)) // keeps the hierarchy order of equal layers
        {
            var e = o.GetComponent<UiElement>()!;
            var placed = new UiPlaced(e, parent)
            {
                Rect = RectOf(e, offset, parent?.Rect ?? Screen),
                Visible = e.Visible && parent?.Visible != false,
                Enabled = e.Enabled && parent?.Enabled != false,
                Layer = parent?.Layer ?? e.Layer,
                Order = _all.Count,
            };
            _all.Add(placed);
            _byElement[e] = placed;
            if (children.TryGetValue(o, out var inside)) Place(inside, placed, children, depth + 1);
        }
    }

    private static UiRect RectOf(UiElement e, Vector2 offset, UiRect container)
    {
        var anchor = UiElement.AnchorPoint(e.Anchor);
        var size = new Vector2(Length(e.Size.X), Length(e.Size.Y));
        float margin = Length(e.Margin);
        if (e.Stretch is UiStretch.Width or UiStretch.Both) (size.X, anchor.X) = (MathF.Max(0, container.Size.X - 2 * margin), 0.5f);
        if (e.Stretch is UiStretch.Height or UiStretch.Both) (size.Y, anchor.Y) = (MathF.Max(0, container.Size.Y - 2 * margin), 0.5f);
        var min = container.At(anchor) + offset - anchor * size;
        return new UiRect(min, min + size);
    }

    private static float Length(float f) => float.IsFinite(f) && f > 0 ? f : 0;
}
