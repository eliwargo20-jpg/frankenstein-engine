using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Editor.SceneEditor;

/// <summary>What dragging the handles in the scene view does.</summary>
public enum SceneTool { Move, Rotate, Scale }

/// <summary>
/// One drag with the move, rotate or scale handles, for one or more objects and for 2D and 3D alike. Every step is worked out
/// from where the objects were when the drag started, so nothing drifts. Directions and the <see cref="Pivot"/> are in the space the
/// view shows (world units); the results are written as the objects' own local transforms.
/// </summary>
public sealed class TransformDrag
{
    /// <summary>Holding Ctrl: quarter units, 15 degrees, tenths of the size.</summary>
    public const float MoveSnap = 0.25f, RotateSnap = 15, ScaleSnap = 0.1f;
    private const float SmallestFactor = 0.01f, Degrees = 180 / MathF.PI;

    private sealed class Item
    {
        public required GameObject Object;
        public required Transform Transform;
        public required Vector3 Position, Rotation, Scale;
        /// <summary>The object's place in the view when the drag started.</summary>
        public required Vector3 Shown;
        /// <summary>From the parent's space to the view, and back.</summary>
        public required Matrix4x4 ToView, ToLocal;
        /// <summary>Last angles written: the next ones are chosen close to them, so they don't jump.</summary>
        public Vector3 LastRotation;
    }

    private readonly List<Item> _items = [];

    /// <param name="objects">The objects to change. Children of other given objects must not be among them.</param>
    /// <param name="placement">An extra step from the world to the view (text fixed to the screen).</param>
    public TransformDrag(Scene scene, IEnumerable<GameObject> objects, Func<GameObject, Matrix4x4>? placement = null)
    {
        foreach (var o in objects)
        {
            if (o.Transform is not { } t) continue;
            var toView = (scene.Find(o.ParentId) is { } parent ? scene.GetWorldMatrix(parent) : Matrix4x4.Identity) * (placement?.Invoke(o) ?? Matrix4x4.Identity);
            // A parent scaled to nothing has no way back; then the object moves in its own units.
            if (!Matrix4x4.Invert(toView, out var toLocal)) toView = toLocal = Matrix4x4.Identity;
            _items.Add(new Item
            {
                Object = o, Transform = t, Position = t.Position, Rotation = t.Rotation, Scale = t.Scale, LastRotation = t.Rotation,
                Shown = Vector3.Transform(t.Position, toView), ToView = toView, ToLocal = toLocal,
            });
        }
        Pivot = Middle(_items.Select(i => i.Shown));
    }

    /// <summary>The point that rotating and scaling leave where it is.</summary>
    public Vector3 Pivot { get; }
    public int Count => _items.Count;

    /// <summary>False when the objects are no longer in the scene (undo replaces all objects).</summary>
    public bool IsValid(Scene scene) => _items.Count > 0 && _items.All(i => i.Object.Scene == scene);

    /// <summary>"Player" or "3 objects", for the undo history.</summary>
    public string Title => _items.Count == 1 ? _items[0].Object.Name : $"{_items.Count} objects";

