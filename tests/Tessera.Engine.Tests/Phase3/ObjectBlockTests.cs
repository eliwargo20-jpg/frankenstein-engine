using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Physics2D;
using Tessera.Saving;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Tilemaps;
using Tessera.Validation;
using Tessera.VisualScripting;
using Xunit;

namespace Tessera.Engine.Tests.Phase3;

/// <summary>Blocks that games with many objects need: values and variables of other objects, messages with values, start values, tiles, camera, saving.</summary>
public class ObjectBlockTests
{
    private readonly BlockHarness _h = new();
    private int _next;

    /// <summary>An object with a script in the text form of the block language.</summary>
    private (GameObject Obj, VisualScript Script) Add(string name, string code, Vector2 at = default, string tag = "")
    {
        var read = BlockCode.Parse($"script \"{name}\"\n{code}");
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = $"s{++_next}";
        _h.Library.Add(read.Document);
        var compiled = _h.Library.GetCompiled(read.Document.Id)!;
        Assert.False(compiled.HasErrors, string.Join("\n", compiled.Issues));
        var o = _h.Scene.CreateObject(name);
        o.Tag = tag;
        o.Transform!.Position = new Vector3(at, 0);
        return (o, o.AddComponent(new VisualScript { Script = new AssetRef(read.Document.Id) }));
    }

    private static ScriptValues Values(string json) => ScriptValues.FromJson(JsonNode.Parse(json))!;

    // ---------------------------------------------------------------------------------------------- start values

    [Fact]
    public void SharedVariables_CanBeReadAndSetFromOutside_BeforeABlockTouchedThem()
    {
        var (_, game) = Add("Game", "scene var seed = 5\nglobal var coins = 3\nscene var names = [\"a\"]\nvar seen = 0\nwhen message(\"look\") { seen = seed + coins }");
        _h.Frames(1);
        Assert.Equal(5, game.GetVariable("seed").AsNumber());
        Assert.Equal(3, game.GetVariable("coins").AsNumber());
        Assert.True(game.SetVariable("seed", BlockValue.Number(20)));
        Assert.True(game.SetVariable("coins", BlockValue.Number(1)));
        Assert.False(game.SetVariable("names", BlockValue.Number(1)));
        game.GetVariable("names").AsList()!.Add(BlockValue.Text("b"));
        Assert.Equal("a, b", game.GetVariable("names").AsText());
        game.Broadcast("look");
        _h.Frames(2);
        Assert.Equal(21, game.GetVariable("seen").AsNumber());
    }

    [Fact]
    public void SetSize_MakesThePictureWiderOrHigher()
    {
        var (o, _) = Add("Beam", "when gameStarts { graphics.setSize(6, 0.25) }");
        var sprite = o.AddComponent(new SpriteRenderer());
        _h.Frames(1);
        Assert.Equal(new Vector2(6, 0.25f), sprite.Size);
    }

    [Fact]
    public void StartValues_ReplaceTheValueOfTheScript_ForOneObject()
    {
        var (_, bat) = Add("Bat", "var health = 10\nvar kind = \"none\"\nvar drops = [\"coin\"]\nvar speeds = {\"slow\": 1}\nwhen gameStarts { health += 1 }");
        var slime = _h.Scene.CreateObject("Slime").AddComponent(new VisualScript
        {
            Script = bat.Script, StartValues = Values("""{ "Health": 50, "kind": "slime", "drops": ["heart", "coin"], "speeds": { "fast": 9 } }"""),
        });
        _h.Frames(1);
        Assert.Equal(11, bat.GetVariable("health").AsNumber());
        Assert.Equal(51, slime.GetVariable("health").AsNumber());
        Assert.Equal("slime", slime.GetVariable("kind").AsText());
        Assert.Equal("heart, coin", slime.GetVariable("drops").AsText());
        Assert.Equal(9, slime.GetVariable("speeds").AsDictionary()!.Get("fast").AsNumber());
        slime.GetVariable("drops").AsList()!.Clear();
        Assert.Equal(2, slime.StartValues.Get("drops")!.Value.AsList()!.Count); // the object's own setting stays as it was
    }

