using Tessera.Debugging;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Prefabs;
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
    private readonly SceneRecorder _recorder;
    private readonly UndoStack<SceneSnapshot> _undo = new();
    private SceneSnapshot _savedSnapshot;

    public EditorSession(GameProject project, Scene scene)
    {
        Project = project;
        _serializer = new SceneSerializer(null, project.ScriptComponentNames);
        _recorder = new SceneRecorder(_serializer);
        Scene = scene;
        Recovery = new RecoveryStore(project);
        _savedSnapshot = Snapshot();
        Prefabs = PrefabLibrary.Load(project.RootPath, new IssueList(), project.ScriptComponentNames);
    }

    /// <summary>The scene as it is now. Quick, also for big scenes: only objects that changed since the last one are written.</summary>
    private SceneSnapshot Snapshot() => _recorder.Take(Scene);

    public GameProject Project { get; }
    /// <summary>The project's prefabs as they are on disk. Edits that change a prefab file keep it in step.</summary>
    public PrefabLibrary Prefabs { get; private set; }
    public Scene Scene { get; private set; }
    public RecoveryStore Recovery { get; }

    private readonly List<GameObject> _selection = [];
    private readonly HashSet<GameObject> _selected = [];

    /// <summary>All selected objects, in the order they were selected.</summary>
    public IReadOnlyList<GameObject> Selection => _selection;
    /// <summary>The object selected last, for views that show one object. Part of <see cref="Selection"/>.</summary>
    public GameObject? Selected => _selection.Count > 0 ? _selection[^1] : null;
    public bool IsSelected(GameObject obj) => _selected.Contains(obj);

    /// <summary>
    /// The selected objects without those that have a selected parent, in scene order. Edits that include children (move, delete, copy)
    /// use these, or children would be changed twice.
    /// </summary>
    public IReadOnlyList<GameObject> SelectionRoots() => Roots(_selection);

    private List<GameObject> Roots(IEnumerable<GameObject> objects)
    {
        var set = objects.Where(o => o.Scene == Scene).ToHashSet();
        bool HasSelectedParent(GameObject o)
        {
            int guard = Scene.Objects.Count;
            for (var p = Scene.Find(o.ParentId); p is not null && guard-- > 0; p = Scene.Find(p.ParentId))
                if (set.Contains(p)) return true;
            return false;
        }
        return Scene.Objects.Where(o => set.Contains(o) && !HasSelectedParent(o)).ToList();
    }

    private void SetSelection(IEnumerable<GameObject> objects)
    {
        var list = objects.ToList();
        _selection.Clear();
        _selected.Clear();
        foreach (var o in list) if (_selected.Add(o)) _selection.Add(o);
    }

    private string[] SelectedIds() => _selection.Select(o => o.Id).ToArray();

    private long _editVersion;
    private long _dirtyCheckedVersion = -1;
    private bool _dirtyCached;
    private SceneSnapshot? _batchBefore;
    private Dictionary<GameObject, (ObjectSnapshot Was, GameObject? Root)>? _batchLinked;
    private List<FileChange>? _fileChanges;
    private string[] _batchSelection = [];
    private string _batchDescription = "";
    private ChangeSource _batchSource;

    /// <summary>True when the scene differs from the last save. Cached per edit, so frequent UI refreshes stay cheap.</summary>
    public bool IsDirty
    {
        get
        {
            if (_dirtyCheckedVersion != _editVersion)
            {
                _dirtyCached = !Snapshot().SameAs(_savedSnapshot);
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
        _batchBefore = Snapshot();
        _batchLinked = LinkedObjects(_batchBefore);
        _batchSelection = SelectedIds();
        _batchDescription = description;
        _batchSource = source;
    }

    /// <summary>Gives up the batch and puts the scene back as it was (Escape during a drag).</summary>
    public void CancelBatch()
    {
        if (_batchBefore is not { } before) return;
        _batchBefore = null;
        if (!before.SameAs(Snapshot())) RestoreSnapshot(before, _batchSelection);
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
        RecordPrefabChanges(_batchLinked);
        _batchLinked = null;
        var after = Snapshot();
        if (before.SameAs(after)) return;
        _undo.Push(new UndoStep<SceneSnapshot>(_batchDescription, before, after, _batchSelection, SelectedIds()), null);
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
    /// <summary>Raised after prefab files were written, put back by undo/redo, or read again (the asset list follows).</summary>
    public event Action? PrefabFilesChanged;

    /// <summary>Selects one object, or nothing.</summary>
    public void Select(GameObject? obj) => Select(obj is null ? [] : new[] { obj });

    /// <summary>Selects exactly these objects. The last one becomes <see cref="Selected"/>.</summary>
    public void Select(IEnumerable<GameObject> objects)
    {
        var list = objects.Distinct().ToList();
        if (list.SequenceEqual(_selection)) return;
        SetSelection(list);
        SelectionChanged?.Invoke(Selected);
    }

    /// <summary>Adds an object to the selection, or takes it out.</summary>
    public void ToggleSelected(GameObject obj) => Select(IsSelected(obj) ? _selection.Where(o => o != obj) : _selection.Append(obj));

    public void SelectAll() => Select(Scene.Objects);

    /// <summary>
    /// Runs an edit as an undoable step. Consecutive edits with the same non-null <paramref name="coalesceKey"/> within a
    /// short time merge into one undo step (e.g. typing in a field or dragging an object). With
    /// <paramref name="coalesceAlways"/> the time limit is ignored, so a whole stroke that uses one unique key is one step.
    /// </summary>
    public void Execute(string description, Action edit, ChangeSource source = ChangeSource.Other, string? coalesceKey = null, bool structural = false,
        bool coalesceAlways = false)
    {
        EndBatch(); // an edit during a drag is a step of its own
        var selectedBefore = SelectedIds();
        var before = Snapshot();
        var linked = LinkedObjects(before);
        _fileChanges = [];
        try
        {
            edit();
            RecordPrefabChanges(linked);
        }
        catch (InvalidOperationException ex)
        {
            Log.Warn("editor", ex.Message);
            RestoreFiles(_fileChanges, before: true);
            _fileChanges = null;
            RestoreSnapshot(before, selectedBefore); // keep the scene consistent if the edit failed halfway
            return;
        }
        var files = _fileChanges;
        _fileChanges = null;
        var after = Snapshot();
        if (before.SameAs(after) && files.Count == 0) return;
        _undo.Push(new UndoStep<SceneSnapshot>(description, before, after, selectedBefore, SelectedIds(), files.Count > 0 ? files : null), files.Count > 0 ? null : coalesceKey, coalesceAlways);
        if (structural) SceneStructureChanged?.Invoke();
        ObjectChanged?.Invoke(Selected, source);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
        if (files.Count > 0) NotifyPrefabFiles();
    }

    private void NotifyPrefabFiles()
    {
        Project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        PrefabFilesChanged?.Invoke();
    }

    /// <summary>Tells views that the selected object changed without a new edit (e.g. at the end of a paint stroke).</summary>
    public void NotifyChanged(ChangeSource source = ChangeSource.Other) => ObjectChanged?.Invoke(Selected, source);

    public void Undo()
    {
        EndBatch();
        var step = _undo.Undo();
        if (step is null) return;
        if (step.Files is { } files) { RestoreFiles(files, before: true); ReloadPrefabLibrary(); }
        RestoreSnapshot(step.Before, step.SelectedBefore);
        if (step.Files is not null) NotifyPrefabFiles();
        Log.Info("editor", $"Undo: {step.Description}");
    }

    public void Redo()
    {
        EndBatch();
        var step = _undo.Redo();
        if (step is null) return;
        if (step.Files is { } files) { RestoreFiles(files, before: false); ReloadPrefabLibrary(); }
        RestoreSnapshot(step.After, step.SelectedAfter);
        if (step.Files is not null) NotifyPrefabFiles();
        Log.Info("editor", $"Redo: {step.Description}");
    }

    private void RestoreSnapshot(SceneSnapshot snapshot, IReadOnlyList<string>? otherwise)
    {
        var scene = _recorder.Restore(snapshot, Scene, new IssueList());
        if (scene is null) { Log.Error("editor", "Could not restore undo snapshot."); return; }
        // What is selected stays selected; if none of it exists there, select what was selected at that time.
        var keep = SelectedIds().Select(scene.Find).OfType<GameObject>().ToList();
        Scene = scene;
        SetSelection(keep.Count > 0 ? keep : (otherwise ?? []).Select(scene.Find).OfType<GameObject>());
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
        var selected = SelectedIds();
        var issues = new IssueList();
        var reloaded = new SceneSerializer(null, Project.ScriptComponentNames).Deserialize(_serializer.Serialize(Scene), issues);
        if (reloaded is null) return;
        Scene = reloaded;
        SetSelection(selected.Select(Scene.Find).OfType<GameObject>());
        SceneStructureChanged?.Invoke();
        SelectionChanged?.Invoke(Selected);
        _editVersion++;
        StateChanged?.Invoke();
    }

    /// <summary>Replaces the scene wholesale (e.g. recovery restore) as an undoable step.</summary>
    public void ReplaceScene(Scene scene, string description)
    {
        EndBatch();
        var before = Snapshot();
        Scene = scene;
        _undo.Push(new UndoStep<SceneSnapshot>(description, before, Snapshot(), SelectedIds(), []), null);
        SetSelection([]);
        SceneStructureChanged?.Invoke();
        SelectionChanged?.Invoke(null);
        _editVersion++; // invalidates the IsDirty cache
        StateChanged?.Invoke();
    }

    /// <summary>Saves the scene (atomic write + backup) and clears its autosave.</summary>
    public void Save()
    {
        var rel = Project.SaveScene(Scene);
        // A damaged start scene stays the start scene: it can still be restored from a backup.
        if (Project.Settings.StartupScene is null || (Project.FindScene(Project.Settings.StartupScene) is null && Project.UnreadableScenes.Count == 0))
        {
            Project.Settings.StartupScene = Scene.Id;
            Project.SaveSettings();
        }
        _savedSnapshot = Snapshot();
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

    /// <summary>The scene for the game that is played from here: without the parts that could not be read.</summary>
    public string SerializeForPlay() => new SceneSerializer(null, Project.ScriptComponentNames) { LeaveOutDamage = true }.Serialize(Scene);

    /// <summary>True when the scene's file has parts that could not be read. Saving keeps them.</summary>
    public bool HasDamage => SceneSerializer.HasDamage(Scene);

    /// <summary>Takes the parts away that could not be read. Can be undone.</summary>
    public void RemoveDamage() => Execute("Remove damaged parts", () => SceneSerializer.RemoveDamage(Scene));

    // ------------------------------------------------------------------------------------------- common edit helpers

    public GameObject CreateObject(string name, string? parentId, Action<GameObject>? configure = null)
    {
        GameObject? created = null;
        Execute($"Create {name}", () =>
        {
            created = Scene.CreateObject(name, parentId);
            configure?.Invoke(created);
            SetSelection([created]);
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
        return created!;
    }

    private static string Title(IReadOnlyList<GameObject> objects) => objects.Count == 1 ? objects[0].Name : $"{objects.Count} objects";

    public void Delete(GameObject obj) => Delete([obj]);

    /// <summary>Deletes objects and their children as one undo step.</summary>
    /// <param name="what">What the undo step is called.</param>
    public void Delete(IEnumerable<GameObject> objects, string what = "Delete")
    {
        var roots = Roots(objects);
        if (roots.Count == 0) return;
        Execute($"{what} {Title(roots)}", () =>
        {
            foreach (var o in roots) Scene.Remove(o.Id);
            SetSelection(_selection.Where(o => o.Scene is not null));
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
    }

    public void Duplicate(GameObject obj) => Duplicate([obj]);

    /// <summary>
    /// Copies objects with their children as one undo step and selects the copies. They are copied together, so copies that refer to
    /// each other refer to the copy, not to the original.
    /// </summary>
    public void Duplicate(IEnumerable<GameObject> objects)
    {
        var roots = Roots(objects);
        if (roots.Count == 0) return;
        Execute($"Duplicate {Title(roots)}", () =>
        {
            var clones = new Queue<GameObject>(_serializer.CloneWithNewIds(roots, Scene)); // each object, followed by its children
            var copies = new List<GameObject>();
            foreach (var obj in roots)
            {
                var children = Scene.GetDescendants(obj.Id).Count();
                var insertAt = Scene.IndexOf(obj) + 1 + children;
                for (int i = 0; i <= children; i++)
                {
                    var c = clones.Dequeue();
                    if (i == 0)
                    {
                        c.Name = Scene.UniqueName(obj.Name, obj.ParentId);
                        copies.Add(c);
                    }
                    Scene.Add(c, c.ParentId, insertAt++);
                }
            }
            SetSelection(copies);
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
    }

    /// <summary>Objects with everything in them as a text for the clipboard, or null when there are none.</summary>
    public (string Text, IReadOnlyList<GameObject> Roots)? CopyText(IEnumerable<GameObject> objects) =>
        Roots(objects) is { Count: > 0 } roots ? (ObjectClip.Write(Scene, roots, _serializer), roots) : null;

    /// <summary>True when the objects, or what is in them, have parts that could not be read. A copy doesn't have those, so cutting would lose them.</summary>
    public bool HasDamageIn(IEnumerable<GameObject> objects) => SceneSerializer.HasDamage(Scene.WithDescendants(Roots(objects)));

    /// <summary>The objects in a clipboard text, or null when it has none that can be used.</summary>
    public ObjectClip? ReadObjects(string? text) => ObjectClip.Read(text, _serializer);

    /// <param name="Objects">The pasted objects that are at the top.</param>
    /// <param name="Problems">What doesn't work in this project or scene, in words.</param>
    public sealed record Pasted(IReadOnlyList<GameObject> Objects, IReadOnlyList<string> Problems);

    /// <summary>Adds copied objects as one undo step and selects them. See <see cref="ObjectClip.AddTo"/> for where they go.</summary>
    public Pasted Paste(ObjectClip clip, GameObject? inside = null)
    {
        if (inside?.Scene != Scene) inside = null;
        var problems = clip.Unreadable.Select(u => $"A part of the pasted objects doesn't work here. {u}").ToList();
        List<GameObject> added = [];
        Execute($"Paste {(clip.Count == 1 ? "object" : "objects")}", () =>
        {
            added = clip.AddTo(Scene, _serializer, inside, out int lost);
            if (lost > 0) problems.Add($"{lost} link(s) to objects that are not in this scene were emptied. Choose other objects in the Inspector.");
            var all = Scene.WithDescendants(added);
            bool sameProject = clip.SceneId == Scene.Id || Project.FindScene(clip.SceneId) is not null;
            // Part of a prefab copy without its top object, or a copy of a prefab of another project: ordinary objects here.
            foreach (var o in all.Where(o => o.Prefab is not null).ToList())
                if (sameProject || Prefabs.Get(o.Prefab!.PrefabId) is not null ? PrefabSync.InstanceRootOf(o, Prefabs) is null : true) o.Prefab = null;
            int missing = sameProject ? 0 : ObjectClip.FilesOf(all, _serializer).Count(id => Project.Assets.Get(id) is null);
            if (missing > 0) problems.Add($"{missing} picture(s), sound(s), script(s) or other file(s) of the pasted objects are not in this project. Import them, or choose others in the Inspector.");
            SetSelection(added);
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
        return new(added, problems);
    }

    public void SetParent(GameObject obj, string? parentId) => SetParent([obj], parentId);

    /// <summary>Moves objects under another one (or to the top level) as one undo step.</summary>
    public void SetParent(IEnumerable<GameObject> objects, string? parentId)
    {
        var roots = Roots(objects);
        if (roots.Count == 0) return;
        Execute($"Re-parent {Title(roots)}", () => { foreach (var o in roots) MoveUnder(o, parentId); }, ChangeSource.Hierarchy, structural: true);
    }

    private void MoveUnder(GameObject o, string? parentId)
    {
        // Positions of screen elements count from what they are in, so they need another one to stay in the same place on the screen.
        var window = Project.Settings.Window;
        float aspect = window is { Width: > 0, Height: > 0 } ? (float)window.Width / window.Height : 16f / 9;
        var element = o.GetComponent<UI.UiElement>();
        var before = element is null ? null : UI.UiLayout.Compute(Scene, aspect).Find(o);
        Scene.SetParent(o.Id, parentId);
        if (before is not null && UI.UiLayout.Compute(Scene, aspect).Find(o) is { } after) UiDesigner.UiEdits.Place(element!, after.Rect, before.Rect);
    }

    // ------------------------------------------------------------------------------------------------- prefabs

    /// <summary>The parts of prefab copies, as they are in a snapshot that was just taken, each with the top object of its copy.</summary>
    private Dictionary<GameObject, (ObjectSnapshot Was, GameObject? Root)>? LinkedObjects(SceneSnapshot now)
    {
        Dictionary<GameObject, (ObjectSnapshot, GameObject?)>? result = null;
        for (int i = 0; i < now.Objects.Count; i++)
            if (Scene.Objects[i] is { Prefab: not null } o) (result ??= [])[o] = (now.Objects[i], PrefabSync.InstanceRootOf(o, Prefabs));
        return result;
    }

    /// <summary>Marks what an edit changed on prefab copies as changes of those copies, so prefab updates keep them.</summary>
    private void RecordPrefabChanges(Dictionary<GameObject, (ObjectSnapshot Was, GameObject? Root)>? before)
    {
        var roots = new HashSet<GameObject>();
        SceneSnapshot? now = null;
        for (int i = 0; i < Scene.Objects.Count; i++)
        {
            var o = Scene.Objects[i];
            if (o.Prefab is null) continue;
            if (before is not null && before.TryGetValue(o, out var b) && b.Was.SameAs((now ??= Snapshot()).Objects[i])) continue;
            if (PrefabSync.InstanceRootOf(o, Prefabs) is { } r) roots.Add(r);
        }
        if (before is not null)
            foreach (var (o, (_, root)) in before)
                if (o.Scene != Scene && root?.Scene == Scene) roots.Add(root); // a part of a copy was deleted
        if (roots.Count > 0) PrefabSync.RecordOverrides(Scene, Prefabs, roots);
    }

    private static void RestoreFiles(IReadOnlyList<FileChange>? files, bool before)
    {
        if (files is null) return;
        foreach (var f in before ? files.Reverse() : files)
        {
            var content = before ? f.Before : f.After;
            try
            {
                if (content is null) { if (File.Exists(f.FullPath)) File.Delete(f.FullPath); }
                else SafeFile.WriteAllText(f.FullPath, content);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("editor", $"Could not put back {Path.GetFileName(f.FullPath)}: {ex.Message}");
            }
        }
    }

    private void ReloadPrefabLibrary() => Prefabs = PrefabLibrary.Load(Project.RootPath, new IssueList(), Project.ScriptComponentNames);

    /// <summary>Saves a prefab file as part of the current edit, so undo puts the old file back.</summary>
    private void SavePrefab(Prefab prefab)
    {
        string? full = prefab.RelativePath is { } rel ? Project.FullPath(rel) : null;
        var old = full is not null && File.Exists(full) ? File.ReadAllText(full) : null;
        try { Prefabs.Save(prefab, Project); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReloadPrefabLibrary(); // the prefab in memory may already be changed; take it from disk again
            throw new InvalidOperationException($"Could not save prefab '{prefab.Name}': {ex.Message}");
        }
        full = Project.FullPath(prefab.RelativePath!);
        (_fileChanges ??= []).Add(new FileChange(full, old, File.ReadAllText(full)));
    }

    /// <summary>A prefab name that no other prefab has ("Enemy", "Enemy 2", ...).</summary>
    public string UniquePrefabName(string name)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Prefab" : name.Trim();
        bool Taken(string n) => Prefabs.All.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++) if (!Taken($"{name} {i}")) return $"{name} {i}";
    }

    /// <summary>Makes a prefab from the object and its children (saved in Prefabs/) and turns them into a copy of it.</summary>
    public Prefab? MakePrefab(GameObject obj)
    {
        Prefab? made = null;
        Execute($"Make prefab {obj.Name}", () =>
        {
            made = PrefabSync.CreateFrom(Scene, obj, UniquePrefabName(obj.Name));
            SavePrefab(made);
        }, ChangeSource.Hierarchy, structural: true);
        if (made?.RelativePath is { } rel) Log.Info("editor", $"Made prefab '{made.Name}' ({rel}). Copies of it change when you change it.");
        return made?.RelativePath is null ? null : made;
    }

    /// <summary>Adds a copy of a prefab, at a world position (or where the prefab was made) and selects it.</summary>
    public GameObject? PlacePrefab(Prefab prefab, System.Numerics.Vector2? at, string? parentId = null)
    {
        GameObject? top = null;
        Execute($"Add {prefab.Name}", () =>
        {
            top = PrefabSync.Instantiate(prefab, Scene, parentId, at);
            if (top is not null) SetSelection([top]);
        }, structural: true);
        SelectionChanged?.Invoke(Selected);
        return top;
    }

    /// <summary>The prefab an object's copy comes from, with the copy's top object; null when it is not a copy or the prefab is gone.</summary>
    public (Prefab Prefab, GameObject Root)? PrefabOf(GameObject obj)
    {
        if (obj.Prefab is null || PrefabSync.InstanceRootOf(obj, Prefabs) is not { } root || Prefabs.Get(root.Prefab!.PrefabId) is not { } prefab) return null;
        return (prefab, root);
    }

    /// <summary>Writes the copy's changes into its prefab file and updates the other copies in this scene.</summary>
    public void ApplyToPrefab(GameObject obj)
    {
        if (PrefabOf(obj) is not var (prefab, root)) return;
        int others = 0;
        Execute($"Apply {root.Name} to prefab {prefab.Name}", () =>
        {
            PrefabSync.ApplyToPrefab(Scene, root, prefab);
            SavePrefab(prefab);
            others = PrefabSync.UpdateInstances(Scene, Prefabs, new IssueList(), prefab.Id);
        }, structural: true);
        Log.Info("editor", $"Saved prefab '{prefab.Name}'. {others} other cop{(others == 1 ? "y" : "ies")} in this scene changed; other scenes change when they are opened.");
    }

    /// <summary>Removes the copy's own changes so it matches its prefab again.</summary>
    public void RevertToPrefab(GameObject obj)
    {
        if (PrefabOf(obj) is not var (prefab, root)) return;
        Execute($"Revert {root.Name} to prefab", () => PrefabSync.Revert(Scene, root, prefab), structural: true);
    }

    /// <summary>Turns a copy into ordinary objects that no longer follow their prefab.</summary>
    public void UnlinkFromPrefab(GameObject obj)
    {
        var root = PrefabSync.InstanceRootOf(obj, Prefabs);
        if (root is null) return;
        Execute($"Unlink {root.Name} from prefab", () => PrefabSync.Unlink(Scene, root), structural: true);
    }

    /// <summary>
    /// Reads Prefabs/ again after files changed outside an edit (asset browser, another program) and brings this scene's
    /// copies up to date as one undo step.
    /// </summary>
    public void ReloadPrefabs()
    {
        ReloadPrefabLibrary();
        if (Scene.Objects.Any(o => o.Prefab is not null))
            Execute("Update prefab copies", () => PrefabSync.UpdateInstances(Scene, Prefabs, new IssueList()), structural: true);
        PrefabFilesChanged?.Invoke();
    }
}

/// <summary>One undoable change, stored as what was there before and after it (simple and always consistent): a text or a <see cref="SceneSnapshot"/>.</summary>
public sealed record UndoStep<T>(string Description, T Before, T After, IReadOnlyList<string>? SelectedBefore = null, IReadOnlyList<string>? SelectedAfter = null,
    IReadOnlyList<FileChange>? Files = null);

/// <summary>A project file an undoable edit wrote (e.g. a prefab). Null content means the file did not exist.</summary>
public sealed record FileChange(string FullPath, string? Before, string? After);

/// <summary>Bounded undo/redo history with coalescing of rapid repeated edits.</summary>
public sealed class UndoStack<T>
{
    private readonly List<UndoStep<T>> _undo = [];
    private readonly Stack<UndoStep<T>> _redo = new();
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
    public void Push(UndoStep<T> step, string? coalesceKey, bool ignoreTime = false)
    {
        _redo.Clear();
        var now = DateTime.UtcNow;
        if (coalesceKey is not null && coalesceKey == _lastKey && _undo.Count > 0 && (ignoreTime || now - _lastTime < TimeSpan.FromSeconds(1.5)))
            _undo[^1] = _undo[^1] with { After = step.After, SelectedAfter = step.SelectedAfter };
        else
        {
            _undo.Add(step);
            if (_undo.Count > Capacity) _undo.RemoveAt(0);
        }
        _lastKey = coalesceKey;
        _lastTime = now;
    }

    public UndoStep<T>? Undo()
    {
        if (_undo.Count == 0) return null;
        var s = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Push(s);
        _lastKey = null;
        return s;
    }

    public UndoStep<T>? Redo()
    {
        if (_redo.Count == 0) return null;
        var s = _redo.Pop();
        _undo.Add(s);
        _lastKey = null;
        return s;
    }
}
