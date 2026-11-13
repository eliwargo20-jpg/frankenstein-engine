using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Editor.ProjectManager;

/// <summary>Where a change came from, so views can avoid rebuilding themselves while the user is typing.</summary>
public enum ChangeSource
{
    Other, Inspector, Viewport, Hierarchy,
    /// <summary>A tile-painting stroke in progress (many small edits; heavy views refresh when the stroke ends).</summary>
    TilePaint,
}

/// <summary>
/// Editor-side state for one open project: the active scene, the selection, the undo history and dirty tracking.
/// All edits go through <see cref="Execute"/> so they are undoable and mark the scene dirty. The runtime is never
/// referenced here; play mode lives in <see cref="Debugger.PlayController"/>.
/// </summary>
public sealed class EditorSession
{
    private readonly SceneSerializer _serializer;
    private readonly UndoStack _undo = new();
    private string _savedSnapshot = "";

    public EditorSession(GameProject project, Scene scene)
    {
        Project = project;
        _serializer = new SceneSerializer(null, project.ScriptComponentNames);
        Scene = scene;
        Recovery = new RecoveryStore(project);
        _savedSnapshot = _serializer.Serialize(scene);
    }

    public GameProject Project { get; }
    public Scene Scene { get; private set; }
    public RecoveryStore Recovery { get; }
    public GameObject? Selected { get; private set; }

    private long _editVersion;
    private long _dirtyCheckedVersion = -1;
    private bool _dirtyCached;
    private string? _batchBefore;
    private string _batchDescription = "";
    private ChangeSource _batchSource;

    /// <summary>True when the scene differs from the last save. Cached per edit, so frequent UI refreshes stay cheap.</summary>
    public bool IsDirty
    {
        get
        {
            if (_dirtyCheckedVersion != _editVersion)
            {
                _dirtyCached = _serializer.Serialize(Scene) != _savedSnapshot;
                _dirtyCheckedVersion = _editVersion;
            }
            return _dirtyCached;
        }
    }

    /// <summary>True between <see cref="BeginBatch"/> and <see cref="EndBatch"/>.</summary>
    public bool InBatch => _batchBefore is not null;

    /// <summary>
    /// Starts a batch of many small edits that become ONE undo step (e.g. a tile-painting stroke). The scene is snapshotted
    /// once here and once in <see cref="EndBatch"/>, instead of on every edit.
    /// </summary>
    public void BeginBatch(string description, ChangeSource source)
    {
        if (InBatch) EndBatch();
        _batchBefore = _serializer.Serialize(Scene);
        _batchDescription = description;
        _batchSource = source;
    }

    /// <summary>Applies an edit inside the current batch (no snapshot); views are told the selection changed.</summary>
    public void ApplyInBatch(Action edit)
    {
        if (!InBatch) { Execute(_batchDescription.Length > 0 ? _batchDescription : "Edit", edit, _batchSource); return; }
        try { edit(); }
        catch (InvalidOperationException ex) { Log.Warn("editor", ex.Message); }
        _editVersion++;
        ObjectChanged?.Invoke(Selected, _batchSource);
    }

    /// <summary>Ends the batch: pushes a single undo step if anything changed.</summary>
    public void EndBatch()
    {
        if (_batchBefore is not { } before) return;
        _batchBefore = null;
        var after = _serializer.Serialize(Scene);
        if (before == after) return;
        _undo.Push(new UndoStep(_batchDescription, before, after, Selected?.Id), null);
        _editVersion++;
        ObjectChanged?.Invoke(Selected, _batchSource);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }
    public bool CanUndo => _undo.CanUndo;
    public bool CanRedo => _undo.CanRedo;
    public string? UndoDescription => _undo.UndoDescription;
    public string? RedoDescription => _undo.RedoDescription;

    /// <summary>The hierarchy or whole scene changed (objects added/removed/renamed/re-parented, undo, load).</summary>
    public event Action? SceneStructureChanged;
    /// <summary>Some object's data changed.</summary>
    public event Action<GameObject?, ChangeSource>? ObjectChanged;
    public event Action<GameObject?>? SelectionChanged;
    /// <summary>Dirty flag or undo availability may have changed.</summary>
    public event Action? StateChanged;

