using System.Numerics;
using Tessera.Animation;
using Tessera.EntityComponentSystem;
using Tessera.Rendering3D;

namespace Tessera.VisualScripting;

/// <summary>Blocks for animated 3D characters: an animation on one body part, holding things, and showing parts of the model.</summary>
internal static class BuiltInModelBlocks
{
    private static BlockInput BodyPart(string start = "Right Hand") => new("part", BlockType.Text, BlockValue.Text(start), Suggest: BlockSuggestion.BodyPart);
    private static BlockInput Pick(string name, params string[] options) => new(name, BlockType.Text, BlockValue.Text(options[0]), InputKind.Dropdown, options);

    private static ModelAnimator? Animator(BlockContext c)
    {
        if (c.Self.GetComponent<ModelAnimator>() is { } animator) return animator;
        c.WarnOnce("model animator", $"'{c.Self.Name}' has no ModelAnimator, so animations can't play on a body part. This works with animated 3D models only.");
        return null;
    }

    /// <summary>The skeleton of this object's model, when it has the body part. Says once what is missing.</summary>
    private static bool Has(BlockContext c, string part)
    {
        if (c.Self.GetComponent<MeshRenderer>()?.Shown?.Rig is not { } rig)
        {
            c.WarnOnce("body parts", $"'{c.Self.Name}' has no animated 3D model, so it has no body parts.");
            return false;
        }
        if (rig.FindPart(part) >= 0) return true;
        c.WarnOnce("body part:" + part, $"The model of '{c.Self.Name}' has no body part '{part}'. It has: {string.Join(", ", rig.BodyParts)}.");
        return false;
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("animation.playOn", BlockCategories.Animation, BlockShape.Stack, "play animation {clip} {times} on {part}")
        { Inputs = [new("clip", BlockType.Text, BlockValue.Text("Wave"), Suggest: BlockSuggestion.AnimationClip), Pick("times", "once", "again and again"), BodyPart("Right Arm")],
          Code = "ModelAnimator.PlayOn({part}, {clip}, {times});",
          Description = "Plays an animation of the 3D model on one body part and what hangs on it, while the rest goes on. For example, wave with an arm while walking. \"When animation is over\" runs at the end.",
          Execute = (c, a) => Animator(c)?.PlayOn(a[2].AsText().Trim(), a[0].AsText(), once: !a[1].AsText().Equals("again and again", StringComparison.OrdinalIgnoreCase)) };
        yield return new("animation.stopOn", BlockCategories.Animation, BlockShape.Stack, "stop animation on {part}")
        { Inputs = [BodyPart("Right Arm")], Code = "ModelAnimator.StopOn({part});", Description = "The body part follows the whole body again. Leave it empty for all body parts.",
          Execute = (c, a) => Animator(c)?.StopOn(a[0].AsText().Trim()) };
        yield return new("animation.isPlayingOn", BlockCategories.Animation, BlockShape.Boolean, "animation playing on {part}?")
        { Inputs = [BodyPart("Right Arm")], ReturnType = BlockType.Boolean, Code = "ModelAnimator.IsPlayingOn({part})", Description = "True while \"play animation on\" plays on this body part. Leave it empty for any body part.",
          Evaluate = (c, a) => BlockValue.Boolean(Animator(c)?.IsPlayingOn(a[0].AsText().Trim()) == true) };

        yield return new("model.attach", BlockCategories.Animation, BlockShape.Stack, "hold {object} with {part}")
        { Inputs = [new("object", BlockType.Object, BlockValue.Text("Sword")), BodyPart()], Code = "AttachToModel.Attach(Find({object}), {part});",
          Description = "Puts an object on a body part of this 3D model, such as a sword in the hand or a hat on the head. It moves with the animations until you let go of it.",
          Execute = (c, a) =>
          {
              var part = a[1].AsText().Trim();
              if (c.Resolve(a[0]) is not { } o || !Has(c, part)) return;
              if (c.Scene.IsInside(c.Self, o)) { c.WarnOnce("hold itself", $"'{c.Self.Name}' can't hold '{o.Name}', because it is that object or is inside of it."); return; }
              AttachToModel.Attach(c.Scene, o, c.Self, part);
          } };
        yield return new("model.release", BlockCategories.Animation, BlockShape.Stack, "let go of {object}")
        { Inputs = [new("object", BlockType.Object, BlockValue.Text("Sword"))], Code = "AttachToModel.Release(Find({object}));",
          Description = "Nothing holds the object any more. It stays where it is, or falls when it has a Rigidbody3D.",
          Execute = (c, a) => { if (c.Resolve(a[0]) is { } o) AttachToModel.Release(c.Scene, o); } };
        yield return new("model.placeOf", BlockCategories.Animation, BlockShape.Reporter, "place of my {part}")
        { Inputs = [BodyPart()], ReturnType = BlockType.Vector, Code = "ModelPlace({part})", Description = "Where a body part of this 3D model is in the world now, for example to throw something from the hand.",
          Evaluate = (c, a) =>
          {
              var part = a[0].AsText().Trim();
              var at = c.Scene.GetWorldMatrix(c.Self);
              return BlockValue.Vector((Has(c, part) ? new AttachToModel { BodyPart = part }.PlaceOn(c.Self) * at : at).Translation);
          } };
        yield return new("model.showPart", BlockCategories.Animation, BlockShape.Stack, "{do} model part {part}")
        { Inputs = [Pick("do", "show", "hide"), new("part", BlockType.Text, BlockValue.Text("Helmet"), Suggest: BlockSuggestion.ModelPart)], Code = "ShowModelPart({part}, {do});",
          Description = "Shows or hides one part of this 3D model. Many characters come with several weapons at once: hide all but one, and change it here.",
          Execute = (c, a) =>
          {
              var part = a[1].AsText().Trim();
              if (c.Self.GetComponent<MeshRenderer>() is not { } renderer || renderer.Shown is not { } mesh) { c.WarnOnce("model parts", $"'{c.Self.Name}' has no 3D model, so it has no parts to show or hide."); return; }
              if (!mesh.PartNames.Contains(part, StringComparer.OrdinalIgnoreCase))
              {
                  c.WarnOnce("model part:" + part, $"The model of '{c.Self.Name}' has no part '{part}'. " + (mesh.PartNames.Count == 0 ? "Only .glb and .gltf models have parts." : $"It has: {string.Join(", ", mesh.PartNames)}."));
                  return;
              }
              renderer.ShowPart(part, show: a[0].AsText().Equals("show", StringComparison.OrdinalIgnoreCase));
          } };
    }
}
