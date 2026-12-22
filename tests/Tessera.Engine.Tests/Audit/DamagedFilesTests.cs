using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Prefabs;
using Tessera.Rendering.Rendering2D;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Audit;

/// <summary>
/// Files with a damaged part: whatever can't be read is still there after the file was opened, edited and saved. Each case
/// puts one wrong value into a good file and looks for exactly that value, in the same place, in what is written.
/// </summary>
public sealed class DamagedFilesTests
{
    private const string Script = """
        {
          "formatVersion": 1, "id": "hero", "name": "Hero",
          "variables": [ { "name": "score", "default": 0 }, { "name": "items", "default": [1, 2] } ],
          "functions": [ { "name": "jump", "params": [ { "name": "power", "type": "number" }, { "name": "times", "type": "number" } ], "returns": "none",
            "locals": [ { "name": "i", "default": 0 } ], "position": [500, 40], "body": [ { "block": "graphics.hide" } ] } ],
          "scripts": [
            { "id": "a", "position": [40, 40], "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "variables.set", "inputs": { "variable": "score", "value": 111 } },
              { "block": "logic.if", "inputs": { "condition": true }, "branches": { "then": [ { "block": "variables.set", "inputs": { "variable": "score", "value": 222 } } ] } },
              { "block": "variables.set", "inputs": { "variable": "score", "value": { "block": "math.add", "inputs": { "a": 1, "b": 2 } } } } ] },
            { "id": "b", "position": [40, 400], "event": { "block": "events.whenGameStarts" }, "body": [] } ],
          "comments": [ { "id": "c", "text": "hello", "position": [1, 2] } ]
        }
        """;

    private const string World = """
        {
          "formatVersion": 1, "id": "main", "name": "Main", "dimension": "2D",
          "objects": [
            { "id": "one", "name": "One", "active": true, "parent": null, "components": [ { "type": "Transform", "id": "t1", "position": [1, 2, 3] }, { "type": "SpriteRenderer", "id": "s1", "color": "#ff0000ff" } ] },
            { "id": "two", "name": "Two", "active": true, "parent": "one", "components": [ { "type": "Transform", "id": "t2" }, { "type": "SpriteRenderer", "id": "s2" } ] },
            { "id": "three", "name": "Three", "active": true, "parent": null, "components": [ { "type": "Transform", "id": "t3" } ] } ]
        }
        """;

    /// <summary>Where the wrong value goes, and the value.</summary>
    public static TheoryData<string, string> ScriptDamage => new()
    {
        { "scripts/0/body/0", """{ "blok": "variables.set", "inputs": { "variable": "score", "value": 333 } }""" },
        { "scripts/0/body/2", "\"just text\"" },
        { "scripts/0/body/1", "null" },
        { "scripts/0/body", "{ \"block\": \"graphics.hide\" }" },
        { "scripts/0/body/1/branches/then/0", """{ "block": 5, "inputs": { "x": 444 } }""" },
        { "scripts/0/body/1/branches/then", "\"nothing\"" },
        { "scripts/0/body/1/branches", "[1, 2]" },
        { "scripts/0/body/0/inputs", "[1, 2]" },
        { "scripts/0/body/0/inputs/value", "[1, 2]" },
        { "scripts/0/body/2/inputs/value/inputs/a", """{ "blok": "x" }""" },
        { "scripts/0/body/0/comment", "7" },
        { "scripts/0/body/0/colour", "\"red\"" },
        { "scripts/0/body/0/_note", "\"mine\"" },
        { "scripts/0/event", """{ "blok": "events.whenGameStarts" }""" },
        { "scripts/0/event", "\"start\"" },
        { "scripts/0/position", "\"left\"" },
        { "scripts/1", "12" },
        { "scripts", "\"gone\"" },
        { "functions/0", """{ "nam": "jump", "body": [ { "block": "graphics.hide" } ] }""" },
        { "functions/0/params/0", """{ "nam": "power" }""" },
        { "functions/0/params/1/type", "\"colour\"" },
        { "functions/0/returns", "\"colour\"" },
        { "functions/0/locals/0", "true" },
        { "functions/0/body/0", "false" },
        { "variables/0", """{ "nam": "score", "default": 555 }""" },
        { "variables/0/scope", "\"planet\"" },
        { "variables/0/show", "\"yes\"" },
        { "variables/1/default", "[1, [2], 3]" },
        { "variables", "{ \"score\": 1 }" },
        { "comments/0", "\"hello\"" },
        { "comments/0/text", "5" },
        { "name", "5" },
        { "later", "{ \"a\": 1 }" },
        { "_note", "\"mine\"" },
    };

