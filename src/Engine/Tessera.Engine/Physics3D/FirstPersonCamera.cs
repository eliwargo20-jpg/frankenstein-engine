using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Navigation;
using Tessera.SceneManagement;

namespace Tessera.Physics3D;

/// <summary>Looks out of the eyes of an object: the mouse or the right stick of a gamepad looks around, and the object turns along.</summary>
[ComponentInfo("FirstPersonCamera", Category = "Gameplay",
    Description = "For first-person games: looks out of the eyes of the target. The mouse or the right stick looks around. Escape lets go of the mouse, a click takes it again. Put it on the camera.")]
public sealed class FirstPersonCamera : Component
{
    private const float DegreesPerPixel = 0.12f;

    [Property("The object to look out of, such as the player.")]
    public EntityRef Target { get; set; }

    [Property("How high the eyes are above its feet.")]
    public float EyeHeight { get; set; } = 1.6f;

    [Property("How far the view turns when the mouse moves. 2 is twice as far.", Min = 0, Max = 20)]
    public float MouseSpeed { get; set; } = 1f;

    [Property("How fast the right stick of a gamepad turns the view, in degrees per second.", Min = 0, Max = 1000)]
    public float StickSpeed { get; set; } = 160f;

    [Property("How far one can look up and down, in degrees.", Min = 0, Max = 89)]
    public float MaxLook { get; set; } = 85f;

    [Property("Moving the mouse up looks down, as in a plane.")]
    public bool InvertUp { get; set; }

    [Property("Hides the mouse pointer and holds it in the window when the game starts. When this is off, the block \"lock the mouse pointer\" does it.")]
    public bool LockMouse { get; set; } = true;

    [Property("Draws the target too. Off = only its shadow, so that its head isn't in the way.")]
    public bool ShowTarget { get; set; }

    private GameObject? _looksOutOf;
    private Vector3 _eye;

    public override void OnStart()
    {
        if (Find() is { } target) Enter(target);
    }

    public override void OnDestroy() => Leave();

    /// <summary>Looks out of another object from now on, or of none, which lets go of the mouse.</summary>
    public void LookThrough(GameObject? target)
    {
        Target = target is null ? EntityRef.None : new EntityRef(target.Id);
        if (target is not null) Enter(target);
        else Leave();
    }

    private GameObject? Find() => Target.IsEmpty ? null : GameObject?.Scene?.Find(Target.Id);

    private void Enter(GameObject target)
    {
        if (GameObject is not { Scene: { } scene, Transform: { } t } self) return;
        bool first = _looksOutOf is null;
        if (_looksOutOf != target) Free();
        _looksOutOf = target;
        // It starts looking where the object looks.
        if (Space3D.LookRotation(scene, self, Space3D.Direction(scene, target, -Vector3.UnitZ)) is { } r) t.Rotation = new Vector3(0, r.Y, 0);
        _eye = EyeOf(scene, target);
        Space3D.MoveTo(scene, self, _eye);
        if (first && LockMouse) (Game?.Input as IMouseLook)?.LockMouse(true);
        Tell(target);
    }

    private void Leave()
    {
        if (_looksOutOf is null) return;
        Free();
        (Game?.Input as IMouseLook)?.LockMouse(false);
    }

    private void Free()
    {
        if (_looksOutOf?.GetComponent<CharacterController3D>() is { } walks) walks.LookedThrough = false;
        _looksOutOf = null;
        if (GameObject?.GetComponent<Camera>() is { } camera) camera.Inside = null;
    }

    private void Tell(GameObject target)
    {
        if (target.GetComponent<CharacterController3D>() is { } walks) walks.LookedThrough = true;
        if (GameObject?.GetComponent<Camera>() is { } camera) camera.Inside = ShowTarget ? null : target;
    }

    private Vector3 EyeOf(Scene scene, GameObject target) => PathWalker.FeetOf(scene, target) + new Vector3(0, float.IsFinite(EyeHeight) ? EyeHeight : 0, 0);

    public override void OnUpdate(float dt)
    {
        if (Game is not { } game || GameObject is not { Transform: { } t }) return;
        if (Find() is not { } target) { Leave(); return; }
        if (_looksOutOf != target) Enter(target); // it came later, or the target was changed
        var turn = Vector2.Zero;
        if (game.Input is IMouseLook { IsMouseLocked: true } mouse) turn = mouse.MouseMove * new Vector2(1, -1) * MouseSpeed * DegreesPerPixel;
        var stick = new Vector2(ActionInput.ApplyDeadZone(game.Input.GetGamepadAxis(GamepadAxis.RightX), 0.15f), ActionInput.ApplyDeadZone(game.Input.GetGamepadAxis(GamepadAxis.RightY), 0.15f));
        turn += stick * stick.Length() * StickSpeed * dt; // small movements of the stick are for aiming
        if (InvertUp) turn.Y = -turn.Y;
        float most = Math.Clamp(MaxLook, 0, 89);
        if (float.IsFinite(turn.X) && float.IsFinite(turn.Y))
            t.Rotation = new Vector3(Math.Clamp(MathF.IEEERemainder(t.Rotation.X, 360) + turn.Y, -most, most), MathF.IEEERemainder(t.Rotation.Y - turn.X, 360), t.Rotation.Z);
        TurnAlong(target);
    }

    private void TurnAlong(GameObject target)
    {
        if (GameObject is not { Scene: { } scene } self || target.Transform is not { } body) return;
        var forward = Space3D.Direction(scene, self, -Vector3.UnitZ);
        if (forward.X * forward.X + forward.Z * forward.Z < 1e-8f || self.ParentId == target.Id) return;
        if (Space3D.LookRotation(scene, target, forward with { Y = 0 }) is { } r) body.Rotation = body.Rotation with { Y = r.Y };
    }

    public override void OnLateUpdate(float dt)
    {
        if (GameObject is not { Scene: { } scene } self || _looksOutOf is not { } target || Find() != target) return;
        Tell(target);
        var wanted = EyeOf(scene, target);
        // Physics runs in steps of its own, so on a fast screen the target stands still in some pictures. The eye goes on with its speed, and
        // comes back to the right place bit by bit. This also makes stairs smooth.
        if (target.GetComponent<Rigidbody3D>() is { BodyType: BodyType3D.Dynamic } body) _eye += body.Velocity * dt;
        else _eye = wanted;
        var off = wanted - _eye;
        _eye = off.LengthSquared() > 1 || !float.IsFinite(off.LengthSquared()) ? wanted : _eye + off * (1 - MathF.Exp(-18 * dt));
        Space3D.MoveTo(scene, self, _eye);
    }
}
