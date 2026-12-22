using Avalonia.Controls;
using Avalonia.Threading;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Drawings;
using Tessera.Editor.Animations;
using Tessera.Editor.Drawings;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;

namespace Tessera.Editor.MainWindow;

/// <summary>Connects the Draw page to the scene, the animations, the blocks and the assets.</summary>
public partial class MainWindow
{
    private readonly DrawingStore _drawings = new();
    private readonly DrawingWorkspace _drawingWorkspace;
    private bool _reloadingDrawings, _drawMode;

    private void SetupDrawings()
    {
        TabDrawing.Content = _drawingWorkspace;
        Bottom.Assets.EditDrawingRequested += EditDrawing;
        Bottom.Assets.EditPictureRequested += a => _ = EditPictureAsync(a);
        Bottom.Assets.DuplicateDrawingRequested += id => { if (_drawings.Duplicate(id) is { } d) EditDrawing(d.Id); };
        _drawings.Changed += _ => UpdateState();
        _drawings.ListChanged += () => { if (!_reloadingDrawings) Bottom.Assets.Refresh(rescan: false); UpdateState(); };
        _drawings.PicturesSaved += OnAssetsChanged;
        _drawings.CostumesMoved += OnCostumesMoved;
        _drawingWorkspace.StateChanged += UpdateState;
        _drawingWorkspace.ArrangementChanged += _settings.Save;
        _drawingWorkspace.AskName = (title, label, name) => Dialogs.Prompt(this, title, label, name);
        _drawingWorkspace.AskDelete = async d =>
        {
            return await Dialogs.Ask(this, "Delete drawing?", $"Delete '{d.Name}'? The picture made from it stays in Assets, so objects that use it still show it, but you can't change it as a drawing any more.\n\nThis can't be undone here, but a copy stays in the project's backup folder.", "Delete", "Cancel") == "Delete";
        };
        _drawingWorkspace.AddToSceneRequested += (d, costume) =>
        {
            if (_session is null || !SaveDrawings()) return;
            _session.CreateObject(d.Name, null, o => PutOn(o, d, costume));
            Navigate(Destination.Scene);
        };
        _drawingWorkspace.UseOnObjectRequested += (d, costume) =>
        {
            if (_session is not { Selection.Count: 1, Selected: { } o } session || !SaveDrawings()) return;
            session.Execute($"Use drawing {d.Name}", () => PutOn(o, d, costume), structural: true);
            _drawingWorkspace.Say($"{o.Name} now shows {d.Costumes[costume].Name}.");
        };
        _drawingWorkspace.AnimateRequested += d =>
        {
            if (!SaveDrawings() || _animations.Picture(d.Texture) is not { } picture || _animations.Create(picture) is not { } clip) return;
            _animations.Edit(clip.Id, "Use all costumes", c => c.Frames = Enumerable.Range(0, d.Costumes.Count).ToArray());
            _animations.SaveAll();
            EditAnimation(clip.Id);
        };
    }

    /// <summary>The scene shows the saved pictures, so they must be saved before an object can use them.</summary>
    private bool SaveDrawings()
    {
        if (!_drawings.IsDirty || _drawings.SaveAll()) return true;
        _drawingWorkspace.Say("The drawing could not be saved. The Console tab says why.");
        return false;
    }

    private void PutOn(GameObject o, Drawing d, int costume)
    {
        var sprite = o.GetComponent<SpriteRenderer>();
        if (sprite is null)
        {
            sprite = o.AddComponent(new SpriteRenderer());
            float ppu = _session?.Project.Assets.Get(d.Texture)?.Meta.PixelsPerUnit is > 0 and var p ? p : 100;
            sprite.Size = new(d.Width / ppu, d.Height / ppu);
        }
        sprite.Sprite = new AssetRef(d.Texture);
        sprite.Frame = costume;
        sprite.Pivot = new(d.Origin.X, 1 - d.Origin.Y); // up is positive in the scene
    }

    private void EditDrawing(string id)
    {
        Navigate(Destination.Drawing);
        _drawingWorkspace.Open(id);
    }

