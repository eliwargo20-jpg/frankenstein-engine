using System.Numerics;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.UI;

namespace Tessera.Editor.UiDesigner;

/// <summary>Changes to where screen elements are. All of them work out the object's position from where the element is on the screen.</summary>
public static class UiEdits
{
    /// <summary>Smallest width and height that dragging makes.</summary>
    public const float Smallest = 0.1f;

    public static bool StretchesX(UiElement e) => e.Stretch is UiStretch.Width or UiStretch.Both;
    public static bool StretchesY(UiElement e) => e.Stretch is UiStretch.Height or UiStretch.Both;

    /// <summary>The screen, or the element this one is in.</summary>
    public static UiRect Container(UiLayout layout, UiPlaced placed) => placed.Parent?.Rect ?? layout.Screen;

    /// <summary>Where on itself and on its container an element is attached. In stretched directions that is always the middle.</summary>
    public static Vector2 AttachedAt(UiElement e, UiAnchor anchor)
    {
        var at = UiElement.AnchorPoint(anchor);
        return new Vector2(StretchesX(e) ? 0.5f : at.X, StretchesY(e) ? 0.5f : at.Y);
    }

    private static float Round(float f) => MathF.Round(f, 3);

    private static void MoveBy(UiElement e, Vector2 delta)
    {
        if (e.GameObject?.Transform is not { } t) return;
        t.Position = new Vector3(Round(t.Position.X + delta.X), Round(t.Position.Y + delta.Y), t.Position.Z);
    }

    /// <summary>Makes an element fill <paramref name="to"/> instead of <paramref name="from"/>, where it is now. Stretched directions stay as they are.</summary>
    public static void Place(UiElement e, UiRect from, UiRect to)
    {
        var at = AttachedAt(e, e.Anchor);
        var delta = to.At(at) - from.At(at);
        MoveBy(e, new Vector2(StretchesX(e) ? 0 : delta.X, StretchesY(e) ? 0 : delta.Y));
        e.Size = new Vector2(StretchesX(e) ? e.Size.X : Round(to.Size.X), StretchesY(e) ? e.Size.Y : Round(to.Size.Y));
    }

    /// <summary>Attaches an element to another corner, edge or the middle. It stays where it is on this screen.</summary>
    public static void SetAnchor(UiElement e, UiPlaced placed, UiRect container, UiAnchor anchor)
    {
        var (old, now) = (AttachedAt(e, e.Anchor), AttachedAt(e, anchor));
        e.Anchor = anchor;
        MoveBy(e, placed.Rect.At(now) - container.At(now) - (placed.Rect.At(old) - container.At(old)));
    }

    /// <summary>Changes the stretching. A direction that is no longer stretched keeps the size it has now; a new one starts at the edges.</summary>
    public static void SetStretch(UiElement e, UiPlaced placed, UiRect container, bool width, bool height)
    {
        bool hadWidth = StretchesX(e), hadHeight = StretchesY(e);
        var oldAt = AttachedAt(e, e.Anchor);
        var offset = placed.Rect.At(oldAt) - container.At(oldAt);
        e.Stretch = (width, height) switch { (true, true) => UiStretch.Both, (true, false) => UiStretch.Width, (false, true) => UiStretch.Height, _ => UiStretch.None };
        var at = AttachedAt(e, e.Anchor);
        var wanted = placed.Rect.At(at) - container.At(at);
        if (width && !hadWidth) wanted.X = 0;
        if (height && !hadHeight) wanted.Y = 0;
        MoveBy(e, wanted - offset);
        e.Size = new Vector2(hadWidth && !width ? Round(placed.Rect.Size.X) : e.Size.X, hadHeight && !height ? Round(placed.Rect.Size.Y) : e.Size.Y);
    }

    /// <summary>The corner, edge or middle of a container that a point is closest to: the container is cut in three by three parts.</summary>
    public static UiAnchor NearestAnchor(UiRect container, Vector2 at)
    {
        var f = (at - container.Min) / Vector2.Max(container.Size, new Vector2(0.001f));
        int column = f.X < 1 / 3f ? 0 : f.X > 2 / 3f ? 2 : 1, row = f.Y > 2 / 3f ? 0 : f.Y < 1 / 3f ? 2 : 1;
        return (UiAnchor)(row * 3 + column);
    }

    /// <summary>Creates a screen element as one undo step and selects it.</summary>
    /// <param name="at">Where its middle goes, or null for its usual place (inside another element: the middle).</param>
    public static GameObject Create(EditorSession session, Hierarchy.ObjectTemplate template, UiPlaced? parent, UiRect screen, Vector2? at)
    {
        return session.CreateObject(template.ObjectName, parent?.Element.GameObject?.Id, o =>
        {
            template.Configure?.Invoke(o, session);
            if (o.GetComponent<UiElement>() is not { } e || o.Transform is not { } t) return;
            var container = parent?.Rect ?? screen;
            if (at is { } p)
            {
                e.Anchor = NearestAnchor(container, p);
                var fraction = AttachedAt(e, e.Anchor);
                var offset = p + (fraction - new Vector2(0.5f)) * e.Size - container.At(fraction);
                t.Position = new Vector3(MathF.Round(offset.X * 20) / 20, MathF.Round(offset.Y * 20) / 20, 0);
            }
            else if (parent is not null) (e.Anchor, t.Position) = (UiAnchor.Center, Vector3.Zero);
            // Not exactly on top of another one that was added the same way.
            for (int i = 0; i < 20 && session.Scene.Objects.Any(x => x != o && x.ParentId == o.ParentId && x.GetComponent<UiElement>() is { } other
                && other.Anchor == e.Anchor && x.Transform?.Position == t.Position); i++) t.Position += new Vector3(0.3f, -0.3f, 0);
        });
    }
}
