using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Prefabs;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Tilemaps;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Workflows;

/// <summary>Snapshots for undo must always give what writing and reading the whole scene gives, without doing it.</summary>
public class SceneRecorderTests
{
    private readonly SceneSerializer _serializer = new();

    private Scene Read(string text) => _serializer.Deserialize(text, new IssueList())!;

    private static GameObject Object(string name, params Component[] components)
    {
        var o = new GameObject(name);
        o.AddComponent(new Transform());
        foreach (var c in components) o.AddComponent(c);
        return o;
    }

    private static object? Other(PropertyDescriptor p, object? value) => p.Kind switch
    {
        PropertyKind.Float => value is double d ? (object)(d + 0.25) : (float)value! + 0.25f,
        PropertyKind.Int => (int)value! + 1,
        PropertyKind.Bool => !(bool)value!,
        PropertyKind.String => value + "x",
        PropertyKind.Vector2 => (Vector2)value! + new Vector2(0, 0.5f),
        PropertyKind.Vector3 => (Vector3)value! + new Vector3(0, 0, 0.5f),
        PropertyKind.Color => value is Color { R: > 0.5f } ? new Color(0.2f, 0.4f, 0.6f) : new Color(1, 0.4f, 0.6f),
        PropertyKind.Asset => new AssetRef("other"),
        PropertyKind.Entity => new EntityRef("other"),
        PropertyKind.Enum => Enum.GetValues(p.ClrType).Cast<object>().First(v => !v.Equals(value)),
        PropertyKind.IntList => ((int[]?)value ?? []).Append(3).ToArray(),
        PropertyKind.PointList => ((Vector2[]?)value ?? []).Append(new Vector2(3, 4)).ToArray(),
        PropertyKind.EffectValues => ((EffectValues?)value ?? EffectValues.None).With("size", EffectValue.Of(2)),
        PropertyKind.ScriptValues => ((ScriptValues?)value ?? ScriptValues.None).With("health", BlockValue.Number(30)),
        _ => throw new NotSupportedException($"{p.Kind}: say here what another value is"),
    };

    [Fact]
    public void EveryPropertyOfEveryComponent_IsNoticed_AndPutBack()
    {
        foreach (var type in ComponentRegistry.Default.All.Where(t => t.ClrType.Assembly == typeof(Scene).Assembly))
        {
            var scene = new Scene();
            scene.Add(Object("Same"));
            var o = type.ClrType == typeof(Transform) ? Object("It") : Object("It", type.Create());
            scene.Add(o);
            var recorder = new SceneRecorder(_serializer);
            foreach (var p in type.Properties)
            {
                var c = scene.Find(o.Id)!.Components[^1];
                var before = recorder.Take(scene);
                var text = _serializer.Serialize(scene);
                p.SetValue(c, Other(p, p.GetValue(c)));
                if (_serializer.Serialize(scene) == text) continue; // a value the component doesn't accept
                var after = recorder.Take(scene);
                Assert.False(before.SameAs(after), $"{type.Name}.{p.Name}");
                var changed = _serializer.Serialize(scene);
                scene = recorder.Restore(before, scene, new IssueList())!;
                Assert.Equal(text, _serializer.Serialize(scene));
                scene = recorder.Restore(after, scene, new IssueList())!;
                Assert.Equal(changed, _serializer.Serialize(scene));
            }
        }
    }

    [Fact]
    public void ChangesThatAreEasyToMiss_AreNoticed()
    {
        var map = new Tilemap { Columns = 2, Tiles = [1, 2, 3, 4] };
        var scene = new Scene();
        var o = Object("It", map);
        o.Prefab = new PrefabLink("prefab", "top");
        scene.Add(o);
        scene.Add(Object("Other"));
        var recorder = new SceneRecorder(_serializer);
        void Noticed(Action change)
        {
            var before = recorder.Take(scene);
            var text = _serializer.Serialize(scene);
            Assert.Same(before, recorder.Take(scene));
            change();
            Assert.NotEqual(text, _serializer.Serialize(scene));
            Assert.False(before.SameAs(recorder.Take(scene)));
        }
        o.Transform!.Position = new Vector3(0, 0, 0);
        Noticed(() => o.Transform.Position = new Vector3(-0f, 0, 0)); // equal, but written as -0
        Noticed(() => map.Tiles[2] = 9); // in place
        Noticed(() => o.Prefab.Overrides.Add("name"));
        Noticed(() => o.Prefab.Added.Add("name"));
        Noticed(() => o.Prefab.ObjectId = "other");
        Noticed(() => o.Prefab = null);
        Noticed(() => o.Active = false);
        Noticed(() => o.Tag = "Enemy");
        Noticed(() => scene.SetParent(o.Id, scene.Objects[1].Id));
        Noticed(() => scene.MoveInOrder(o.Id, 1));
        Noticed(() => o.MoveComponent(map, 0));
        Noticed(() => o.RemoveComponent(map));
        Noticed(() => scene.Name = "New");
        Noticed(() => scene.Dimension = SceneDimension.ThreeD);
        Noticed(() => scene.Remove(o.Id));
    }