    public static TheoryData<string, string> SceneDamage => new()
    {
        { "objects/0", """{ "idd": "one", "name": "One", "components": [ { "type": "Transform", "id": "t1" } ] }""" },
        { "objects/1", "\"two\"" },
        { "objects/2", "null" },
        { "objects/1/id", "\"one\"" },
        { "objects/1/id", "\"not an id!\"" },
        { "objects", "{ \"one\": 1 }" },
        { "objects/0/name", "5" },
        { "objects/0/active", "\"yes\"" },
        { "objects/0/tag", "5" },
        { "objects/1/parent", "\"nobody\"" },
        { "objects/1/parent", "5" },
        { "objects/0/parent", "\"two\"" },
        { "objects/0/prefab", "\"box\"" },
        { "objects/0/colour", "\"red\"" },
        { "objects/0/_note", "\"mine\"" },
        { "objects/0/components/0", """{ "typ": "Transform", "position": [7, 8, 9] }""" },
        { "objects/0/components/1", "3" },
        { "objects/0/components/1", """{ "type": "Transform", "id": "again", "position": [7, 8, 9] }""" },
        { "objects/0/components", "\"none\"" },
        { "objects/0/components/0/position", "\"left\"" },
        { "objects/0/components/1/color", "\"reddish\"" },
        { "objects/0/components/1/colour", "\"red\"" },
        { "objects/0/components/1/_note", "\"mine\"" },
        { "dimension", "\"4D\"" },
        { "later", "[1]" },
    };

    [Theory, MemberData(nameof(ScriptDamage))]
    public void Whatever_cannot_be_read_in_a_script_is_written_back(string where, string value)
    {
        var text = Put(Script, where, value);
        var issues = new IssueList();
        var doc = BlockScriptDocument.Deserialize(text, issues)!;
        Assert.Equal(!where.Contains('_'), issues.HasErrors);
        Assert.Equal(issues.HasErrors, doc.HasDamage);
        doc.Description = "edited";
        var saved = doc.Serialize();
        AssertAt(saved, where, value);

        // Undo, drafts and opening again read what was written.
        var second = new IssueList();
        var again = BlockScriptDocument.Deserialize(saved, second)!;
        Assert.Equal(saved, again.Serialize());
        Assert.Equal(issues.Items.Select(i => (i.Code, i.JsonPath)), second.Items.Select(i => (i.Code, i.JsonPath)));

        again.RemoveDamage();
        var clean = new IssueList();
        BlockScriptDocument.Deserialize(again.Serialize(), clean);
        Assert.False(clean.HasErrors, string.Join("\n", clean.Items));
    }