    /// <summary>The middle of the area the points cover.</summary>
    public static Vector3 Middle(IEnumerable<Vector3> points)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
        return min.X <= max.X ? (min + max) / 2 : Vector3.Zero;
    }

    /// <summary>The directions of an object's own X, Y and Z axes in the view.</summary>
    public static Vector3[] Axes(Matrix4x4 shown) => Rows(shown) is var (x, y, z) ? [x, y, z] : [];

    /// <param name="snap">Puts the first object on the grid; the others keep their distance to it.</param>
    public void Move(Vector3 delta, bool snap)
    {
        if (snap && _items.Count > 0)
        {
            var first = _items[0];
            var local = Vector3.TransformNormal(delta, first.ToLocal);
            float Grid(float start, float d) => MathF.Abs(d) < 1e-5f ? 0 : MathF.Round((start + d) / MoveSnap) * MoveSnap - start;
            delta = Vector3.TransformNormal(new Vector3(Grid(first.Position.X, local.X), Grid(first.Position.Y, local.Y), Grid(first.Position.Z, local.Z)), first.ToView);
        }
        foreach (var i in _items) Place(i, delta);
    }

    /// <summary>Turns the objects around the pivot. Positive angles are counter-clockwise when looking against <paramref name="axis"/>.</summary>
    public void Rotate(Vector3 axis, float degrees, bool snap)
    {
        if (snap)
        {
            // A single object turned in 2D lands on whole steps itself; otherwise the turn is a whole number of steps.
            float start = _items.Count == 1 && axis == Vector3.UnitZ && _items[0].Rotation is { X: 0, Y: 0 } r ? r.Z : 0;
            degrees = MathF.Round((start + degrees) / RotateSnap) * RotateSnap - start;
        }
        var turn = Matrix4x4.CreateFromAxisAngle(axis, degrees / Degrees);
        foreach (var i in _items)
        {
            var parent = Rotation(i.ToView);
            if (!Matrix4x4.Invert(parent, out var back)) parent = back = Matrix4x4.Identity;
            var own = new Transform { Rotation = i.Rotation }.LocalMatrix;
            i.LastRotation = degrees == 0 ? i.Rotation : Round(Angles(own * parent * turn * back, i.LastRotation), 2);
            i.Transform.Rotation = i.LastRotation;
            Place(i, Vector3.TransformNormal(i.Shown - Pivot, turn) - (i.Shown - Pivot));
        }
    }

    /// <summary>
    /// Resizes the objects. <paramref name="axis"/> is 0, 1 or 2 for one of the object's own axes, or -1 for all of them
    /// (<paramref name="flat"/> leaves Z alone, for 2D). Several objects also move away from or towards the pivot, so use -1 for them.
    /// </summary>
    public void Scale(float factor, int axis, bool flat, bool snap)
    {
        if (_items.Count == 0) return;
        factor = MathF.Max(factor, SmallestFactor);
        if (snap)
        {
            var s = _items[0].Scale;
            float size = _items.Count > 1 ? 1 : MathF.Abs(axis switch { 1 => s.Y, 2 => s.Z, _ => s.X });
            if (size > 1e-4f) factor = MathF.Max(MathF.Round(size * factor / ScaleSnap), 1) * ScaleSnap / size;
        }
        var f = axis switch { 0 => new Vector3(factor, 1, 1), 1 => new Vector3(1, factor, 1), 2 => new Vector3(1, 1, factor), _ => new Vector3(factor, factor, flat ? 1 : factor) };
        foreach (var i in _items)
        {
            i.Transform.Scale = factor == 1 ? i.Scale : Round(i.Scale * f, 3);
            Place(i, _items.Count > 1 ? (i.Shown - Pivot) * (f - Vector3.One) : Vector3.Zero);
        }
    }

    private static void Place(Item i, Vector3 delta) =>
        i.Transform.Position = delta == Vector3.Zero ? i.Position : Round(i.Position + Vector3.TransformNormal(delta, i.ToLocal), 4);

    private static Vector3 Round(Vector3 v, int digits) =>
        new((float)Math.Round(v.X, digits), (float)Math.Round(v.Y, digits), (float)Math.Round(v.Z, digits));

    private static (Vector3 X, Vector3 Y, Vector3 Z) Rows(Matrix4x4 m)
    {
        static Vector3 Unit(Vector3 v, Vector3 otherwise) => v.Length() is > 1e-6f and < float.PositiveInfinity ? Vector3.Normalize(v) : otherwise;
        return (Unit(new(m.M11, m.M12, m.M13), Vector3.UnitX), Unit(new(m.M21, m.M22, m.M23), Vector3.UnitY), Unit(new(m.M31, m.M32, m.M33), Vector3.UnitZ));
    }

    /// <summary>A matrix without its position and size. Mirroring is kept.</summary>
    private static Matrix4x4 Rotation(Matrix4x4 m)
    {
        var (x, y, z) = Rows(m);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    /// <summary>The angles of <see cref="Transform.Rotation"/> for a rotation matrix. Of the ways to write it, the one closest to <paramref name="near"/>.</summary>
    public static Vector3 Angles(Matrix4x4 m, Vector3 near)
    {
        var (rx, ry, rz) = Rows(m);
        Vector3 a;
        if (MathF.Abs(rx.Z) > 0.99999f) // looking straight up or down: X and Z turn the same way, so Z stays 0
            a = new Vector3(MathF.Atan2(ry.X * -MathF.Sign(rx.Z), ry.Y), -MathF.Sign(rx.Z) * MathF.PI / 2, 0) * Degrees;
        else
            a = new Vector3(MathF.Atan2(ry.Z, rz.Z), MathF.Asin(Math.Clamp(-rx.Z, -1, 1)), MathF.Atan2(rx.Y, rx.X)) * Degrees;
        var b = new Vector3(a.X + 180, 180 - a.Y, a.Z + 180);
        a = new Vector3(Wrap(a.X), Wrap(a.Y), Wrap(a.Z));
        b = new Vector3(Wrap(b.X), Wrap(b.Y), Wrap(b.Z));
        float Distance(Vector3 v) => MathF.Abs(Wrap(v.X - near.X)) + MathF.Abs(Wrap(v.Y - near.Y)) + MathF.Abs(Wrap(v.Z - near.Z));
        return Distance(a) <= Distance(b) + 0.01f ? a : b;
    }

    /// <summary>An angle between -180 (not included) and 180.</summary>
    public static float Wrap(float degrees)
    {
        degrees = MathF.IEEERemainder(degrees, 360);
        return degrees <= -179.999f ? degrees + 360 : degrees + 0f;
    }
}