    public void Select(GameObject? obj)
    {
        if (ReferenceEquals(obj, Selected)) return;
        Selected = obj;
        SelectionChanged?.Invoke(obj);
    }

    /// <summary>
    /// Runs an edit as an undoable step. Consecutive edits with the same non-null <paramref name="coalesceKey"/> within a
    /// short time merge into one undo step (e.g. typing in a field or dragging an object). With
    /// <paramref name="coalesceAlways"/> the time limit is ignored, so a whole stroke that uses one unique key is one step.
    /// </summary>
    public void Execute(string description, Action edit, ChangeSource source = ChangeSource.Other, string? coalesceKey = null, bool structural = false,
        bool coalesceAlways = false)
    {
        var before = _serializer.Serialize(Scene);
        try { edit(); }
        catch (InvalidOperationException ex)
        {
            Log.Warn("editor", ex.Message);
            RestoreSnapshot(before, Selected?.Id); // keep the scene consistent if the edit failed halfway
            return;
        }
        var after = _serializer.Serialize(Scene);
        if (before == after) return;
        _undo.Push(new UndoStep(description, before, after, Selected?.Id), coalesceKey, coalesceAlways);
        if (structural) SceneStructureChanged?.Invoke();
        ObjectChanged?.Invoke(Selected, source);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }

    /// <summary>Tells views that the selected object changed without a new edit (e.g. at the end of a paint stroke).</summary>
    public void NotifyChanged(ChangeSource source = ChangeSource.Other) => ObjectChanged?.Invoke(Selected, source);

    public void Undo()
    {
        var step = _undo.Undo();
        if (step is null) return;
        RestoreSnapshot(step.Before, step.SelectionId);
        Log.Info("editor", $"Undo: {step.Description}");
    }

    public void Redo()
    {
        var step = _undo.Redo();
        if (step is null) return;
        RestoreSnapshot(step.After, step.SelectionId);
        Log.Info("editor", $"Redo: {step.Description}");
    }