    /// <summary>Opens a picture from Assets: its drawing, or a new drawing made from it.</summary>
    private async Task EditPictureAsync(AssetEntry picture)
    {
        if (_session is null) return;
        if (_drawings.All.FirstOrDefault(d => d.Texture == picture.Id) is { } known) { EditDrawing(known.Id); return; }
        var (name, _) = AssetFiles.SplitName(picture.FileName);
        bool png = picture.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        var answer = await Dialogs.Ask(this, "Edit this picture", png
            ? $"Change '{picture.FileName}' itself? Then everything that uses it shows your changes. The picture as it is now stays in the project's backup folder.\n\nOr draw on a copy, and '{picture.FileName}' stays as it is."
            : $"'{picture.FileName}' can't be saved by the editor in its own format, so you draw on a copy. The original stays as it is.",
            png ? ["Change It", "Make a Copy", "Cancel"] : ["Make a Copy", "Cancel"]);
        if (answer is not ("Change It" or "Make a Copy")) return;
        try
        {
            var bytes = await File.ReadAllBytesAsync(picture.FullPath);
            var m = picture.Meta;
            var pictures = DrawingRenderer.Decode(bytes);
            // Every cell stays, also empty ones, so the numbers of the frames that objects use stay right.
            if (m.IsSpriteSheet && pictures.Count == 1) pictures = DrawingFiles.CutSheet(pictures[0], m.SliceWidth, m.SliceHeight, m.SliceMargin, m.SliceSpacing, dropEmptyEnd: answer == "Make a Copy");
            if (pictures.Count == 0) throw new InvalidDataException("The picture is smaller than one of its frames. Check how it is cut in Assets.");
            var size = (pictures[0].Width, pictures[0].Height);
            if (answer == "Change It" && Math.Max(size.Width, size.Height) > Drawing.MaxSize)
                throw new InvalidDataException($"The picture is {size.Width} x {size.Height} pixels, and a drawing can be {Drawing.MaxSize} x {Drawing.MaxSize} at most. Make a copy instead; it is made smaller.");
            bool crisp = m.Filter == TextureFilter.Point;
            var made = DrawingFiles.Place(name, pictures, null, crisp);
            Navigate(Destination.Drawing);
            _drawingWorkspace.CreateFrom(name, made.Costumes, (made.Width, made.Height), crisp, answer == "Change It" ? picture.Id : null);
            if (made.Notes.Count > 0) _drawingWorkspace.Say(string.Join(" ", made.Notes));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { await Dialogs.Ask(this, "Cannot open this picture", ex.Message, "OK"); }
    }

    /// <summary>Costumes were moved or deleted: what uses them by number must use the new numbers.</summary>
    private void OnCostumesMoved(string texture, int[] map)
    {
        if (_session is not { } session) return;
        int To(int frame) => frame < 0 || frame >= map.Length ? frame : map[frame];
        foreach (var clip in _animations.All.Where(c => c.Texture == texture && c.Frames.Any(f => To(f) != f)).ToList())
        {
            var left = ClipSteps.Read(clip).Where(s => To(s.Cell) >= 0).Select(s => s with { Cell = To(s.Cell) }).ToList();
            if (left.Count == 0) Log.Warn("drawing", $"All costumes of animation '{clip.Name}' were deleted. Choose other frames for it.");
            else _animations.Edit(clip.Id, "Costumes moved", c => ClipSteps.Write(c, left));
        }
        var sprites = session.Scene.Objects.SelectMany(o => o.Components.OfType<SpriteRenderer>()).Where(r => r.Sprite.Id == texture && To(r.Frame) != r.Frame).ToList();
        if (sprites.Count > 0) session.Execute("Costumes moved", () => { foreach (var r in sprites) r.Frame = Math.Max(0, To(r.Frame)); });
        // Other files are not changed behind your back.
        var open = session.Project.GetScenePath(session.Scene);
        var others = AssetFiles.FindUsages(session.Project, texture).Select(u => u.File)
            .Where(f => f != open && !f.EndsWith(Drawing.FileExtension, StringComparison.OrdinalIgnoreCase) && !f.EndsWith(Tessera.Animation.AnimationClip.FileExtension, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0) Log.Warn("drawing", $"Costumes got other numbers. Check that these files still show the right ones: {string.Join(", ", others.Take(8))}{(others.Count > 8 ? " and others" : "")}");
    }

    /// <summary>Drawing files or pictures may have changed. Unsaved changes are kept.</summary>
    private void ReloadDrawings()
    {
        if (_reloadingDrawings) return;
        _reloadingDrawings = true; // the asset list asked for this and is being filled
        try { _drawings.Refresh(); }
        finally { _reloadingDrawings = false; }
    }

    private List<(string, string)> CostumeNames() =>
        _session?.Project.Assets.Assets.SelectMany(a => a.Meta.Costumes).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(n => (n, n)).ToList() ?? [];

    /// <summary>The Draw page has panels of its own, so the window's are away while it is open.</summary>
    private void UpdateDrawMode()
    {
        bool draw = Workspaces.SelectedItem == TabDrawing;
        if (draw == _drawMode) return;
        if (draw) CaptureLayout();
        else _drawingWorkspace.Preview.Stop();
        _drawMode = draw;
        ApplyLayout();
        if (draw) Dispatcher.UIThread.Post(() => _drawingWorkspace.Canvas.Focus(), DispatcherPriority.Background);
    }

    /// <summary>For things that are shown in the bottom panel.</summary>
    private void LeaveDraw() { if (_drawMode) Workspaces.SelectedItem = TabScene; }
}
