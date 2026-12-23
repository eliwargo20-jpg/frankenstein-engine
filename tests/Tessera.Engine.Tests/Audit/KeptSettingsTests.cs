using System.Text.Json.Nodes;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Drawings;
using Tessera.Input;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Rendering3D;
using Tessera.Saving;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Audit;

/// <summary>
/// Settings, controls, pictures, materials, effects, animations and drawings with a part this version can't read. Opening and
/// saving either keeps that part, or refuses to open the file, so it can't be saved over.
/// </summary>
public sealed class KeptSettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "fe-kept-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private const string Project = """
        { "formatVersion": 1, "id": "game", "name": "Game", "description": "", "engineVersion": "0.9.1", "startupScene": "main",
          "window": { "title": "Game", "width": 1280, "height": 720, "vsync": true, "resizable": true },
          "physics": { "gravity": [0, -20], "fixedTimestep": 0.016667 } }
        """;
    private const string Meta = """{ "formatVersion": 1, "id": "pic", "type": "Texture", "filter": "Point", "pixelsPerUnit": 16, "slice": { "width": 8, "height": 8, "margin": 0, "spacing": 0 } }""";
    private const string Paint = """{ "formatVersion": 1, "id": "paint", "name": "Paint", "baseColor": "#ff0000ff", "metallic": 0.5, "unlit": true }""";
    private const string Controls = """
        { "formatVersion": 1, "actions": { "Jump": { "keys": ["Space", "Z"], "mouseButtons": [], "gamepadButtons": ["A"] }, "Fire": { "keys": ["X"] } },
          "axes": { "MoveX": { "negativeKeys": ["A"], "positiveKeys": ["D"], "gamepadAxis": "LeftX", "deadZone": 0.2, "invert": false } } }
        """;

    private static string? Save(string kind, string text)
    {
        var issues = new IssueList();
        return kind switch
        {
            "project" => ProjectSettings.Deserialize(text, issues)?.Serialize(),
            "meta" => AssetMeta.Deserialize(text, issues)?.Serialize(),
            "material" => Material.Deserialize(text, issues)?.Serialize(),
            "controls" => InputMap.Deserialize(text, issues)?.Serialize(),
            "effect" => ParticleEffect.Deserialize(text, issues)?.Serialize(),
            "clip" => AnimationClip.Deserialize(text, issues)?.Serialize(),
            "drawing" => DrawingFormat.Deserialize(text, issues) is { } d ? DrawingFormat.Serialize(d) : null,
            _ => throw new ArgumentException(kind),
        };
    }

    private static string Good(string kind) => kind switch { "project" => Project, "meta" => Meta, "material" => Paint, _ => Controls };

    [Theory]
    [InlineData("project", "cloud", """{ "save": true }""")]
    [InlineData("project", "_note", "\"mine\"")]
    [InlineData("project", "description", "[1]")]
    [InlineData("project", "startupScene", "17")]
    [InlineData("project", "window", "\"big\"")]
    [InlineData("project", "window/maxFps", "144")]
    [InlineData("project", "window/_note", "\"mine\"")]
    [InlineData("project", "window/width", "\"wide\"")]
    [InlineData("project", "window/height", "99999999")]
    [InlineData("project", "physics/gravity", "[0, \"down\"]")]
    [InlineData("project", "physics/solver", "\"fast\"")]
    [InlineData("project", "physics", "null_and_text")]
    [InlineData("meta", "wrap", "\"Repeat\"")]
    [InlineData("meta", "_note", "\"mine\"")]
    [InlineData("meta", "filter", "\"Trilinear\"")]
    [InlineData("meta", "pixelsPerUnit", "\"many\"")]
    [InlineData("meta", "slice/width", "\"eight\"")]
    [InlineData("meta", "slice/offset", "4")]
    [InlineData("meta", "costumes", "\"one\"")]
    [InlineData("meta", "type", "\"Video\"")]
    [InlineData("material", "normalMap", "\"bumps\"")]
    [InlineData("material", "_note", "\"mine\"")]
    [InlineData("material", "baseColor", "\"reddish\"")]
    [InlineData("material", "metallic", "7")]
    [InlineData("material", "tiling", "[1]")]
    [InlineData("controls", "gestures", """{ "Swipe": 1 }""")]
    [InlineData("controls", "_note", "\"mine\"")]
    [InlineData("controls", "actions/Jump/hold", "0.5")]
    [InlineData("controls", "actions/Jump/_note", "\"mine\"")]
    [InlineData("controls", "actions/Jump/keys", "[\"Space\", \"Hyper\"]")]
    [InlineData("controls", "actions/Dash", "\"LeftShift\"")]
    [InlineData("controls", "actions/not a name", """{ "keys": ["Q"] }""")]
    [InlineData("controls", "actions", "[1]")]
    [InlineData("controls", "axes/MoveX/gamepadAxis", "\"Gyro\"")]
    [InlineData("controls", "axes/MoveX/deadZone", "5")]
    [InlineData("controls", "axes/MoveX/curve", "\"soft\"")]
    [InlineData("controls", "axes/Tilt", "3")]
    public void WhatCannotBeRead_IsStillThereAfterSaving(string kind, string where, string value)
    {
        var raw = value == "null_and_text" ? JsonValue.Create("heavy") : JsonNode.Parse(value);
        var root = JsonNode.Parse(Good(kind))!.AsObject();
        var steps = where.Split('/');
        JsonObject at = root;
        foreach (var s in steps[..^1]) at = at[s]!.AsObject();
        at[steps[^1]] = raw!.DeepClone();

        var once = Save(kind, root.ToJsonString());
        Assert.NotNull(once);
        var twice = Save(kind, once!);
        Assert.Equal(once, twice); // saving again changes nothing
        JsonNode? found = JsonNode.Parse(once!);
        foreach (var s in steps) found = found?[s];
        Assert.True(JsonNode.DeepEquals(raw, found), $"{where} became {found?.ToJsonString() ?? "nothing"}");
        foreach (var (key, good) in JsonNode.Parse(Save(kind, Good(kind))!)!.AsObject()) // and the rest is as it was
            if (key != steps[0] && good is JsonValue) Assert.True(JsonNode.DeepEquals(good, JsonNode.Parse(once!)![key]), key);
    }

    [Fact]
    public void ControlsThatWereChanged_KeepTheRest_AlsoUnderANewName()
    {
        var old = InputMap.Deserialize("""
            { "formatVersion": 1, "gestures": 1, "actions": { "Jump": { "keys": ["Space"], "hold": 0.5 }, "Fire": { "keys": ["X", "Hyper"] }, "Gone": { "keys": ["G"], "hold": 1 }, "Odd": 7 }, "axes": {} }
            """, new IssueList())!;
        var edited = InputMap.Deserialize("""
            { "formatVersion": 1, "actions": { "Leap": { "keys": ["Z"] }, "Fire": { "keys": ["C"] }, "New": { "keys": ["N"] } }, "axes": {} }
            """, new IssueList())!.Replacing(old, n => n == "Leap" ? "Jump" : n == "Fire" ? "Fire" : null, _ => null);
        var saved = JsonNode.Parse(edited.Serialize())!;
        Assert.Equal(1, (int)saved["gestures"]!);
        var actions = saved["actions"]!.AsObject();
        Assert.Equal(["Fire", "Leap", "New", "Odd"], actions.Select(a => a.Key).Order());
        Assert.Equal(0.5, (double)actions["Leap"]!["hold"]!);
        Assert.Equal("Z", (string?)actions["Leap"]!["keys"]![0]);
        Assert.Equal("""["C"]""", actions["Fire"]!["keys"]!.ToJsonString()); // a list that was changed is the new one
    }

    [Fact]
    public void PictureSettingsThatWereChanged_KeepTheRest()
    {
        var old = AssetMeta.Deserialize("""{ "formatVersion": 1, "id": "pic", "type": "Texture", "wrap": "Repeat", "filter": "Trilinear", "pixelsPerUnit": 16 }""", new IssueList())!;
        var next = JsonNode.Parse(new AssetMeta { Id = "pic", Type = AssetType.Texture, Filter = old.Filter, PixelsPerUnit = 32 }.Replacing(old).Serialize())!;
        Assert.Equal("Repeat", (string?)next["wrap"]);
        Assert.Equal("Trilinear", (string?)next["filter"]);
        Assert.Equal(32, (double)next["pixelsPerUnit"]!);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("meta")]
    [InlineData("material")]
    [InlineData("controls")]
    public void AGoodFile_GetsNothingExtra(string kind)
    {
        var text = Save(kind, Good(kind))!;
        Assert.DoesNotContain("_damaged_", text);
        Assert.Equal(text, Save(kind, text));
    }

    [Theory]
    [InlineData("clip", """{ "formatVersion": 1, "id": "run", "texture": "pic", "frames": [0], "fps": 8, "easing": "soft" }""")]
    [InlineData("clip", """{ "formatVersion": 1, "id": "run", "texture": "pic", "frames": [0], "events": [ { "frame": 0, "name": "step", "volume": 1 } ] }""")]
    [InlineData("clip", """{ "formatVersion": 1, "id": "run", "texture": "pic", "frames": [0, "x"] }""")]
    [InlineData("effect", """{ "formatVersion": 1, "id": "fire", "modules": { "main": { "lifetime": "long" } } }""")]
    [InlineData("effect", """{ "formatVersion": 1, "id": "fire", "modules": { "main": 5 } }""")]
    [InlineData("effect", """{ "formatVersion": 1, "id": "fire", "controls": 5 }""")]
    [InlineData("drawing", """{ "formatVersion": 1, "id": "cat", "texture": "pic", "width": 8, "height": 8, "costumes": [ { "id": "c", "layers": [ { "id": "l", "items": [], "mask": 1 } ] } ] }""")]
    public void StrictFiles_AreNotOpenedAtAll(string kind, string text) => Assert.Null(Save(kind, text));

    [Theory]
    [InlineData("glow", "5")]
    [InlineData("modules/sound", """{ "enabled": true }""")]
    [InlineData("modules/main/warp", "2")]
    [InlineData("places/main", """{ "x": 1 }""")]
    public void AnEffect_KeepsWhatItDoesNotKnow(string where, string value)
    {
        var root = JsonNode.Parse("""{ "formatVersion": 1, "id": "fire", "name": "Fire", "modules": { "main": {} }, "places": { "emission": [1, 2] } }""")!.AsObject();
        var steps = where.Split('/');
        JsonObject at = root;
        foreach (var s in steps[..^1]) at = at[s]!.AsObject();
        at[steps[^1]] = JsonNode.Parse(value);
        JsonNode? found = JsonNode.Parse(Save("effect", root.ToJsonString())!);
        foreach (var s in steps) found = found?[s];
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(value), found), found?.ToJsonString() ?? "nothing");
    }

    [Fact]
    public void SavedGameData_KeepsAValueItCannotRead_UntilTheGameReplacesIt()
    {
        var file = Path.Combine(_dir, "save.json");
        File.WriteAllText(file, """{ "formatVersion": 1, "values": { "coins": 5, "hero": { "kind": "picture", "size": [3, 4] } } }""");
        var store = new SaveStore(_dir);
        Assert.Equal(5, store.Get("coins")!.Value.AsNumber());
        Assert.False(store.Has("hero"));
        store.Set("coins", BlockValue.Number(6));
        store.Flush();
        var values = JsonNode.Parse(File.ReadAllText(file))!["values"]!;
        Assert.Equal(6, (double)values["coins"]!);
        Assert.Equal("picture", (string?)values["hero"]?["kind"]);
        store.Set("hero", BlockValue.Number(1));
        store.Flush();
        Assert.Equal(1, (double)JsonNode.Parse(File.ReadAllText(file))!["values"]!["hero"]!);
    }
}
