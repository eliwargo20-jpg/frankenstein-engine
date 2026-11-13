// A script component: add "Bob" to any object (inspector, or { "type": "Bob" } in a scene file).

[ComponentInfo("Bob", Category = "Gameplay", Description = "Moves the object up and down smoothly.")]
public class Bob : Component
{
    [Property("How far up and down it moves, in units.")]
    public float Height { get; set; } = 0.2f;

    [Property("Up-and-down cycles per second.")]
    public float Speed { get; set; } = 1f;

    private float _time;
    private Vector3 _start;

    public override void OnStart() => _start = GameObject!.Transform!.Position;

    public override void OnUpdate(float deltaTime)
    {
        _time += deltaTime;
        var offset = MathF.Sin(_time * Speed * MathF.Tau) * Height;
        GameObject!.Transform!.Position = _start + new Vector3(0, offset, 0);
    }
}