    [Theory, MemberData(nameof(SceneDamage))]
    public void Whatever_cannot_be_read_in_a_scene_is_written_back(string where, string value)
    {
        var text = Put(World, where, value);
        var issues = new IssueList();
        var serializer = new SceneSerializer();
        var scene = serializer.Deserialize(text, issues)!;
        Assert.Equal(!where.Contains('_'), issues.HasErrors);
        Assert.Equal(issues.HasErrors, SceneSerializer.HasDamage(scene));
        scene.Name = "Edited";
        var saved = serializer.Serialize(scene);
        AssertAt(saved, where, value);

        var second = new IssueList();
        var again = serializer.Deserialize(saved, second)!;
        Assert.Equal(saved, serializer.Serialize(again));
        Assert.Equal(issues.Items.Select(i => (i.Code, i.JsonPath)), second.Items.Select(i => (i.Code, i.JsonPath)));

        // The game that is played from the editor gets the good parts only.
        var forPlay = new IssueList();
        new SceneSerializer { LeaveOutDamage = true }.Serialize(again);
        SceneSerializer.RemoveDamage(again);
        Assert.False(SceneSerializer.HasDamage(again));
        serializer.Deserialize(serializer.Serialize(again), forPlay);
        // An object without a Transform is still reported: taking a wrong value away doesn't bring the right one back.
        Assert.DoesNotContain(forPlay.Items, i => i.Code != IssueCodes.MissingTransform && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Damaged_blocks_keep_their_place_when_blocks_around_them_move()
    {
        var doc = BlockScriptDocument.Deserialize(Put(Script, "scripts/0/body/1", "{ \"blok\": 333 }"), new IssueList())!;
        var body = doc.Scripts[0].Body;
        Assert.Equal(3, body.Count);
        Assert.True(body[1].IsDamaged);
        body.Insert(0, new BlockNode("graphics.hide"));
        body.RemoveAt(3);
        AssertAt(doc.Serialize(), "scripts/0/body/2", "{ \"blok\": 333 }");
        AssertAt(doc.Serialize(), "scripts/0/body/1/block", "\"variables.set\"");
    }

    [Fact]
    public void Changing_a_value_that_could_not_be_read_replaces_it()
    {
        var doc = BlockScriptDocument.Deserialize(Put(Script, "scripts/0/position", "\"left\""), new IssueList())!;
        doc.Scripts[0].Position = new(5, 6);
        AssertAt(doc.Serialize(), "scripts/0/position", "[5, 6]");

        var scene = new SceneSerializer().Deserialize(Put(World, "objects/1/parent", "\"nobody\""), new IssueList())!;
        scene.SetParent("two", "three");
        AssertAt(new SceneSerializer().Serialize(scene), "objects/1/parent", "\"three\"");
    }

    [Fact]
    public void A_section_that_could_not_be_read_is_kept_when_something_new_takes_its_place()
    {
        var doc = BlockScriptDocument.Deserialize(Put(Script, "scripts", "\"gone\""), new IssueList())!;
        doc.Scripts.Add(new BlockStack { Id = "new" });
        var issues = new IssueList();
        var saved = doc.Serialize();
        AssertAt(saved, "scripts/0/id", "\"new\"");
        AssertAt(saved, "_damaged_scripts", "\"gone\"");
        BlockScriptDocument.Deserialize(saved, issues);
        Assert.False(issues.HasErrors);
    }

    [Fact]
    public void Children_of_a_damaged_object_find_it_again_when_the_file_is_repaired()
    {
        var damaged = Put(World, "objects/0", """{ "idd": "one", "name": "One" }""");
        var serializer = new SceneSerializer();
        var saved = serializer.Serialize(serializer.Deserialize(damaged, new IssueList())!);
        AssertAt(saved, "objects/1/parent", "\"one\"");
        AssertAt(saved, "objects/0/idd", "\"one\"");
    }

    [Fact]
    public void Blocks_beyond_the_limits_stay_in_the_file()
    {
        var doc = new BlockScriptDocument { Id = "big" };
        var stack = new BlockStack { Id = "s" };
        for (int i = 0; i < BlockScriptDocument.MaxBlocks + 50; i++) stack.Body.Add(new BlockNode("graphics.hide"));
        doc.Scripts.Add(stack);
        for (int i = 0; i < BlockScriptDocument.MaxScripts + 5; i++) doc.Scripts.Add(new BlockStack { Id = "s" + i, Event = null });
        var text = doc.Serialize();
        var issues = new IssueList();
        var back = BlockScriptDocument.Deserialize(text, issues)!;
        Assert.True(issues.HasErrors);
        Assert.Equal(BlockScriptDocument.MaxScripts, back.Scripts.Count);
        Assert.Equal(text, back.Serialize());
    }

    [Fact]
    public void A_damaged_script_does_not_run_and_a_copy_of_an_object_leaves_the_damage_out()
    {
        var doc = BlockScriptDocument.Deserialize(Put(Script, "scripts/0/body/1", "{ \"blok\": 333 }"), new IssueList())!;
        var compiled = BlockCompiler.Compile(doc, new IssueList());
        Assert.Contains(compiled.Issues, i => i.Code == VisualScriptIssueCodes.DamagedBlock);
        Assert.False(BlockCode.CanShow(doc));

        var serializer = new SceneSerializer();
        var scene = serializer.Deserialize(Put(World, "objects/0/components/0/position", "\"left\""), new IssueList())!;
        var copy = serializer.CloneWithNewIds([scene.Objects[2], scene.Objects[0]], scene);
        Assert.All(copy, o => Assert.DoesNotContain("left", serializer.ObjectToJson(o).ToJsonString()));
    }

    [Fact]
    public void Prefabs_keep_what_cannot_be_read_also_when_a_copy_is_applied_to_them()
    {
        const string text = """
            { "formatVersion": 1, "id": "box", "name": "Box", "_note": "mine", "objects": [
              { "id": "top", "name": "Box", "active": true, "parent": null, "components": [ { "type": "Transform", "id": "t", "scale": "big" }, 5 ] },
              { "idd": "lost" } ] }
            """;
        var issues = new IssueList();
        var prefab = Prefab.Deserialize(text, issues)!;
        Assert.True(issues.HasErrors);
        Check(prefab.Serialize());
        var scene = new Scene("Main");
        var copy = PrefabSync.Instantiate(prefab, scene, null)!;
        Assert.False(SceneSerializer.HasDamage(scene));
        Assert.False(PrefabSync.RecordOverrides(scene, new PrefabLibrary()));
        copy.Tag = "changed";
        PrefabSync.ApplyToPrefab(scene, copy, prefab);
        Check(prefab.Serialize());
        AssertAt(prefab.Serialize(), "objects/0/tag", "\"changed\"");

        static void Check(string saved)
        {
            AssertAt(saved, "_note", "\"mine\"");
            AssertAt(saved, "objects/0/components/0/scale", "\"big\"");
            AssertAt(saved, "objects/0/components/1", "5");
            AssertAt(saved, "objects/1", "{ \"idd\": \"lost\" }");
        }
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private static string Put(string file, string where, string value)
    {
        var root = JsonNode.Parse(file)!;
        var (parent, key) = Parent(root, where);
        if (parent is JsonArray a) a[int.Parse(key)] = JsonNode.Parse(value);
        else parent.AsObject()[key] = JsonNode.Parse(value);
        return root.ToJsonString();
    }

    private static void AssertAt(string file, string where, string value)
    {
        var (parent, key) = Parent(JsonNode.Parse(file)!, where);
        var found = parent is JsonArray a ? a[int.Parse(key)] : parent[key];
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(value), found), $"Expected {value} at {where}, found {found?.ToJsonString() ?? "null"} in\n{file}");
    }

    private static (JsonNode Parent, string Key) Parent(JsonNode root, string where)
    {
        var parts = where.Split('/');
        foreach (var part in parts[..^1]) root = (root is JsonArray a ? a[int.Parse(part)] : root[part])!;
        return (root, parts[^1]);
    }
}