    [Fact]
    public void OnlyWhatChanged_IsMadeAgain()
    {
        var scene = new Scene();
        for (int i = 0; i < 20; i++) scene.Add(Object($"Object {i}"));
        var all = scene.Objects.ToList();
        var recorder = new SceneRecorder(_serializer);
        var before = recorder.Take(scene);
        all[7].Name = "Changed";
        scene.Remove(all[3].Id);
        var after = recorder.Take(scene);
        Assert.Equal(18, after.Objects.Count(o => before.Objects.Contains(o)));

        var back = recorder.Restore(before, scene, new IssueList())!;
        Assert.NotSame(scene, back);
        Assert.Equal(all.Select(o => o.Id), back.Objects.Select(o => o.Id));
        Assert.Equal([3, 7], Enumerable.Range(0, 20).Where(i => !ReferenceEquals(all[i], back.Objects[i])));
        Assert.All(back.Objects, o => Assert.Same(back, o.Scene));
        Assert.Same(before, recorder.Take(back));
        Assert.Equal("Object 7", back.Find(all[7].Id)!.Name);
        Assert.Same(back.Objects[7], back.FindByName("Object 7"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"_note\": \"mine\", ")] // notes are kept
    [InlineData("\"nonsense\": 5, ")] // damage
    public void ManyRandomChanges_GiveTheSameAsWritingAndReadingAllOfIt(string extra)
    {
        var scene = Read($$"""
            { "formatVersion": 1, "id": "scene", "name": "Scene", "dimension": "2D", {{extra}}"objects": [
              { "id": "a", "name": "A", {{extra}}"components": [{ "type": "Transform", "id": "ta", {{extra}}"position": [1, 2, 3] }] },
              { "id": "b", "name": "B", "parent": "a", "components": [{ "type": "Transform", "id": "tb" }, { "type": "FromAScript", "id": "sb", "speed": 5 }] },
              { "id": "c", "name": "Ünï \"C\"", "components": [{ "type": "Transform", "id": "tc" }, { "type": "SpriteRenderer", "id": "rc" }] }
            ] }
            """);
        var random = new Random(11);
        var recorder = new SceneRecorder(_serializer);
        var seen = new List<(SceneSnapshot Snapshot, string Text)>();
        for (int step = 0; step < 400; step++)
        {
            var o = scene.Objects.Count == 0 ? null : scene.Objects[random.Next(scene.Objects.Count)];
            switch (random.Next(8))
            {
                case 0: scene.Add(Object($"New {step}", new SpriteRenderer()), random.Next(2) == 0 ? o?.Id : null, random.Next(scene.Objects.Count + 1)); break;
                case 1 when scene.Objects.Count > 6: scene.Remove(o!.Id); break;
                case 2 when o is not null: o.Name = $"Name {step}"; break;
                case 3 when o is not null: o.Transform!.Position += new Vector3(0.1f, 0, -0.3f); break;
                case 4 when o is not null: scene.MoveInOrder(o.Id, random.Next(scene.Objects.Count)); break;
                case 5 when o is not null:
                    var parent = scene.Objects[random.Next(scene.Objects.Count)];
                    if (!scene.IsSelfOrAncestor(o.Id, parent.Id)) scene.SetParent(o.Id, parent.Id);
                    break;
                case 6 when step == 300: SceneSerializer.RemoveDamage(scene); break;
                case 7 when seen.Count > 0: // undo or redo to any earlier moment
                    var (snapshot, text) = seen[random.Next(seen.Count)];
                    var expected = Read(text);
                    scene = recorder.Restore(snapshot, scene, new IssueList())!;
                    Assert.Equal(_serializer.Serialize(expected), _serializer.Serialize(scene));
                    Assert.Equal(expected.Objects.Select(x => (x.Id, x.ParentId, x.SourceIndex)), scene.Objects.Select(x => (x.Id, x.ParentId, x.SourceIndex)));
                    Assert.Equal(expected.Objects.SelectMany(x => x.Components).Select(c => (c.Id, c.SourceIndex)), scene.Objects.SelectMany(x => x.Components).Select(c => (c.Id, c.SourceIndex)));
                    Assert.All(scene.Objects, x => Assert.Same(scene, x.Scene));
                    break;
            }
            var now = (recorder.Take(scene), _serializer.Serialize(scene));
            foreach (var (snapshot, text) in seen.TakeLast(30)) Assert.Equal(text == now.Item2, snapshot.SameAs(now.Item1));
            seen.Add(now);
        }
    }
}
