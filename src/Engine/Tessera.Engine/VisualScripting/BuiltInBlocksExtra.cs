using System.Numerics;
using Tessera.Audio;
using Tessera.Physics3D;
using Tessera.SceneManagement;
using static Tessera.VisualScripting.BlockCategories;

namespace Tessera.VisualScripting;

/// <summary>Sound and 3D motion blocks.</summary>
internal static class BuiltInBlocksExtra
{
    private static BlockInput Num(string name, double d = 0) => new(name, BlockType.Number, BlockValue.Number(d));
    private static BlockInput Txt(string name, string d = "") => new(name, BlockType.Text, BlockValue.Text(d));
    private static BlockInput Obj(string name, string d = "") => new(name, BlockType.Object, BlockValue.Text(d));
    private static BlockValue N(double d) => BlockValue.Number(d);
    private static float F(BlockValue v) => (float)v.AsNumber();

    internal static IAudioPlayer? Audio(BlockContext c)
    {
        var a = c.Game?.Audio;
        if (a is null) c.WarnOnce("audio", "Sound blocks only make sound while the game runs.");
        return a;
    }

    internal static BlockInput SoundName => new("sound", BlockType.Text, BlockValue.EmptyText, Suggest: BlockSuggestion.Sound);

    /// <summary>The id of the sound a block names, or null after saying why it can't be played. That is said once for each object and sound.</summary>
    internal static string? SoundId(BlockContext c, BlockValue sound)
    {
        var text = sound.AsText();
        if (c.Game?.Assets is not { } assets) return text.Length > 0 ? text : null;
        if (Sounds.Problem(assets, text) is not { } problem) return Sounds.Find(assets, text)!.Id;
        c.WarnOnce("sound:" + text, problem);
        return null;
    }

    internal static Vector3 Position3(BlockContext c) => c.Self.Scene is { } s ? s.GetWorldMatrix(c.Self).Translation : Vector3.Zero;

    internal static void MoveBy3(BlockContext c, Vector3 delta)
    {
        if (c.Transform is not { } t || !float.IsFinite(delta.X) || !float.IsFinite(delta.Y) || !float.IsFinite(delta.Z)) return;
        if (c.Scene.Find(c.Self.ParentId) is { } parent && Matrix4x4.Invert(c.Scene.GetWorldMatrix(parent), out var inv))
            delta = Vector3.TransformNormal(delta, inv);
        t.Position += delta;
    }

    private static Rigidbody3D? Body3(BlockContext c)
    {
        var rb = c.Self.GetComponent<Rigidbody3D>();
        if (rb is null) c.WarnOnce("body3d", $"'{c.Self.Name}' has no Rigidbody3D, so 3D physics blocks do nothing. Add a Rigidbody3D and a 3D collider.");
        return rb;
    }