    [Fact]
    public void StartValues_AreSavedWithTheScene_AndWrongOnesAreWarnings()
    {
        var scene = new Scene("S");
        var o = scene.CreateObject("Bat");
        o.AddComponent(new VisualScript { Script = new AssetRef("bat"), StartValues = Values("""{ "health": 5, "boss": true, "drops": ["a", 2] }""") });
        var json = new SceneSerializer().Serialize(scene);
        var issues = new IssueList();
        var back = new SceneSerializer().Deserialize(json, issues)!;
        Assert.Empty(issues.Items);
        Assert.Equal(o.GetComponent<VisualScript>()!.StartValues, back.Objects[0].GetComponent<VisualScript>()!.StartValues);

        new SceneSerializer().Deserialize(json.Replace("\"boss\": true", "\"boss\": [[1]]"), issues);
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.Message.Contains("startValues"));
    }

    // ---------------------------------------------------------------------------------------------- objects

    [Fact]
    public void ObjectsAreValues_WithVariablesThatOthersReadAndChange()
    {
        var (enemy, e) = Add("Enemy", "var health = 30\nvar words = [\"a\", \"b\"]", new(3, 4), "Enemy");
        var (_, s) = Add("Hero", """
            var target = ""
            var seen = 0
            var name = ""
            var far = 0
            var list = []
            when gameStarts {
                target = objects.nearest(tag: "enemy", position: vectors.myPosition(), distance: 6)
                objects.changeVariable(variable: "health", object: target, amount: -10)
                seen = objects.getVariable("health", target)
                name = objects.about("name", target)
                far = objects.nearest("Enemy", "100, 0", 6)
                objects.getList("words", target, list)
            }
            """);
        _h.Frames(1);
        Assert.Same(enemy, s.GetVariable("target").AsObject());
        Assert.Equal(20, e.GetVariable("health").AsNumber());
        Assert.Equal(20, s.GetVariable("seen").AsNumber());
        Assert.Equal("Enemy", s.GetVariable("name").AsText());
        Assert.False(s.GetVariable("far").AsBool());
        Assert.Equal("a, b", s.GetVariable("list").AsText());
    }

    [Fact]
    public void FindNear_Count_And_Delete_SkipSwitchedOffObjects()
    {
        for (int i = 0; i < 5; i++) Add($"E{i}", "var hits = 0", new(i, 0), "Enemy");
        _h.Scene.FindByName("E1")!.Active = false;
        var (_, s) = Add("Hero", """
            var near = []
            var all = []
            var one = 0
            var count = 0
            when gameStarts {
                count = objects.count("Enemy")
                objects.findNear(tag: "Enemy", distance: 2.5, position: "0, 0", list: near)
                objects.findAll("Enemy", all)
                for_each()
                wait 0.1
                objects.deleteAll("Enemy")
            }
            define for_each() instant {
                lists.forEach(one, near) body { objects.changeVariable("hits", one, 1) }
            }
            """);
        _h.Frames(1);
        Assert.Equal(4, s.GetVariable("count").AsNumber());
        Assert.Equal("E0, E2", s.GetVariable("near").AsText());
        Assert.Equal(5, s.GetVariable("all").AsList()!.Count);
        _h.Frames(10);
        Assert.NotNull(_h.Scene.FindByName("E1"));
        Assert.Single(_h.Scene.FindByTag("enemy"));
    }

    [Fact]
    public void ACopy_CanBeSetUp_BeforeItStarts_AndCopiesOfSwitchedOffObjectsAreOn()
    {
        var (template, _) = Add("Shot", "var speed = 1\nvar began = 0\nwhen createdAsCopy { began = speed }", tag: "Shot");
        template.Active = false;
        Add("Gun", """
            var shot = ""
            when gameStarts {
                scene.spawnCopy("Shot", 1, 2)
                shot = objects.lastCopy()
                objects.setVariable("speed", shot, 7)
                scene.spawnCopy("Shot", 3, 2)
            }
            """);
        _h.Frames(3);
        var copies = _h.Scene.FindByTag("Shot").Where(o => o.Active).ToList();
        Assert.Equal(["Shot (1)", "Shot (2)"], copies.Select(o => o.Name));
        Assert.Equal([7, 1], copies.Select(o => o.GetComponent<VisualScript>()!.GetVariable("began").AsNumber()));
        Assert.Equal(new Vector3(1, 2, 0), copies[0].Transform!.Position);
    }

    // ---------------------------------------------------------------------------------------------- messages

    [Fact]
    public void EveryMessageWithAValue_IsHeard_AlsoSeveralInOneFrame()
    {
        var (_, e) = Add("Enemy", "var health = 100\nvar from = \"\"\nwhen message(\"hurt\") {\n health -= events.messageValue()\n from = events.messageSender()\n}");
        var (other, _) = Add("Other", "var x = 0");
        var (hero, _) = Add("Hero", """
            when gameStarts {
                events.send("hurt", 10, "Enemy")
                events.send("hurt", 5, "Enemy")
                events.broadcastValue("hurt", 1)
            }
            """);
        _h.Frames(3);
        Assert.Equal(84, e.GetVariable("health").AsNumber());
        Assert.Same(hero, e.GetVariable("from").AsObject());
        Assert.Null(other.GetComponent<VisualScript>()!.GetVariable("x").AsObject());
    }

    [Fact]
    public void ScriptsThatKeepStartingEachOther_DoNotHangTheGame()
    {
        var (_, s) = Add("Loop", "var n = 0\nwhen gameStarts { broadcast_it() }\nwhen message(\"again\") {\n n += 1\n broadcast_it()\n}\ndefine broadcast_it() { events.broadcast(\"again\") }");
        _h.Frames(2);
        Assert.InRange(s.GetVariable("n").AsNumber(), 100, 5000);
    }

    [Fact]
    public void SeveralTouchesInOneFrame_AllCount()
    {
        _h.WithPhysics();
        var (hero, s) = Add("Hero", "var touched = 0\nvar who = []\nwhen triggerEnter(\"Coin\") {\n touched += 1\n lists.add(objects.touched(), who)\n}");
        hero.AddComponent(new Rigidbody2D { GravityScale = 0 });
        hero.AddComponent(new CircleCollider2D { Radius = 1 });
        for (int i = 0; i < 3; i++)
        {
            var coin = _h.Scene.CreateObject($"Coin{i}");
            coin.Tag = "Coin";
            coin.Transform!.Position = new(0.2f * i, 0, 0);
            coin.AddComponent(new CircleCollider2D { Radius = 0.2f, IsTrigger = true });
        }
        _h.Frames(5);
        Assert.Equal(3, s.GetVariable("touched").AsNumber());
        Assert.Equal(3, s.GetVariable("who").AsList()!.Items.Select(i => i.AsObject()).Distinct().Count());
    }

    [Fact]
    public void ADeletedObject_StopsListening()
    {
        var (o, _) = Add("Gone", "global var heard = 0\nwhen message(\"hi\") { heard += 1 }");
        Add("Stays", "global var heard = 0\nwhen message(\"hi\") { heard += 1 }");
        _h.Frames(1);
        _h.Scene.Remove(o.Id);
        _h.Frames(1);
        BlockMessageBus.For(_h.Services).Broadcast("hi");
        _h.Frames(1);
        Assert.Equal(1, SharedVariables.For(_h.Services).Read("heard", VariableScope.Global).AsNumber());
    }

    // ---------------------------------------------------------------------------------------------- small helpers

    [Fact]
    public void TextRandomAndTimeHelpers()
    {
        var (_, s) = Add("A", """
            var parts = []
            var letter = ""
            var has = false
            var first = 0
            var second = 0
            var dt = 0
            when gameStarts {
                lists.split("red, green ,blue", ",", parts)
                letter = math.letter(2, "sword")
                has = math.contains("Fire Sword", "sword")
                math.setSeed("level 3")
                first = math.random(1, 1000000)
                math.setSeed("level 3")
                second = math.random(1, 1000000)
                dt = scene.frameTime()
            }
            """);
        _h.Frames(1);
        Assert.Equal("red|green|blue", s.GetVariable("parts").AsList()!.Join("|"));
        Assert.Equal("w", s.GetVariable("letter").AsText());
        Assert.True(s.GetVariable("has").AsBool());
        Assert.Equal(s.GetVariable("first").AsNumber(), s.GetVariable("second").AsNumber());
        Assert.Equal(BlockHarness.Dt, s.GetVariable("dt").AsNumber(), 5);
    }

    [Fact]
    public void ASharedDictionary_IsTheSameForEveryScript_FromTheStart()
    {
        var (_, a) = Add("A", "scene var bag = {\"coins\": 1}\nwhen gameStarts { dictionaries.change(\"coins\", 4, bag) }");
        _h.Frames(1);
        Assert.Equal(5, a.GetVariable("bag").AsDictionary()!.Get("coins").AsNumber());
        Assert.Equal(1, _h.Library.Get(a.Script.Id)!.Variables[0].Default.AsDictionary()!.Get("coins").AsNumber());
    }

    // ---------------------------------------------------------------------------------------------- camera

    [Fact]
    public void Camera_ZoomFollowLimitsAndShake()
    {
        var cam = _h.Scene.CreateObject("Camera");
        var camera = cam.AddComponent(new Camera { OrthographicSize = 5 });
        var (hero, s) = Add("Hero", """
            var zoom = 0
            var wide = 0
            when gameStarts {
                camera.setZoom(200)
                zoom = camera.zoom()
                wide = camera.size("height")
                camera.follow("Hero")
                camera.setLimits("-10, 10", "10, -10")
                camera.shake(1, 0.5)
            }
            """, new(3, 0));
        _h.Frames(20);
        Assert.Equal(2.5f, camera.OrthographicSize);
        Assert.Equal(200, s.GetVariable("zoom").AsNumber());
        Assert.Equal(5, s.GetVariable("wide").AsNumber());
        var follow = cam.GetComponent<CameraFollow2D>()!;
        Assert.Equal((new Vector2(-10), new Vector2(10), hero.Id), (follow.BoundsMin, follow.BoundsMax, follow.Target.Id));
        Assert.NotEqual(Vector2.Zero, camera.ShakeOffset);
        Assert.InRange(camera.ShakeOffset.Length(), 0, 1.5f);
        _h.Frames(20);
        Assert.Equal(Vector2.Zero, camera.ShakeOffset);
    }

    // ---------------------------------------------------------------------------------------------- tiles

    [Fact]
    public void Tiles_BuildAMap_AndFindTheWayAroundAWall()
    {
        _h.Scene.CreateObject("Map").AddComponent(new Tilemap { Solid = true, SolidTiles = [1] });
        var (_, s) = Add("Builder", """
            var tile = 0
            var column = 0
            var middle = ""
            var way = ""
            var steps = 0
            var straight = ""
            var none = 5
            when gameStarts {
                tiles.fill(map: "Map", columns: 9, rows: 9, tile: 0)
                tiles.fillPart(columns: 1, rows: 8, column: 5, row: 1, map: "Map", tile: 1)
                tile = tiles.get(5, 8, "Map")
                middle = tiles.position(2, 2, "Map")
                column = tiles.cellOf("column", "Map", middle)
                way = tiles.wayTo(from: middle, to: tiles.position(8, 2, "Map"), map: "Map")
                steps = tiles.stepsTo(middle, tiles.position(8, 2, "Map"), "Map")
                straight = tiles.wayTo(middle, tiles.position(2, 7, "Map"), "Map")
                tiles.set(5, 9, "Map", 1)
                none = tiles.stepsTo(middle, tiles.position(8, 2, "Map"), "Map")
            }
            """);
        _h.Frames(1);
        Assert.Equal(1, s.GetVariable("tile").AsNumber());
        Assert.Equal(2, s.GetVariable("column").AsNumber());
        Assert.Equal(new Vector3(1.5f, -1.5f, 0), s.GetVariable("middle").AsVector());
        var way = s.GetVariable("way").AsVector();
        Assert.True(way.Y < -0.6f, $"must go down around the wall, not {way}");
        Assert.InRange(s.GetVariable("steps").AsNumber(), 14, 20);
        Assert.Equal(-1, s.GetVariable("straight").AsVector().Y, 3);
        Assert.Equal(-1, s.GetVariable("none").AsNumber());
    }

    [Fact]
    public void FollowingTheWay_ReachesTheTarget_WithoutEnteringWalls()
    {
        var scene = new Scene("S");
        var map = scene.CreateObject("Map").AddComponent(new Tilemap { Solid = true, SolidTiles = [1] });
        map.Resize(20, 20);
        map.Fill(0);
        for (int r = 0; r < 18; r++) { map.SetTile(6, r, 1); map.SetTile(13, 19 - r, 1); }
        var paths = new TilePaths();
        Vector2 at = map.CellToWorld(scene, 1, 1), to = map.CellToWorld(scene, 18, 18);
        int steps = 0;
        while (Vector2.Distance(at, to) > 0.2f && steps++ < 2000)
        {
            at += paths.Direction(scene, map, at, to) * 0.1f;
            var (c, r) = map.WorldToCell(scene, at);
            Assert.NotEqual(1, map.GetTile(c, r));
        }
        Assert.True(steps < 1000, "never arrived");
    }

    // ---------------------------------------------------------------------------------------------- saving

    [Fact]
    public void SavedValues_AreThereInTheNextGame()
    {
        var folder = Directory.CreateTempSubdirectory("saves").FullName;
        try
        {
            _h.Services.Register(new SaveStore(folder));
            Add("A", """
                var list = [1, "two", true]
                var bag = {"coins": 5}
                when gameStarts {
                    saving.save(42, "best score")
                    saving.saveList(list, "items")
                    saving.saveDictionary(bag, "bag")
                    saving.save(1, "gone")
                    saving.forget("gone")
                }
                """);
            _h.Frames(2);
            var next = new ObjectBlockTests();
            next._h.Services.Register(new SaveStore(folder));
            var (_, s) = next.Add("B", """
                var best = 0
                var list = []
                var bag = {}
                var gone = true
                var other = ""
                when gameStarts {
                    best = saving.load("Best Score", 0)
                    saving.loadList(list, "items")
                    saving.loadDictionary(bag, "bag")
                    gone = saving.exists("gone")
                    other = saving.load("never", "nothing yet")
                }
                """);
            next._h.Frames(1);
            Assert.Equal(42, s.GetVariable("best").AsNumber());
            Assert.Equal([BlockType.Number, BlockType.Text, BlockType.Boolean], s.GetVariable("list").AsList()!.Items.Select(i => i.Type));
            Assert.Equal(5, s.GetVariable("bag").AsDictionary()!.Get("coins").AsNumber());
            Assert.False(s.GetVariable("gone").AsBool());
            Assert.Equal("nothing yet", s.GetVariable("other").AsText());
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("{ broken", true)]
    [InlineData("""{ "formatVersion": 99, "values": { "a": 1 } }""", false)]
    public void ASaveFileThatCantBeRead_IsNeverLost(string content, bool moved)
    {
        var folder = Directory.CreateTempSubdirectory("saves").FullName;
        try
        {
            var path = Path.Combine(folder, "save.json");
            File.WriteAllText(path, content);
            var store = new SaveStore(folder);
            Assert.Null(store.Get("a"));
            store.Set("a", BlockValue.Number(2));
            store.Flush();
            var kept = moved ? Directory.GetFiles(folder, "save.json.broken-*").Single() : path;
            Assert.Equal(content, File.ReadAllText(kept));
            Assert.Equal(moved ? 2 : null, new SaveStore(folder).Get("a")?.AsNumber());
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------------------------------------- copying

    [Fact]
    public void CopyingWhileTheGameRuns_GivesTheSameAsCopyingInTheEditor()
    {
        var o = _h.Scene.CreateObject("Thing");
        o.Tag = "T";
        o.Transform!.Position = new(1, 2, 3);
        o.AddComponent(new SpriteRenderer { Color = Color.FromBytes(1, 2, 3), Frame = 4 });
        o.AddComponent(new Tilemap { Tiles = [1, 2, 3] });
        o.AddComponent(new VisualScript { Script = new AssetRef("x"), StartValues = Values("""{ "a": 1 }""") });
        var child = _h.Scene.CreateObject("Child", o.Id);
        child.AddComponent(new CameraFollow2D { Target = new EntityRef(o.Id) });

        var fast = ObjectCopier.Copy(o, _h.Scene);
        var slow = new SceneSerializer().CloneWithNewIds([o], _h.Scene);
        Assert.Equal(slow.Count, fast.Count);
        for (int i = 0; i < fast.Count; i++)
            for (int k = 0; k < fast[i].Components.Count; k++)
                foreach (var p in ComponentRegistry.Default.GetDescriptor(fast[i].Components[k].GetType())!.Properties)
                    if (p.Kind != PropertyKind.Entity) Assert.Equal(p.GetValue(slow[i].Components[k]), p.GetValue(fast[i].Components[k]));
        Assert.Equal(fast[0].Id, fast[1].ParentId);
        Assert.Equal(fast[0].Id, fast[1].GetComponent<CameraFollow2D>()!.Target.Id);
        fast[0].GetComponent<Tilemap>()!.Tiles[0] = 9;
        Assert.Equal(1, o.GetComponent<Tilemap>()!.Tiles[0]);
    }

    [Fact]
    public void NamesAndTags_AreFound_AfterEveryKindOfChange()
    {
        var scene = new Scene("S");
        var a = scene.CreateObject("A");
        var b = scene.CreateObject("B");
        Assert.Same(a, scene.FindByName("A"));
        b.Name = "A";
        scene.Remove(a.Id);
        Assert.Same(b, scene.FindByName("A"));
        Assert.Empty(scene.FindByTag("x"));
        b.Tag = "X";
        Assert.Same(b, Assert.Single(scene.FindByTag("x")));
        var c = new GameObject("C") { Tag = "x" };
        scene.Add(c, index: 0);
        Assert.Equal([c, b], scene.FindByTag("x"));
        scene.Remove(b.Id);
        Assert.Null(scene.FindByName("A"));
        Assert.Same(c, Assert.Single(scene.FindByTag("X")));
    }
}
