using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

/// <summary>Blocks for games with several scenes: title screens, levels, a game-over screen.</summary>
internal static class BuiltInSceneBlocks
{
    private static BlockInput SceneInput => new("scene", BlockType.Text, BlockValue.Text("Level 2"), Suggest: BlockSuggestion.Scene);

    private static SceneChanger? Scenes(BlockContext c)
    {
        if (c.Game?.Get<SceneChanger>() is { } scenes) return scenes;
        c.WarnOnce("scenes", "Scenes can only be changed in a running game.");
        return null;
    }

    private static void Change(BlockContext c, string name, double fade)
    {
        if (Scenes(c) is not { } scenes) return;
        if (scenes.Change(name, fade)) c.Thread?.Stop();
        else c.WarnOnce("scene:" + name, $"There is no scene named '{name}'. This game has: {string.Join(", ", scenes.Scenes.Select(s => s.Name).Take(20))}.");
    }

    public static IEnumerable<BlockDefinition> All()
    {
        yield return new("scene.change", BlockCategories.Scene, BlockShape.Cap, "change scene to {scene}")
        { Inputs = [SceneInput], Code = "ChangeScene({scene});",
          Description = "Leaves this scene and starts another one, for example the next level. Everything in it starts from the beginning. Game variables keep their values.",
          Execute = (c, a) => Change(c, a[0].AsText(), 0) };
        yield return new("scene.changeFade", BlockCategories.Scene, BlockShape.Cap, "change scene to {scene} with a fade of {seconds} seconds")
        { Inputs = [SceneInput, new("seconds", BlockType.Number, BlockValue.Number(1))], Code = "ChangeScene({scene}, fade: {seconds});",
          Description = "Like \"change scene\", but the picture gets dark first, and bright again in the other scene. This scene goes on until it is dark.",
          Execute = (c, a) => Change(c, a[0].AsText(), a[1].AsNumber()) };
        yield return new("scene.restart", BlockCategories.Scene, BlockShape.Cap, "restart this scene")
        { Code = "RestartScene();", Description = "Starts this scene from the beginning, for example after \"game over\". Game variables keep their values.",
          Execute = (c, _) => { if (Scenes(c) is { } s) Change(c, s.Current.Id, 0); } };
        yield return new("scene.current", BlockCategories.Scene, BlockShape.Reporter, "scene name")
        { ReturnType = BlockType.Text, Code = "Scene.Name", Description = "The name of the scene that is played now.", Evaluate = (c, _) => BlockValue.Text(c.Scene.Name) };
        yield return new("scene.closeGame", BlockCategories.Scene, BlockShape.Cap, "close the game")
        { Code = "CloseGame();", Description = "Ends the game and closes its window, for example with a \"Quit\" button.",
          Execute = (c, _) => { if (Scenes(c) is { } s) { s.Close(); c.Thread?.Stop(); } } };
    }
}
