using System.Numerics;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Rendering3D;

/// <summary>
/// Holds this object on a body part of its parent's 3D model, such as a sword in a hand or a hat on a head. It moves with the animations.
/// The object's own position, rotation and scale are then relative to that body part. The size of the body part itself is left out, because
/// many programs save skeletons with a size of 0.01 or 100.
/// </summary>
[ComponentInfo("AttachToModel", Category = "3D",
    Description = "Holds this object on a body part of its parent's animated 3D model, such as a sword in a hand. Position and rotation are then relative to that body part.")]
public sealed class AttachToModel : Component, IParentAnchor
{
    private ModelRig? _rig;
    private string? _name;
    private int _node = -1;

    [Property("Name of the body part of the parent's model, such as \"Right Hand\".")]
    public string BodyPart { get; set; } = "";

    /// <inheritdoc />
    public Matrix4x4 PlaceOn(GameObject parent)
    {
        if (parent.GetComponent<MeshRenderer>() is not { } renderer || renderer.Shown is not { Rig: { } rig } mesh) return Matrix4x4.Identity;
        if (!ReferenceEquals(rig, _rig) || !ReferenceEquals(_name, BodyPart)) (_rig, _name, _node) = (rig, BodyPart, rig.FindPart(BodyPart));
        if (_node < 0) return Matrix4x4.Identity;
        var place = parent.GetComponent<ModelAnimator>()?.PoseFor(mesh) is { } pose ? pose.PlaceOf(_node) : rig.Rest[_node];
        return WithoutSize(place) * renderer.TurnMatrix;
    }

    private static Matrix4x4 WithoutSize(in Matrix4x4 m)
    {
        Vector3 x = new(m.M11, m.M12, m.M13), y = new(m.M21, m.M22, m.M23), at = m.Translation;
        if (!float.IsFinite(at.X + at.Y + at.Z)) return Matrix4x4.Identity;
        x = Vector3.Normalize(x);
        y = Vector3.Normalize(y - x * Vector3.Dot(x, y));
        var z = Vector3.Cross(x, y);
        if (!float.IsFinite(z.X + z.Y + z.Z)) return Matrix4x4.CreateTranslation(at); // shrunk to nothing
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, at.X, at.Y, at.Z, 1);
    }

    /// <summary>Puts an object on a body part of another one. It keeps the size it has, and its middle goes to the middle of the body part.</summary>
    public static AttachToModel Attach(Scene scene, GameObject o, GameObject holder, string bodyPart)
    {
        var world = scene.GetWorldMatrix(o);
        if (o.ParentId != holder.Id) scene.SetParent(o.Id, holder.Id);
        var link = o.GetComponent<AttachToModel>() ?? o.AddComponent(new AttachToModel());
        link.BodyPart = bodyPart;
        if (o.Transform is not { } t) return link;
        (t.Position, t.Rotation) = (Vector3.Zero, Vector3.Zero);
        var (now, has) = (Size(scene.GetParentMatrix(o)), Size(world));
        // The mark of a mirrored size can't be read from the matrix, so it is kept.
        t.Scale = new Vector3(Fit(has.X, now.X, t.Scale.X), Fit(has.Y, now.Y, t.Scale.Y), Fit(has.Z, now.Z, t.Scale.Z));
        return link;
    }

    /// <summary>Lets go of an object. It stays where it is, and nothing carries it any more.</summary>
    public static void Release(Scene scene, GameObject o)
    {
        if (o.GetComponent<AttachToModel>() is not { } link) return;
        var world = scene.GetWorldMatrix(o);
        o.RemoveComponent(link);
        scene.SetParent(o.Id, null);
        if (o.Transform is not { } t) return;
        var size = Size(world);
        t.Position = world.Translation;
        t.Rotation = Space3D.ToDegrees(Quaternion.CreateFromRotationMatrix(WithoutSize(world)));
        t.Scale = new Vector3(Fit(size.X, 1, t.Scale.X), Fit(size.Y, 1, t.Scale.Y), Fit(size.Z, 1, t.Scale.Z));
    }

    private static Vector3 Size(in Matrix4x4 m) => new(new Vector3(m.M11, m.M12, m.M13).Length(), new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length());
    private static float Fit(float wanted, float parent, float old) => parent > 1e-6f && float.IsFinite(wanted / parent) ? MathF.CopySign(wanted / parent, old) : old;

    /// <summary>Warns about objects that hang on nothing, and about hidden parts a model doesn't have.</summary>
    public static void ValidateScene(Scene scene, IssueList issues, AssetDatabase assets)
    {
        Mesh? ModelOf(GameObject? o) => o?.GetComponent<MeshRenderer>() is { Model.IsEmpty: false } r ? MeshLibrary.Shared(assets).Get(assets, r.Model.Id) : null;
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
            {
                var path = Serialization.JsonPaths.Component(scene, i, j);
                if (o.Components[j] is AttachToModel link)
                {
                    if (ModelOf(scene.Find(o.ParentId))?.Rig is not { } rig)
                        issues.Warning(Model3DIssueCodes.NothingToAttachTo, $"'{o.Name}' is attached to a body part, but its parent has no animated 3D model.", path,
                            "Put it inside an object whose MeshRenderer shows a .glb or .gltf model with animations, or remove the AttachToModel.");
                    else if (rig.FindPart(link.BodyPart) < 0)
                        issues.Warning(Model3DIssueCodes.NothingToAttachTo, link.BodyPart.Length == 0 ? $"'{o.Name}' has an AttachToModel without a body part." : $"The model that '{o.Name}' is attached to has no body part '{link.BodyPart}'.",
                            path + ".bodyPart", $"Use one of: {string.Join(", ", rig.BodyParts.Take(40))}.");
                }
                else if (o.Components[j] is MeshRenderer { HiddenNames.Count: > 0 } renderer && ModelOf(o) is { } mesh)
                    foreach (var name in renderer.HiddenNames.Where(n => !mesh.PartNames.Contains(n, StringComparer.OrdinalIgnoreCase)))
                        issues.Warning(Model3DIssueCodes.UnknownPart, $"The model of '{o.Name}' has no part '{name}' to hide.", path + ".hiddenParts",
                            mesh.PartNames.Count == 0 ? "Parts can only be hidden in .glb and .gltf models." : $"Its parts are: {string.Join(", ", mesh.PartNames.Take(40))}.");
            }
        }
    }
}
