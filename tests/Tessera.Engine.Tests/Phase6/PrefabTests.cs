using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Prefabs;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class PrefabTests
{
    /// <summary>An "Enemy" with a sprite and a child "Eye" that has a sprite too, placed at (5, 2).</summary>
    private static (Scene Scene, GameObject Enemy, GameObject Eye) EnemyScene()
    {
        var scene = new Scene("Level");
        var enemy = scene.CreateObject("Enemy");
        enemy.Transform!.Position = new Vector3(5, 2, 0);
        enemy.AddComponent(new SpriteRenderer { Color = Color.FromBytes(200, 40, 40) });
        var eye = scene.CreateObject("Eye", enemy.Id);
        eye.AddComponent(new SpriteRenderer { Size = new Vector2(0.2f, 0.2f) });
        return (scene, enemy, eye);
    }

    private static PrefabLibrary Library(params Prefab[] prefabs)
    {
        var lib = new PrefabLibrary();
        foreach (var p in prefabs) lib.Put(p);
        return lib;
    }

    [Fact]
    public void MakePrefab_CopiesTheObjectAndChildren_AndLinksThem()
    {
        var (scene, enemy, eye) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);

        Assert.Equal("Enemy", prefab.Name);
        Assert.Equal(2, prefab.Content.Objects.Count);
        Assert.Equal(Vector3.Zero, prefab.Root!.Transform!.Position); // the prefab sits at 0; the copy keeps its place
        Assert.Equal(new Vector3(5, 2, 0), enemy.Transform!.Position);
        Assert.NotEqual(enemy.Id, prefab.Root.Id);
        Assert.Equal(prefab.Id, enemy.Prefab!.PrefabId);
        Assert.Equal(prefab.Root.Id, enemy.Prefab.ObjectId);
        Assert.Equal(prefab.Content.GetChildren(prefab.Root.Id).Single().Id, eye.Prefab!.ObjectId);
        Assert.True(PrefabSync.IsInstanceRoot(enemy, Library(prefab)));
        Assert.False(PrefabSync.IsInstanceRoot(eye, Library(prefab)));
        Assert.Equal(0, PrefabSync.CountChanges(scene, enemy));
    }

    [Fact]
    public void PrefabFile_RoundTrips_AndSceneKeepsLinks()
    {
        var (scene, enemy, _) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        enemy.Prefab!.Overrides.Add("SpriteRenderer.color");

        var issues = new IssueList();
        var back = Prefab.Deserialize(prefab.Serialize(), issues)!;
        Assertions.NoErrors(issues.Items);
        Assert.Equal(prefab.Id, back.Id);
        Assert.Equal(prefab.Serialize(), back.Serialize());

        var json = new SceneSerializer().Serialize(scene);
        var reloaded = new SceneSerializer().Deserialize(json, issues)!;
        Assertions.NoErrors(issues.Items);
        var link = reloaded.Find(enemy.Id)!.Prefab!;
        Assert.Equal(prefab.Id, link.PrefabId);
        Assert.Contains("SpriteRenderer.color", link.Overrides);
    }

    [Fact]
    public void BrokenPrefabFiles_AreReported()
    {
        var issues = new IssueList();
        Assert.Null(Prefab.Deserialize("""{ "formatVersion": 1, "objects": [] }""", issues));
        Assertions.HasIssue(issues.Items, IssueCodes.MissingField);

        issues = new IssueList();
        var two = Prefab.Deserialize("""
            { "formatVersion": 1, "id": "p", "name": "P", "objects": [
              { "id": "a", "name": "A", "components": [ { "type": "Transform" } ] },
              { "id": "b", "name": "B", "components": [ { "type": "Transform" } ] } ] }
            """, issues)!;
        Assertions.HasIssue(issues.Items, PrefabIssueCodes.PrefabStructure);
        Assert.Equal("A", two.Root!.Name);

        issues = new IssueList();
        var link = new SceneSerializer().Deserialize("""
            { "formatVersion": 1, "id": "s", "name": "S", "objects": [
              { "id": "a", "name": "A", "prefab": "nope", "components": [ { "type": "Transform" } ] } ] }
            """, issues)!;
        Assertions.HasIssue(issues.Items, IssueCodes.WrongType);
        Assert.Null(link.Find("a")!.Prefab); // the object still loads, as a normal object
    }

    [Fact]
    public void Instantiate_MakesALinkedCopy_WithNewIds_AtThePosition()
    {
        var (scene, enemy, _) = EnemyScene();
        var follow = enemy.AddComponent(new CameraFollow2D());
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        follow.Target = new EntityRef(scene.GetChildren(enemy.Id).Single().Id); // points at its own child
        PrefabSync.ApplyToPrefab(scene, enemy, prefab);

        var copy = PrefabSync.Instantiate(prefab, scene, null, new Vector2(-3, 7))!;
        Assert.Equal("Enemy (1)", copy.Name);
        Assert.Equal(new Vector3(-3, 7, 0), copy.Transform!.Position);
        var copyEye = scene.GetChildren(copy.Id).Single();
        Assert.Equal(copyEye.Id, copy.GetComponent<CameraFollow2D>()!.Target.Id); // refers to its own child, not the original's
        Assert.Equal(new Vector2(0.2f, 0.2f), copyEye.GetComponent<SpriteRenderer>()!.Size);
        Assert.Equal(4, scene.Objects.Count);
        Assert.Equal(2, PrefabSync.InstanceRoots(scene, Library(prefab)).Count);
    }

    [Fact]
    public void ChangingThePrefab_ChangesEveryCopy_ButKeepsWhatACopyChanged()
    {
        var (scene, enemy, _) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        var second = PrefabSync.Instantiate(prefab, scene, null, new Vector2(10, 0))!;
        var lib = Library(prefab);

        // The second copy is made bigger and moved: both are changes of that copy only.
        second.GetComponent<SpriteRenderer>()!.Size = new Vector2(3, 3);
        second.Transform!.Position = new Vector3(11, 1, 0);
        Assert.True(PrefabSync.RecordOverrides(scene, lib));
        Assert.Contains("SpriteRenderer.size", second.Prefab!.Overrides);
        Assert.DoesNotContain("Transform.position", second.Prefab.Overrides); // the top object owns its position anyway

        // Now the prefab turns blue and bigger.
        var sr = prefab.Root!.GetComponent<SpriteRenderer>()!;
        sr.Color = Color.FromBytes(40, 40, 200);
        sr.Size = new Vector2(2, 2);
        Assert.Equal(2, PrefabSync.UpdateInstances(scene, lib, new IssueList()));

        Assert.Equal(Color.FromBytes(40, 40, 200), enemy.GetComponent<SpriteRenderer>()!.Color);
        Assert.Equal(new Vector2(2, 2), enemy.GetComponent<SpriteRenderer>()!.Size);
        Assert.Equal(Color.FromBytes(40, 40, 200), second.GetComponent<SpriteRenderer>()!.Color);
        Assert.Equal(new Vector2(3, 3), second.GetComponent<SpriteRenderer>()!.Size); // kept
        Assert.Equal(new Vector3(11, 1, 0), second.Transform.Position);                // kept
        Assert.Equal(new Vector3(5, 2, 0), enemy.Transform!.Position);
        Assert.Equal(0, PrefabSync.UpdateInstances(scene, lib, new IssueList())); // nothing left to do
    }

    [Fact]
    public void NewAndRemovedPartsOfThePrefab_ReachTheCopies_UserObjectsStay()
    {
        var (scene, enemy, eye) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        var lib = Library(prefab);
        var hat = scene.CreateObject("Hat", eye.Id); // added by the user under a part of the copy

        // The prefab gets a collider and a "Tail" child, and loses the "Eye".
        prefab.Root!.AddComponent(new Physics2D.BoxCollider2D());
        var tail = prefab.Content.CreateObject("Tail", prefab.Root.Id);
        prefab.Content.Remove(prefab.Content.GetChildren(prefab.Root.Id).Single(o => o.Name == "Eye").Id);
        PrefabSync.UpdateInstances(scene, lib, new IssueList());

        Assert.NotNull(enemy.GetComponent<Physics2D.BoxCollider2D>());
        Assert.Null(eye.Scene); // gone with the prefab
        var children = scene.GetChildren(enemy.Id).ToList();
        Assert.Contains(children, c => c.Name == "Tail" && c.Prefab!.ObjectId == tail.Id);
        Assert.Contains(children, c => c == hat); // moved up instead of deleted
        Assert.Null(hat.Prefab);

        // A component removed from the prefab goes away on the copy too.
        prefab.Root.RemoveComponent(prefab.Root.GetComponent<Physics2D.BoxCollider2D>()!);
        PrefabSync.UpdateInstances(scene, lib, new IssueList());
        Assert.Null(enemy.GetComponent<Physics2D.BoxCollider2D>());
    }

    [Fact]
    public void ComponentsAddedOrRemovedOnACopy_StaySo()
    {
        var (scene, enemy, eye) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        var lib = Library(prefab);

        var added = enemy.AddComponent(new Physics2D.Rigidbody2D());
        eye.RemoveComponent(eye.GetComponent<SpriteRenderer>()!);
        var childOfPrefab = prefab.Content.GetChildren(prefab.Root!.Id).Single();
        scene.Remove(eye.Id); // the eye is deleted from this copy
        PrefabSync.RecordOverrides(scene, lib);
        Assert.Contains(added.Id, enemy.Prefab!.Added);
        Assert.Contains("-object:" + childOfPrefab.Id, enemy.Prefab.Overrides);

        prefab.Root.GetComponent<SpriteRenderer>()!.FlipX = true;
        PrefabSync.UpdateInstances(scene, lib, new IssueList());
        Assert.Same(added, enemy.GetComponent<Physics2D.Rigidbody2D>()); // kept
        Assert.Empty(scene.GetChildren(enemy.Id));                        // not brought back
        Assert.True(enemy.GetComponent<SpriteRenderer>()!.FlipX);

        // Duplicating the copy keeps it a copy, and its added component stays "added".
        var dup = new SceneSerializer().CloneWithNewIds([enemy], scene).Single();
        Assert.Equal(prefab.Id, dup.Prefab!.PrefabId);
        Assert.Contains(dup.GetComponent<Physics2D.Rigidbody2D>()!.Id, dup.Prefab.Added);
    }

    [Fact]
    public void ApplyToPrefab_ThenOtherCopiesFollow_AndRevertUndoesChanges()
    {
        var (scene, enemy, _) = EnemyScene();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        var other = PrefabSync.Instantiate(prefab, scene, null, new Vector2(20, 0))!;
        var lib = Library(prefab);

        enemy.GetComponent<SpriteRenderer>()!.Color = Color.FromBytes(10, 200, 10);
        enemy.AddComponent(new Physics2D.BoxCollider2D());
        scene.CreateObject("Shield", enemy.Id);
        PrefabSync.RecordOverrides(scene, lib);
        Assert.True(PrefabSync.CountChanges(scene, enemy) >= 2);

        PrefabSync.ApplyToPrefab(scene, enemy, prefab);
        Assert.Equal(0, PrefabSync.CountChanges(scene, enemy));
        Assert.Equal(new Vector3(0, 0, 0), prefab.Root!.Transform!.Position); // the prefab keeps its own place
        Assert.Equal("Enemy", prefab.Root.Name);
        PrefabSync.UpdateInstances(scene, lib, new IssueList());
        Assert.Equal(Color.FromBytes(10, 200, 10), other.GetComponent<SpriteRenderer>()!.Color);
        Assert.NotNull(other.GetComponent<Physics2D.BoxCollider2D>());
        Assert.Contains(scene.GetChildren(other.Id), c => c.Name == "Shield");

        other.GetComponent<SpriteRenderer>()!.Color = Color.White;
        var extra = other.AddComponent(new Physics2D.Rigidbody2D());
        PrefabSync.RecordOverrides(scene, lib);
        PrefabSync.Revert(scene, other, prefab);
        Assert.Equal(Color.FromBytes(10, 200, 10), other.GetComponent<SpriteRenderer>()!.Color);
        Assert.Null(extra.GameObject);
        Assert.Equal(0, PrefabSync.CountChanges(scene, other));

        PrefabSync.Unlink(scene, other);
        Assert.All(scene.GetDescendants(other.Id).Prepend(other), o => Assert.Null(o.Prefab));
    }

    [Fact]
    public void ProjectScenes_FollowPrefabFiles_AndMissingPrefabsKeepTheObject()
    {
        using var tmp = new TempDir();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        var scene = project.LoadScene(project.Settings.StartupScene!, new IssueList())!;
        var (_, enemy, _) = AddEnemy(scene);
        var lib = new PrefabLibrary();
        var prefab = PrefabSync.CreateFrom(scene, enemy);
        var rel = lib.Save(prefab, project);
        Assert.Equal("Prefabs/Enemy.prefab.json", rel);
        project.SaveScene(scene);

        // The prefab file changes after the scene was saved: loading the scene brings the change in.
        prefab.Root!.GetComponent<SpriteRenderer>()!.Color = Color.FromBytes(1, 2, 3);
        lib.Save(prefab, project);
        var issues = new IssueList();
        var loaded = project.LoadScene(scene.Id, issues)!;
        Assert.Equal(Color.FromBytes(1, 2, 3), loaded.Find(enemy.Id)!.GetComponent<SpriteRenderer>()!.Color);

        // The project indexes prefabs as assets and validates them; a broken component inside is reported with the file.
        project.Assets.Refresh(new IssueList(), createMissingMeta: false);
        Assert.Equal(AssetType.Prefab, project.Assets.Get(prefab.Id)!.Type);
        File.WriteAllText(project.FullPath(rel), File.ReadAllText(project.FullPath(rel)).Replace("\"SpriteRenderer\"", "\"SpritRenderer\""));
        var report = ProjectValidator.Validate(project.RootPath);
        var bad = Assertions.HasIssue(report.Issues, IssueCodes.UnknownComponent);
        Assert.Equal(rel, bad.File);

        // Without the prefab file the scene still loads, the copy is kept, and a warning says why.
        File.Delete(project.FullPath(rel));
        issues = new IssueList();
        var orphan = project.LoadScene(scene.Id, issues)!;
        Assert.Equal(Color.FromBytes(200, 40, 40), orphan.Find(enemy.Id)!.GetComponent<SpriteRenderer>()!.Color);
        Assert.NotNull(orphan.Find(enemy.Id)!.Prefab);
        Assertions.HasIssue(issues.Items, PrefabIssueCodes.PrefabMissing);
    }

    private static (Scene, GameObject, GameObject) AddEnemy(Scene scene)
    {
        var enemy = scene.CreateObject("Enemy");
        enemy.Transform!.Position = new Vector3(5, 2, 0);
        enemy.AddComponent(new SpriteRenderer { Color = Color.FromBytes(200, 40, 40) });
        var eye = scene.CreateObject("Eye", enemy.Id);
        eye.AddComponent(new SpriteRenderer());
        return (scene, enemy, eye);
    }

    [Fact]
    public void AddPrefabBlock_SpawnsACopyThatRunsItsStartScripts()
    {
        var h = new BlockHarness();
        h.Spawn("Spawner", BlockHarness.Script("""
            [ { "block": "scene.spawnPrefab", "inputs": { "prefab": "bullet", "x": 4, "y": -1 } },
              { "block": "scene.spawnPrefab", "inputs": { "prefab": "No Such Thing", "x": 0, "y": 0 } } ]
            """, id: "spawner"));
        // The prefab is a "Bullet" whose own script moves it right by 1 when the game starts.
        var (template, _) = h.Spawn("Bullet", BlockHarness.Script("""[ { "block": "movement.changeX", "inputs": { "dx": 1 } } ]""", id: "mover"));
        var prefab = PrefabSync.CreateFrom(h.Scene, template);
        h.Scene.Remove(template.Id);
        h.Services.Register(Library(prefab));

        h.Frames(3);
        var bullet = Assert.Single(h.Scene.Objects, o => o.Name.StartsWith("Bullet"));
        Assert.Equal(prefab.Id, bullet.Prefab!.PrefabId);
        Assert.Equal(5, bullet.Transform!.Position.X, 3); // placed at x=4, then its start script moved it by 1
        Assert.Equal(-1, bullet.Transform.Position.Y, 3);
    }
}
