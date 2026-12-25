using Tessera.Debugging;
using Tessera.Editor.Copying;
using Tessera.EntityComponentSystem;
using Tessera.Serialization;

namespace Tessera.Editor.MainWindow;

/// <summary>Cut, copy, paste, duplicate and delete: each acts on what the open workspace shows.</summary>
public partial class MainWindow
{
    private bool InBlocks => Workspaces.SelectedItem == TabBlocks;
    private bool InDrawing => Workspaces.SelectedItem == TabDrawing;
    /// <summary>The scene is not visible in the other workspaces, so nothing there may change it.</summary>
    private bool InObjects => !InBlocks && !InDrawing && Workspaces.SelectedItem != TabEffects && Workspaces.SelectedItem != TabAnimation;

    private void SetUpCopying()
    {
        MenuEdit.SubmenuOpened += (_, _) => UpdateSelectionMenus(); // selecting a block or a part of a drawing changes no state
        MenuCut.Click += (_, _) => CutActive();
        MenuCopy.Click += (_, _) => CopyActive();
        MenuPaste.Click += (_, _) => PasteActive();
        MenuDuplicate.Click += (_, _) => DuplicateActive();
        MenuDelete.Click += (_, _) => DeleteActive();
        Hierarchy.CopyRequested += CopyObjects;
        Hierarchy.PasteInsideRequested += inside => Do(() => PasteObjectsAsync(inside));
        _blocks.Notice += SetStatus;
        _blocks.RunCopying = Do;
    }

    /// <summary>The copy or paste that runs now, or the last one.</summary>
    private Task _copying = Task.CompletedTask;

    /// <summary>
    /// Runs copies and pastes one after another: the clipboard takes a moment, and a quick Ctrl+C, Ctrl+V must not paste what
    /// was copied before. An error is reported; it would otherwise go unnoticed.
    /// </summary>
    private void Do(Func<Task> work) => _copying = DoAsync(_copying, work);

    private async Task DoAsync(Task before, Func<Task> work)
    {
        await before; // never fails
        try { await work(); }
        catch (Exception ex)
        {
            SetStatus("That didn't work: see the Console.");
            Log.Error("editor", $"Copy or paste failed: {ex.Message}");
        }
    }

    private void CutActive()
    {
        if (InBlocks) Do(() => _blocks.CopyAsync(cut: true));
        else if (InDrawing) _drawingWorkspace.Editor.Cut();
        else if (InObjects && _session is { } s) CopyObjects(s.Selection, cut: true);
    }

    private void CopyActive()
    {
        if (InBlocks) Do(() => _blocks.CopyAsync(cut: false));
        else if (InDrawing) _drawingWorkspace.Editor.Copy();
        else if (InObjects && _session is { } s) CopyObjects(s.Selection, cut: false);
    }

    private void PasteActive()
    {
        if (InBlocks) Do(() => _blocks.PasteAsync());
        else if (InDrawing) _drawingWorkspace.Editor.Paste();
        else if (InObjects) Do(() => PasteObjectsAsync());
    }

    private void DuplicateActive()
    {
        if (InBlocks) _blocks.DuplicateSelected();
        else if (InDrawing) _drawingWorkspace.Editor.Duplicate();
        else if (InObjects) _session?.Duplicate(_session.Selection);
    }

    private void DeleteActive()
    {
        if (InBlocks) _blocks.DeleteSelected();
        else if (InDrawing) _drawingWorkspace.Editor.Delete();
        else if (InObjects) _session?.Delete(_session.Selection);
    }

    private void UpdateSelectionMenus()
    {
        var has = _session is not null;
        var drawing = _drawingWorkspace.Editor;
        MenuCut.IsEnabled = MenuCopy.IsEnabled = MenuDuplicate.IsEnabled = MenuDelete.IsEnabled =
            has && (InBlocks ? _blocks.HasSelection : InDrawing ? drawing.HasSelection : InObjects && _session!.Selection.Count > 0);
        MenuPaste.IsEnabled = has && (InBlocks ? _blocks.Current is not null : InDrawing ? drawing.CanPaste : InObjects);
        MenuRename.IsEnabled = _session?.Selection.Count == 1; // there is one name field
    }

    private static string Name(IReadOnlyList<GameObject> objects) => objects.Count == 1 ? $"'{objects[0].Name}'" : $"{objects.Count} objects";

    private void CopyObjects(IReadOnlyList<GameObject> objects, bool cut)
    {
        var chosen = objects.ToList(); // as it is now; the selection can change before it's its turn
        Do(() => CopyObjectsAsync(chosen, cut));
    }

    private async Task CopyObjectsAsync(IReadOnlyList<GameObject> objects, bool cut)
    {
        if (cut && _session?.HasDamageIn(objects) == true) { SetStatus(SystemClipboard.CutWouldLose); return; }
        if (_session is not { } session || session.CopyText(objects) is not { } copy) return;
        var name = Name(copy.Roots);
        if (!await SystemClipboard.WriteAsync(this, copy.Text)) { SetStatus(SystemClipboard.Busy); return; } // and nothing is cut
        if (cut && _session == session) session.Delete(copy.Roots, "Cut");
        SetStatus($"{(cut ? "Cut" : "Copied")} {name}. Ctrl+V pastes.");
    }

    private async Task PasteObjectsAsync(GameObject? inside = null)
    {
        if (_session is not { } session) return;
        var text = await SystemClipboard.ReadAsync(this);
        if (_session != session || _showHome) return; // another project was opened meanwhile
        if (session.ReadObjects(text) is not { } clip) { SetStatus(SystemClipboard.WhyNot(text, ClipKind.Objects)); return; }
        var pasted = session.Paste(clip, inside);
        SetStatus($"Pasted {Name(pasted.Objects)}{(pasted.Problems.Count > 0 ? ". Some of it doesn't work here: see the Console" : "")}.");
        foreach (var problem in pasted.Problems) Log.Warn("editor", problem);
    }
}
