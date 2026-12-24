using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Audio;

/// <summary>Finds the project's sounds by name, and says in plain words why one can't be played.</summary>
public static class Sounds
{
    /// <summary>The kinds of sound files the game plays.</summary>
    public static readonly IReadOnlyList<string> PlayableExtensions = [".wav", ".ogg"];

    public static bool CanPlay(string path) => PlayableExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>What to do with a sound file of another kind.</summary>
    public const string ConvertHint = "Save it as .ogg or .wav in a sound program, then import that file.";

    /// <summary>The sound with this id, or else with this file name, with or without its ending ("jump" or "jump.wav"; upper and lower case are the same).</summary>
    public static AssetEntry? Find(AssetDatabase assets, string? sound)
    {
        if (string.IsNullOrWhiteSpace(sound)) return null;
        if (assets.Get(sound) is { Type: AssetType.Audio } byId) return byId;
        var name = sound.Trim();
        // The first by folder, so the same one is found every time; one that plays goes before one that doesn't.
        return assets.Assets.Where(a => a.Type == AssetType.Audio && (Same(a.FileName, name) || Same(Name(a), name)))
            .OrderBy(a => CanPlay(a.FileName) ? 0 : 1).ThenBy(a => a.RelativePath, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>What a person calls the sound: its file name without the ending.</summary>
    public static string Name(AssetEntry sound) => Path.GetFileNameWithoutExtension(sound.FileName);

    /// <summary>The sounds that can be chosen in a block, and the text that finds each: its name, or its id when another sound has the same name.</summary>
    public static List<(string Label, string Value)> Choices(AssetDatabase assets) =>
        Playable(assets).Select(a => Find(assets, Name(a)) == a ? (Name(a), Name(a)) : ($"{Name(a)}  ({a.RelativePath})", a.Id)).ToList();

    /// <summary>The names that find this sound in blocks. Its id finds it too, and is not in the list.</summary>
    public static List<string> NamesOf(AssetDatabase assets, string id) =>
        assets.Get(id) is { Type: AssetType.Audio } sound ? new[] { Name(sound), sound.FileName }.Where(n => Find(assets, n) == sound).ToList() : [];

    /// <summary>Whether a block of this script plays a sound by one of these names.</summary>
    internal static bool Names(BlockScriptDocument doc, IReadOnlyCollection<string> names) =>
        SceneNames.Uses(doc, null, BlockSuggestion.Sound).Any(u => names.Contains(u.Name.Trim(), StringComparer.OrdinalIgnoreCase));

    /// <summary>Whether blocks play this sound by its name, so that renaming it changes them.</summary>
    public static bool UsedByName(GameProject project, string id) =>
        NamesOf(project.Assets, id) is { Count: > 0 } names && VisualScriptLibrary.Load(project.RootPath, new IssueList()).All.Any(d => Names(d, names));

    /// <summary>Renames sound files with <paramref name="rename"/>, and then changes the blocks so that each still plays the sound it played before.</summary>
    internal static void KeepNames(GameProject project, Action rename)
    {
        var uses = (from doc in VisualScriptLibrary.Load(project.RootPath, new IssueList()).All
                    from u in SceneNames.Uses(doc, null, BlockSuggestion.Sound)
                    let sound = Find(project.Assets, u.Name)
                    where sound is not null && sound.Id != u.Name
                    select (Doc: doc, u.Node, u.Input, u.Name, sound.Id)).ToList();
        rename();
        project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        var changed = new HashSet<BlockScriptDocument>();
        foreach (var (doc, node, input, name, id) in uses)
        {
            if (Find(project.Assets, name)?.Id == id || project.Assets.Get(id) is not { } sound) continue;
            node.Inputs[input] = new BlockArg(BlockValue.Text(Find(project.Assets, Name(sound)) == sound ? Name(sound) : id));
            changed.Add(doc);
        }
        foreach (var doc in changed) SafeFile.WriteAllText(project.FullPath(doc.RelativePath!), doc.Serialize(), project.BackupPath);
    }

    /// <summary>Why this sound can't be played, or null when it can.</summary>
    public static string? Problem(AssetDatabase assets, string? sound)
    {
        if (string.IsNullOrWhiteSpace(sound)) return "No sound is chosen in this block, so nothing is played." + Available(assets);
        if (Find(assets, sound) is not { } found) return $"There is no sound named '{sound}', so nothing is played." + Available(assets);
        return CanPlay(found.FileName) ? null : $"The sound '{found.FileName}' can't be played, because the game only plays .wav and .ogg files. {ConvertHint}";
    }

    /// <summary>Warns about blocks whose sound can't be played. Names that are worked out while the game runs are checked then.</summary>
    internal static void Validate(GameProject project, BlockScriptDocument doc, BlockLibrary library, IssueList issues)
    {
        foreach (var (node, input, sound) in SceneNames.Uses(doc, library, BlockSuggestion.Sound))
            if (Problem(project.Assets, sound) is { } problem)
                issues.Warning(VisualScriptIssueCodes.UnknownSound, problem, Serialization.Json.JoinKey(node.Path + ".inputs", input));
    }

    /// <summary>Warns about AudioSources with a sound file the game can't play. A missing file is reported with the other assets.</summary>
    internal static void ValidateScene(Scene scene, IssueList issues, AssetDatabase assets)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
            for (int j = 0; j < scene.Objects[i].Components.Count; j++)
                if (scene.Objects[i].Components[j] is AudioSource { Clip: { IsEmpty: false } clip } && assets.Get(clip.Id) is { Type: AssetType.Audio } found && !CanPlay(found.FileName))
                    issues.Warning(IssueCodes.UnsupportedAssetFile, $"'{scene.Objects[i].Name}' can't play '{found.FileName}', because the game only plays .wav and .ogg files.",
                        $"{Serialization.JsonPaths.Component(scene, i, j)}.clip", ConvertHint);
    }

    private static IEnumerable<AssetEntry> Playable(AssetDatabase assets) =>
        assets.Assets.Where(a => a.Type == AssetType.Audio && CanPlay(a.FileName)).OrderBy(Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.RelativePath, StringComparer.Ordinal);

    private static string Available(AssetDatabase assets)
    {
        var names = Playable(assets).Select(Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count == 0 ? " This project has no sounds yet. Import a .wav or .ogg file under Assets."
            : $" The sounds are: {string.Join(", ", names.Take(10))}{(names.Count > 10 ? $" and {names.Count - 10} more" : "")}.";
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