    private void RestoreSnapshot(string json, string? selectId)
    {
        var issues = new IssueList();
        var scene = _serializer.Deserialize(json, issues);
        if (scene is null) { Log.Error("editor", "Could not restore undo snapshot."); return; }
        var keepId = Selected?.Id ?? selectId;
        Scene = scene;
        Selected = Scene.Find(keepId) ?? Scene.Find(selectId);
        SceneStructureChanged?.Invoke();
        SelectionChanged?.Invoke(Selected);
        ObjectChanged?.Invoke(Selected, ChangeSource.Other);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Re-reads the scene from its own JSON after C# scripts were (re)loaded, so script components use the current types
    /// (or become placeholders when scripts were unloaded). Not an undo step: the data does not change.
    /// </summary>
    public void ReloadTypes()
    {
        var selectedId = Selected?.Id;
        var issues = new IssueList();
        var reloaded = new SceneSerializer(null, Project.ScriptComponentNames).Deserialize(_serializer.Serialize(Scene), issues);
        if (reloaded is null) return;
        Scene = reloaded;
        Selected = selectedId is null ? null : Scene.Find(selectedId);
        SceneStructureChanged?.Invoke();
        SelectionChanged?.Invoke(Selected);
        _editVersion++;
        StateChanged?.Invoke();
    }

    /// <summary>Replaces the scene wholesale (e.g. recovery restore) as an undoable step.</summary>
    public void ReplaceScene(Scene scene, string description)
    {
        var before = _serializer.Serialize(Scene);
        Scene = scene;
        _undo.Push(new UndoStep(description, before, _serializer.Serialize(scene), null), null);
        Selected = null;
        SceneStructureChanged?.Invoke();
        SelectionChanged?.Invoke(null);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }

    /// <summary>Saves the scene (atomic write + backup) and clears its autosave.</summary>
    public void Save()
    {
        var rel = Project.SaveScene(Scene);
        if (Project.Settings.StartupScene is null || Project.FindScene(Project.Settings.StartupScene) is null)
        {
            Project.Settings.StartupScene = Scene.Id;
            Project.SaveSettings();
        }
        _savedSnapshot = _serializer.Serialize(Scene);
        Recovery.Clear(Scene.Id);
        Log.Info("editor", $"Saved {rel}");
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }

    /// <summary>Writes an autosave if there are unsaved changes.</summary>
    public void AutosaveIfDirty()
    {
        if (!IsDirty) return;
        try { Recovery.Autosave(Scene); }
        catch (IOException ex) { Log.Warn("editor", $"Autosave failed: {ex.Message}"); }
    }

    /// <summary>Discards the autosave (user chose not to keep unsaved changes).</summary>
    public void DiscardRecovery() => Recovery.Clear(Scene.Id);

    public string SerializeScene() => _serializer.Serialize(Scene);

    // ------------------------------------------------------------------------------------------- common edit helpers

    public GameObject CreateObject(string name, string? parentId, Action<GameObject>? configure = null)
    {
        GameObject? created = null;
        Execute($"Create {name}", () =>
        {
            created = Scene.CreateObject(name, parentId);
            configure?.Invoke(created);
            Selected = created;
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
        return created!;
    }

    public void Delete(GameObject obj)
    {
        Execute($"Delete {obj.Name}", () =>
        {
            Scene.Remove(obj.Id);
            if (Selected is not null && Selected.Scene is null) Selected = null;
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
    }

    public void Duplicate(GameObject obj)
    {
        GameObject? first = null;
        Execute($"Duplicate {obj.Name}", () =>
        {
            var clones = _serializer.CloneWithNewIds([obj], Scene);
            var insertAt = Scene.IndexOf(obj) + 1 + Scene.GetDescendants(obj.Id).Count();
            foreach (var c in clones)
            {
                if (first is null) c.Name = Scene.UniqueName(obj.Name, obj.ParentId);
                Scene.Add(c, c.ParentId, insertAt++);
                first ??= c;
            }
            Selected = first;
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
    }

    public void SetParent(GameObject obj, string? parentId) =>
        Execute($"Re-parent {obj.Name}", () => Scene.SetParent(obj.Id, parentId), ChangeSource.Hierarchy, structural: true);
}

/// <summary>One undoable change, stored as before/after scene snapshots (simple and always consistent).</summary>
public sealed record UndoStep(string Description, string Before, string After, string? SelectionId);

/// <summary>Bounded undo/redo history with coalescing of rapid repeated edits.</summary>
public sealed class UndoStack
{
    private readonly List<UndoStep> _undo = [];
    private readonly Stack<UndoStep> _redo = new();
    private string? _lastKey;
    private DateTime _lastTime;

    public int Capacity { get; init; } = 200;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoDescription => _undo.Count > 0 ? _undo[^1].Description : null;
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    /// <summary>
    /// Adds a step. A step with the same non-null key as the previous one merges into it when it follows within 1.5 s,
    /// or regardless of time when <paramref name="ignoreTime"/> is set (strokes).
    /// </summary>
    public void Push(UndoStep step, string? coalesceKey, bool ignoreTime = false)
    {
        _redo.Clear();
        var now = DateTime.UtcNow;
        if (coalesceKey is not null && coalesceKey == _lastKey && _undo.Count > 0 && (ignoreTime || now - _lastTime < TimeSpan.FromSeconds(1.5)))
            _undo[^1] = _undo[^1] with { After = step.After };
        else
        {
            _undo.Add(step);
            if (_undo.Count > Capacity) _undo.RemoveAt(0);
        }
        _lastKey = coalesceKey;
        _lastTime = now;
    }

    public UndoStep? Undo()
    {
        if (_undo.Count == 0) return null;
        var s = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(s);
        _lastKey = null;
        return s;
    }

    public UndoStep? Redo()
    {
        if (_redo.Count == 0) return null;
        var s = _redo.Pop();
        _undo.Add(s);
        _lastKey = null;
        return s;
    }
}
