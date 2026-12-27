using Tessera.Debugging;
using Tessera.Editor.Backups;
using Tessera.Projects;

namespace Tessera.Editor.MainWindow;

/// <summary>Restoring older versions and deleted things, and what is asked before a block script is deleted.</summary>
public partial class MainWindow
{
    private void SetUpBackups()
    {
        MenuRestore.Click += async (_, _) => await RestoreBackupAsync();
        _blocks.AskDelete = async script =>
        {
            var users = _blocks.UsersOf(script);
            return await Dialogs.Ask(this, "Delete Script", $"Delete the script '{script.Name}'?\n\n"
                + (users.Count == 0 ? "Nothing uses it." : $"It is used by:\n{string.Join("\n", users.Take(8).Select(u => "• " + u))}{(users.Count > 8 ? $"\n• and {users.Count - 8} more" : "")}\n\nThose keep their place for it, but its blocks won't run.")
                + "\n\nYou can get it back with File > Restore a Backup.", "Delete Script", "Cancel") == "Delete Script";
        };
    }

    private async Task RestoreBackupAsync(string? file = null)
    {
        // Restoring reads the project again, so nothing may be unsaved. Asked first, because saving makes a new backup.
        if (_session is null || !await ConfirmDiscardAsync()) return;
        var project = _session.Project;
        SetStatus("Looking for older versions…");
        int unmatched = 0;
        var items = await Task.Run(() => ProjectBackups.Find(project, out unmatched));
        SetStatus("");
        if (_session?.Project != project) return;
        var window = new BackupsWindow(project, items, unmatched, file);
        await window.ShowDialog(this);
        if (window.Chosen is { } chosen) await RestoreAsync(chosen.Item, chosen.Copy);
    }

    /// <summary>Puts a copy back and shows the project as it is then.</summary>
    private async Task RestoreAsync(BackupItem item, BackupCopy copy)
    {
        if (_session is not { } session) return;
        var project = session.Project;
        var open = session.Scene.Id;
        string? restored = null;
        try
        {
            if (item.IsDrawing)
            {
                // The game uses the picture made from a drawing, so that has to be made again.
                var text = ProjectBackups.ReadText(item, copy, project);
                if (!_drawings.RestoreDraft(new Draft(ProjectBackups.TargetOf(project, item), text, copy.SavedUtc))) throw new InvalidDataException("This copy is damaged, so it can't be restored. Choose another one.");
                Save(); // everything, because costumes that moved also change animations and the scene
                if (_drawings.IsDirty) throw new IOException("The drawing could not be saved. It stays open with its changes.");
                if (item.Deleted) ProjectBackups.Forget(project, copy);
            }
            else restored = ProjectBackups.Restore(project, item, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Log.Error("backup", $"Could not restore '{item.Name}': {ex.Message}");
            await Dialogs.Ask(this, "Cannot restore", ex.Message, "OK");
            return;
        }
        if (item.IsProjectFile) await OpenProjectAsync(project.ProjectFilePath, skipConfirm: true);
        else
        {
            session.DiscardRecovery();
            // A restored scene is shown. The scene that is open may be one that was never saved.
            // One that was damaged has no id in the list, so its file says which one it is.
            var scene = item.IsScene ? item.Id ?? project.Scenes.FirstOrDefault(s => s.RelativePath == restored)?.Id : null;
            if (!(scene is not null && ShowScene(scene)) && !ShowScene(open) && FirstScene(project) is { } first) ShowScene(first.Id);
            Bottom.Assets.Refresh(rescan: true); // pictures too
        }
        var done = $"Restored {item.Kind.ToLowerInvariant()} '{item.Name}' from {BackupsWindow.TimeText(copy.SavedUtc, DateTime.Now)}.";
        Log.Info("backup", done + (item.Deleted ? "" : " The version you had is in the list of backups."));
        SetStatus(done);
    }

    /// <summary>Scripts were renamed, deleted or added outside the Logic page. Unsaved changes are kept.</summary>
    private void ReloadBlocks() => _blocks.Refresh();
}
