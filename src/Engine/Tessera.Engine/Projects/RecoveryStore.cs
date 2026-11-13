using Tessera.Core;
using Tessera.SceneManagement;
using Tessera.Serialization;

namespace Tessera.Projects;

/// <summary>A recoverable autosave found for a scene.</summary>
public sealed record RecoveryCandidate(string SceneId, string AutosavePath, DateTime SavedUtc);

/// <summary>
/// Autosave and crash recovery. The editor periodically writes unsaved scenes to ".tessera/autosave/" (never over the
/// real scene file). A normal save or close deletes the autosave. If the editor crashes, the autosave remains and is
/// offered for recovery the next time the scene is opened.
/// </summary>
public sealed class RecoveryStore(GameProject project)
{
    private string Dir => Path.Combine(project.InternalPath, "autosave");

    private string PathFor(string sceneId) => Path.Combine(Dir, sceneId + EngineInfo.SceneExtension);

    /// <summary>Writes an autosave of an unsaved scene.</summary>
    public void Autosave(Scene scene) =>
        SafeFile.WriteAllText(PathFor(scene.Id), new SceneSerializer().Serialize(scene));

    /// <summary>Deletes the autosave for a scene (after a successful save or a deliberate discard).</summary>
    public void Clear(string sceneId)
    {
        var p = PathFor(sceneId);
        if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>Returns an autosave that is newer than, and different from, the saved scene file.</summary>
    public RecoveryCandidate? Find(string sceneId)
    {
        var p = PathFor(sceneId);
        if (!File.Exists(p)) return null;
        var info = project.FindScene(sceneId);
        if (info is not null)
        {
            var scenePath = project.FullPath(info.RelativePath);
            if (File.Exists(scenePath))
            {
                if (File.GetLastWriteTimeUtc(scenePath) >= File.GetLastWriteTimeUtc(p) || File.ReadAllText(scenePath) == File.ReadAllText(p))
                {
                    Clear(sceneId);
                    return null;
                }
            }
        }
        return new RecoveryCandidate(sceneId, p, File.GetLastWriteTimeUtc(p));
    }
}
