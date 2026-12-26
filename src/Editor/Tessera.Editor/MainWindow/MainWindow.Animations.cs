using Tessera.Animation;
using Tessera.Core;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.Tilemaps;
using Tessera.VisualScripting;

namespace Tessera.Editor.MainWindow;

/// <summary>Connects the Animation workspace to the scene, the blocks and the assets.</summary>
public partial class MainWindow
{
    private void SetupAnimations()
    {
        TabAnimation.Content = _animationWorkspace;
        AnimationSettings.Content = _animationWorkspace.SettingsPanel;
        Inspector.EditAnimationRequested += EditAnimation;
        Bottom.Assets.EditAnimationRequested += EditAnimation;
        _animations.Changed += _ => UpdateState();
        _animations.ListChanged += () => { if (!_reloadingAnimations) Bottom.Assets.Refresh(rescan: false); UpdateState(); };
        _animationWorkspace.StateChanged += UpdateState;
        _animationWorkspace.ImportRequested += () => _ = Bottom.Assets.ImportAsync();
        _animationWorkspace.AskName = name => Dialogs.Prompt(this, "Rename animation", "Name", name);
        _animationWorkspace.AskDelete = async clip =>
        {
            var users = _session!.Scene.Objects.Where(o => o.Components.OfType<SpriteAnimator>().Any(a => a.Clip.Id == clip.Id)).Select(o => $"'{o.Name}'").ToList();
            return await Dialogs.Ask(this, "Delete animation?", $"Delete '{clip.Name}'? This can't be undone here, but a copy stays in the project's backup folder."
                + (users.Count == 0 ? "" : $"\n\nThese objects in the open scene play it: {string.Join(", ", users.Take(8))}{(users.Count > 8 ? " and others" : "")}.")
                + "\n\nOther scenes and blocks are not checked.", "Delete", "Cancel") == "Delete";
        };
        _animationWorkspace.Settings.AskCut = async text => await Dialogs.Ask(this, "Cut the picture in another way?", text, "Cut Picture", "Cancel") == "Cut Picture";
        _animationWorkspace.Settings.UsersOf = picture =>
        [
            .. _animations.All.Where(c => c.Texture == picture.Id && c.Id != _animationWorkspace.Selected).Select(c => $"animation '{c.Name}'"),
            .. _session?.Scene.Objects.Where(o => o.Components.OfType<Tilemap>().Any(t => t.Tileset.Id == picture.Id)
                || o.GetComponent<SpriteAnimator>() is null && o.Components.OfType<SpriteRenderer>().Any(r => r.Sprite.Id == picture.Id && r.Frame >= 0)).Select(o => $"object '{o.Name}'") ?? [],
        ];
        _animationWorkspace.Settings.PictureCut += () => { Bottom.Assets.Refresh(rescan: false); OnAssetsChanged(); };
        _animationWorkspace.AddToSceneRequested += clip =>
        {
            if (_session is null) return;
            _session.CreateObject(clip.Name, null, o => PutOn(o, clip));
            Navigate(Destination.Scene);
        };
        _animationWorkspace.UseOnObjectRequested += clip =>
        {
            if (_session is not { Selection.Count: 1, Selected: { } o } session) return;
            session.Execute($"Use animation {clip.Name}", () => PutOn(o, clip), structural: true);
            SetStatus($"{o.Name} now plays {clip.Name}");
        };
        Bottom.Assets.BeforeBlocksChange = SettleAsync;
        Bottom.Assets.BlocksChanged += () => { if (_session is { } s) ShowScene(s.Scene.Id); };
        _blocks.Suggestions = kind => kind switch
        {
            // The id, because it stays the same when the animation gets another name.
            BlockSuggestion.AnimationClip => _animations.All.Select(c => (c.Name == c.Id ? c.Name : $"{c.Name}  ({c.Id})", c.Id)).Concat(ModelAnimationNames().Select(n => ($"{n}  (3D model)", n))).ToList(),
            BlockSuggestion.BodyPart => ModelNames(m => m.Rig?.BodyParts ?? []).Select(n => (n, n)).ToList(),
            BlockSuggestion.ModelPart => ModelNames(m => m.PartNames).Select(n => (n, n)).ToList(),
            BlockSuggestion.AnimationEvent => _animations.EventNames.Select(n => (n, n)).ToList(),
            BlockSuggestion.ScreenElement => ElementNames(),
            BlockSuggestion.Picture => PictureNames(),
            BlockSuggestion.Costume => CostumeNames(),
            BlockSuggestion.Scene => _session?.Project.Scenes.Select(s => (s.Name, s.Name)).Distinct().ToList() ?? [],
            BlockSuggestion.Sound => _session is { } s ? Tessera.Audio.Sounds.Choices(s.Project.Assets) : [],
            BlockSuggestion.Effect => _effects.All.Select(e => (e.Name, e.Name)).Distinct().ToList(),
            BlockSuggestion.EffectControl => _effects.All.SelectMany(e => e.Controls).Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(n => (n, n)).ToList(),
            _ => [],
        };
    }

    /// <summary>The animations of the models in the open scene, or of all models when it has none.</summary>
    private IEnumerable<string> ModelAnimationNames() => ModelNames(m => m.Rig?.Animations.Select(a => a.Name) ?? []);

    /// <summary>Names that the models in the open scene have, or all models when it has none.</summary>
    private IEnumerable<string> ModelNames(Func<Tessera.Rendering3D.Mesh, IEnumerable<string>> namesOf)
    {
        if (_session is not { } session) return [];
        var assets = session.Project.Assets;
        var library = Tessera.Rendering3D.MeshLibrary.Shared(assets);
        List<string> Of(IEnumerable<string> models) => models.Distinct().SelectMany(id => library.Get(assets, id) is { } mesh ? namesOf(mesh) : []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var here = Of(session.Scene.Objects.SelectMany(o => o.Components.OfType<Tessera.Rendering3D.MeshRenderer>()).Where(r => !r.Model.IsEmpty).Select(r => r.Model.Id));
        return here.Count > 0 ? here : Of(assets.Assets.Where(a => a.Type == AssetManagement.AssetType.Model).Select(a => a.Id));
    }

    /// <summary>Makes an object play a clip when the scene starts. In the editor it shows the first frame.</summary>
    private void PutOn(GameObject o, AnimationClip clip)
    {
        if (o.GetComponent<SpriteRenderer>() is not { } sprite)
        {
            sprite = o.AddComponent(new SpriteRenderer());
            // One unit high, and as wide as the frames are.
            if (_animations.Picture(clip.Texture)?.Meta is { IsSpriteSheet: true } m) sprite.Size = new((float)m.SliceWidth / m.SliceHeight, 1);
        }
        sprite.Sprite = new AssetRef(clip.Texture);
        sprite.Frame = clip.Frames.Length > 0 ? clip.Frames[0] : -1;
        var animator = o.GetComponent<SpriteAnimator>() ?? o.AddComponent(new SpriteAnimator());
        animator.Clip = new AssetRef(clip.Id);
        animator.PlayOnStart = true;
    }

    private void EditAnimation(string? id)
    {
        if (id is not null) _animationWorkspace.Select(id);
        Navigate(Destination.Animation);
    }

    /// <summary>Clip files or pictures may have changed. Unsaved changes are kept.</summary>
    private void ReloadAnimations()
    {
        _reloadingAnimations = true; // the asset list asked for this and is being filled
        try
        {
            _animations.Refresh();
            _animationWorkspace.Reload();
        }
        finally { _reloadingAnimations = false; }
    }

    private bool _reloadingAnimations;
}