    private static Vector3 Forward(BlockContext c) =>
        c.Self.Scene is { } s ? Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, s.GetWorldMatrix(c.Self))) : -Vector3.UnitZ;

    public static IEnumerable<BlockDefinition> All()
    {
        // ---- Sound ------------------------------------------------------------------------------------------------------
        yield return new("sound.play", Sound, BlockShape.Stack, "play sound {sound}")
        { Inputs = [SoundName], Code = "PlaySound({sound});", Description = "Plays a sound of the project once. Choose it from the menu, or write its file name.",
          Execute = (c, a) => { if (Audio(c) is { } au && SoundId(c, a[0]) is { } id) au.Play(id, new AudioPlayOptions()); } };
        yield return new("sound.playVolume", Sound, BlockShape.Stack, "play sound {sound} at volume {volume} %")
        { Inputs = [SoundName, Num("volume", 100)], Code = "PlaySound({sound}, {volume} / 100f);",
          Execute = (c, a) => { if (Audio(c) is { } au && SoundId(c, a[0]) is { } id) au.Play(id, new AudioPlayOptions(Math.Clamp(F(a[1]) / 100f, 0, 1))); } };
        yield return new("sound.playHere", Sound, BlockShape.Stack, "play sound {sound} at this object")
        { Inputs = [SoundName], Code = "PlaySoundAt({sound}, Position);", Description = "Plays a 3D sound that fades with distance from the listener.",
          Execute = (c, a) => { if (Audio(c) is { } au && SoundId(c, a[0]) is { } id) au.Play(id, new AudioPlayOptions(Position: Position3(c))); } };
        yield return new("sound.startSource", Sound, BlockShape.Stack, "start this object's sound")
        { Code = "GetComponent<AudioSource>().Play();", Description = "Plays the AudioSource on this object.",
          Execute = (c, _) => { if (c.Self.GetComponent<AudioSource>() is not { } s) c.WarnOnce("source", $"'{c.Self.Name}' has no AudioSource."); else if (s.Clip.IsEmpty) c.WarnOnce("source", $"The AudioSource of '{c.Self.Name}' has no sound yet. Choose one in the Inspector."); else s.Play(); } };
        yield return new("sound.stopSource", Sound, BlockShape.Stack, "stop this object's sound")
        { Code = "GetComponent<AudioSource>().Stop();", Execute = (c, _) => c.Self.GetComponent<AudioSource>()?.Stop() };
        yield return new("sound.stopAll", Sound, BlockShape.Stack, "stop all sounds")
        { Code = "Audio.StopAll();", Description = "Stops every sound and the music.", Execute = (c, _) => { if (Audio(c) is { } au) { au.StopAll(); MusicPlayer.For(c.Game!).Clear(); } } };
        yield return new("sound.setVolume", Sound, BlockShape.Stack, "set game volume to {volume} %")
        { Inputs = [Num("volume", 100)], Code = "Audio.MasterVolume = {volume} / 100f;",
          Execute = (c, a) => { if (Audio(c) is { } au) au.MasterVolume = Math.Clamp(F(a[0]) / 100f, 0, 1); } };
        yield return new("sound.isPlaying", Sound, BlockShape.Boolean, "this object's sound playing?")
        { ReturnType = BlockType.Boolean, Code = "GetComponent<AudioSource>().IsPlaying",
          Evaluate = (c, _) => BlockValue.Boolean(c.Self.GetComponent<AudioSource>()?.IsPlaying == true) };
        yield return new("sound.length", Sound, BlockShape.Reporter, "length of sound {sound}")
        { Inputs = [SoundName], ReturnType = BlockType.Number, Code = "SoundLength({sound})", Description = "In seconds; use with 'wait' to wait until a sound ends.",
          Evaluate = (c, a) => N(Audio(c) is { } au && SoundId(c, a[0]) is { } id ? au.GetLength(id) : 0) };

        // ---- 3D motion --------------------------------------------------------------------------------------------------
        yield return new("motion3d.moveBy", Motion3D, BlockShape.Stack, "move by x {dx} y {dy} z {dz}")
        { Inputs = [Num("dx"), Num("dy"), Num("dz", -1)], Code = "Position += new Vector3({dx}, {dy}, {dz});",
          Execute = (c, a) => MoveBy3(c, new Vector3(F(a[0]), F(a[1]), F(a[2]))) };
        yield return new("motion3d.goTo", Motion3D, BlockShape.Stack, "go to x {x} y {y} z {z}")
        { Inputs = [Num("x"), Num("y"), Num("z")], Code = "Position = new Vector3({x}, {y}, {z});",
          Execute = (c, a) => MoveBy3(c, new Vector3(F(a[0]), F(a[1]), F(a[2])) - Position3(c)) };
        yield return new("motion3d.moveForward", Motion3D, BlockShape.Stack, "move forward {distance}")
        { Inputs = [Num("distance", 0.1)], Code = "Position += Forward * {distance};", Description = "Moves along the direction the object faces (its local -Z).",
          Execute = (c, a) => MoveBy3(c, Forward(c) * F(a[0])) };
        yield return new("motion3d.turn", Motion3D, BlockShape.Stack, "turn by x {x} y {y} z {z} degrees")
        { Inputs = [Num("x"), Num("y", 15), Num("z")], Code = "Rotation += new Vector3({x}, {y}, {z});",
          Execute = (c, a) => { if (c.Transform is { } t) t.Rotation += new Vector3(F(a[0]), F(a[1]), F(a[2])); } };
        yield return new("motion3d.setRotation", Motion3D, BlockShape.Stack, "set rotation to x {x} y {y} z {z}")
        { Inputs = [Num("x"), Num("y"), Num("z")], Code = "Rotation = new Vector3({x}, {y}, {z});",
          Execute = (c, a) => { if (c.Transform is { } t) t.Rotation = new Vector3(F(a[0]), F(a[1]), F(a[2])); } };
        yield return new("motion3d.face", Motion3D, BlockShape.Stack, "face {object}")
        { Inputs = [Obj("object", "Player")], Code = "FaceTowards(Find({object}));", Description = "Turns around the vertical axis so the object's forward (-Z) points at another object.",
          Execute = (c, a) =>
          {
              if (c.Resolve(a[0]) is not { } o || c.Transform is not { } t || o.Scene is not { } s) return;
              var d = s.GetWorldMatrix(o).Translation - Position3(c);
              if (d.X * d.X + d.Z * d.Z < 1e-8f || Space3D.LookRotation(s, c.Self, d with { Y = 0 }) is not { } r) return;
              t.Rotation = new Vector3(t.Rotation.X, r.Y, t.Rotation.Z);
          } };
        yield return new("motion3d.setVelocity", Motion3D, BlockShape.Stack, "set 3D velocity to x {x} y {y} z {z}")
        { Inputs = [Num("x"), Num("y"), Num("z")], Code = "Body3D.Velocity = new Vector3({x}, {y}, {z});",
          Execute = (c, a) => { if (Body3(c) is { } rb) rb.Velocity = new Vector3(F(a[0]), F(a[1]), F(a[2])); } };
        yield return new("motion3d.jump", Motion3D, BlockShape.Stack, "jump up with speed {speed}")
        { Inputs = [Num("speed", 7)], Code = "Body3D.Velocity = Body3D.Velocity with { Y = {speed} };",
          Execute = (c, a) => { if (Body3(c) is { } rb) rb.Velocity = new Vector3(rb.Velocity.X, F(a[0]), rb.Velocity.Z); } };
        yield return new("motion3d.push", Motion3D, BlockShape.Stack, "push with impulse x {x} y {y} z {z}")
        { Inputs = [Num("x"), Num("y", 5), Num("z")], Code = "Body3D.AddImpulse(new Vector3({x}, {y}, {z}));",
          Execute = (c, a) => Body3(c)?.AddImpulse(new Vector3(F(a[0]), F(a[1]), F(a[2]))) };
        yield return new("motion3d.isGrounded", Motion3D, BlockShape.Boolean, "standing on something?")
        { ReturnType = BlockType.Boolean, Code = "Body3D.IsGrounded", Evaluate = (c, _) => BlockValue.Boolean(c.Self.GetComponent<Rigidbody3D>()?.IsGrounded == true) };
        yield return new("motion3d.x", Motion3D, BlockShape.Reporter, "3D x") { ReturnType = BlockType.Number, Code = "Position.X", Evaluate = (c, _) => N(Position3(c).X) };
        yield return new("motion3d.y", Motion3D, BlockShape.Reporter, "3D y") { ReturnType = BlockType.Number, Code = "Position.Y", Evaluate = (c, _) => N(Position3(c).Y) };
        yield return new("motion3d.z", Motion3D, BlockShape.Reporter, "3D z") { ReturnType = BlockType.Number, Code = "Position.Z", Evaluate = (c, _) => N(Position3(c).Z) };
        yield return new("motion3d.distanceTo", Motion3D, BlockShape.Reporter, "3D distance to {object}")
        { Inputs = [Obj("object", "Player")], ReturnType = BlockType.Number, Code = "Vector3.Distance(Position, Find({object}).Position)",
          Evaluate = (c, a) => c.Resolve(a[0]) is { Scene: { } s } o ? N(Vector3.Distance(Position3(c), s.GetWorldMatrix(o).Translation)) : N(0) };
        yield return new("motion3d.distanceAhead", Motion3D, BlockShape.Reporter, "distance to something ahead up to {max}")
        { Inputs = [Num("max", 10)], ReturnType = BlockType.Number, Code = "Physics3D.Raycast(Position, Forward, {max})?.Distance ?? {max}",
          Description = "Casts a ray forward (-Z) and reports how far the first solid collider is ('max' when nothing is hit).",
          Evaluate = (c, a) =>
          {
              var max = F(a[0]);
              var hit = c.Game?.Physics3D?.Raycast(Position3(c), Forward(c), max, ignore: c.Self);
              return N(hit?.Distance ?? max);
          } };
    }
}
