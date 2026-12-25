using System.Numerics;
using Avalonia.Headless.XUnit;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;

namespace Tessera.Editor.Tests;

/// <summary>Undo and redo give exactly the scene that was there, and cost little in a big one.</summary>
public sealed class SessionHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-history-" + Guid.NewGuid().ToString("N"));
    private EditorSession _session = null!;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Text => new SceneSerializer().Serialize(_session.Scene);

    private void Open(int objects)
    {
        var scene = new Scene("Main");
        for (int i = 0; i < objects; i++)
        {
            var o = new GameObject($"Object {i}");
            o.AddComponent(new Transform { Position = new Vector3(i % 40, i / 40, 0) });
            o.AddComponent(new SpriteRenderer());
            scene.Add(o, i % 10 == 1 ? scene.Objects[i - 1].Id : null);
        }
        _session = new EditorSession(ProjectCreator.Create(_dir, "Game", "blank"), scene);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ManyEdits_WithPrefabsAndDrags_UndoAndRedoExactly(int seed)
    {
        Open(12);
        var random = new Random(seed);
        var prefab = _session.MakePrefab(_session.Scene.Objects[0])!;
        var saved = "";
        var texts = new List<string> { Text }; // of the moments that undo and redo go through
        int at = 0;
        var descriptions = 0;
        void Check()
        {
            Assert.Equal(texts[at], Text);
            Assert.Equal(Text != saved, _session.IsDirty);
            Assert.All(_session.Selection, o => Assert.Same(_session.Scene, o.Scene));
        }
        for (int step = 0; step < 150; step++)
        {
            var all = _session.Scene.Objects;
            GameObject Any() => all[random.Next(all.Count)];
            void Nudge(GameObject o) => o.Transform!.Position += new Vector3(0.25f, -0.5f, 0);
            bool walked = false;
            switch (random.Next(12))
            {
                case 0: if (all.Count > 8) _session.Delete(Any()); break;
                case 1: _session.Duplicate(Any()); break;
                case 2: _session.SetParent(Any(), random.Next(2) == 0 ? null : Any().Id); break; // some are refused halfway
                case 3: _session.PlacePrefab(prefab, new Vector2(step, 1)); break;
                case 4: { var o = Any(); _session.Execute("Move", () => Nudge(o)); break; }
                case 5:
                {
                    var o = Any();
                    _session.BeginBatch("Drag", ChangeSource.Viewport);
                    for (int i = 0; i < 4; i++) _session.ApplyInBatch(() => Nudge(o));
                    if (random.Next(3) == 0) _session.CancelBatch(); else _session.EndBatch();
                    break;
                }
                case 6: { var o = Any(); _session.Execute("Fail", () => { Nudge(o); _session.Scene.Remove(o.Id); throw new InvalidOperationException("no"); }); break; }
                case 7: { var o = Any(); _session.Execute("Order", () => _session.Scene.MoveInOrder(o.Id, random.Next(all.Count)), structural: true); break; }
                case 8: _session.Select([Any(), Any()]); break;
                case 9: _session.Save(); saved = Text; break;
                case 10: if (at > 0) { _session.Undo(); at--; } walked = true; break;
                case 11: if (at < texts.Count - 1) { _session.Redo(); at++; } walked = true; break;
            }
            if (!walked && Text != texts[at])
            {
                texts.RemoveRange(at + 1, texts.Count - at - 1);
                texts.Add(Text);
                at++;
                descriptions++;
            }
            Check();
        }
        Assert.True(descriptions > 40);
        while (at > 0) { _session.Undo(); at--; Check(); }
        while (at < texts.Count - 1) { _session.Redo(); at++; Check(); }
        Assert.False(_session.CanRedo);
    }

    [AvaloniaFact]
    public void InABigScene_AnEditOnlyTouchesWhatItChanges()
    {
        Open(5000);
        bool dirty = false;
        _session.StateChanged += () => dirty = _session.IsDirty; // as the window does
        var o = _session.Scene.Objects[2500];
        var original = Text;
        var others = _session.Scene.Objects.Where(x => x != o).ToList();
        void Little(string what, Action action)
        {
            action(); // the first time also prepares code
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            // Writing the scene once makes about 80 MB of garbage; it was three times for an edit. The same on every computer.
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20_000_000, what);
        }
        Little("move", () => { var x = _session.Scene.Find(o.Id)!; _session.Execute("Move", () => x.Transform!.Position += Vector3.One); });
        Assert.True(dirty);
        var moved = Text;
        Little("undo", _session.Undo);
        Assert.False(dirty);
        Assert.Equal(original, Text);
        Little("redo", _session.Redo); // the second one finds nothing, which must be cheap too
        Assert.Equal(moved, Text);
        Little("drag", () =>
        {
            var x = _session.Scene.Find(o.Id)!;
            _session.BeginBatch("Drag", ChangeSource.Viewport);
            for (int i = 0; i < 50; i++) _session.ApplyInBatch(() => x.Transform!.Position += Vector3.One);
            _session.EndBatch();
        });
        Assert.All(others, x => Assert.Same(x, _session.Scene.Find(x.Id)));

        // The history shares what is the same: a hundred steps used to keep over a gigabyte.
        long memory = GC.GetTotalMemory(true);
        for (int i = 0; i < 100; i++) { var x = _session.Scene.Objects[i * 7]; _session.Execute("Move", () => x.Transform!.Position += Vector3.One); }
        Assert.InRange(GC.GetTotalMemory(true) - memory, 0, 30_000_000);
        for (int i = 0; i < 100; i++) _session.Undo();
        for (int i = 0; i < 2; i++) _session.Undo();
        Assert.Equal(moved, Text);
    }
}
