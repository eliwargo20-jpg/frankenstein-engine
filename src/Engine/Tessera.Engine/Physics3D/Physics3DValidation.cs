using Tessera.EntityComponentSystem;
using Tessera.Rendering3D;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Physics3D;

/// <summary>Checks of scenes for 3D levels and first-person cameras that are set up so that they can't work. Never changes the scene.</summary>
public static class Physics3DValidation
{
    /// <summary>warning: ModelCollider3D on an object that draws no 3D shape, so it is a cube of size 1.</summary>
    public const string ModelColliderWithoutModel = "TS1717";
    /// <summary>warning: ModelCollider3D on something that falls, or as a trigger: the box around the model is used.</summary>
    public const string ModelColliderIsBox = "TS1718";
    /// <summary>warning: FirstPersonCamera on an object without a Camera.</summary>
    public const string FirstPersonWithoutCamera = "TS1719";
    /// <summary>warning: FirstPersonCamera and another component that moves the camera are on one object.</summary>
    public const string FirstPersonAndFollow = "TS1720";

    public static void Validate(Scene scene, IssueList issues)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
            {
                if (o.Components[j] is ModelCollider3D model) CheckModel(scene, issues, o, model, i, j);
                else if (o.Components[j] is FirstPersonCamera)
                {
                    var path = Serialization.JsonPaths.Component(scene, i, j);
                    if (o.GetComponent<Camera>() is null)
                        issues.Warning(FirstPersonWithoutCamera, $"FirstPersonCamera on '{o.Name}' does nothing you can see, because '{o.Name}' is no camera.", path, "Move it to the object that has the Camera.");
                    if (o.GetComponent<CameraFollow3D>() is not null)
                        issues.Warning(FirstPersonAndFollow, $"'{o.Name}' has a FirstPersonCamera and a CameraFollow3D. Both want to move the camera.", path, "Remove one of them.");
                }
            }
        }
    }

    private static void CheckModel(Scene scene, IssueList issues, GameObject o, ModelCollider3D model, int i, int j)
    {
        var path = Serialization.JsonPaths.Component(scene, i, j);
        if (o.GetComponent<MeshRenderer>() is null)
            issues.Warning(ModelColliderWithoutModel, $"ModelCollider3D on '{o.Name}' has no shape to use, because '{o.Name}' has no MeshRenderer. It is a cube of size 1 now.", path, "Add a MeshRenderer with a model, or use a BoxCollider3D.");
        else if (o.GetComponent<Rigidbody3D>() is { BodyType: BodyType3D.Dynamic })
            issues.Warning(ModelColliderIsBox, $"'{o.Name}' falls, so its ModelCollider3D is only the box around the model.", path, "For something that stays where it is, remove the Rigidbody3D or set \"bodyType\" to \"Static\". For something that falls, use a box, sphere or capsule collider.");
        else if (model.IsTrigger)
            issues.Warning(ModelColliderIsBox, $"The ModelCollider3D of '{o.Name}' is a trigger, so it notices everything in the box around the model.", path, "Use a BoxCollider3D as the trigger, so you can see and change its size.");
    }
}
