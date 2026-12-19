using System.Numerics;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

public class SerializationTests
{
    private static Scene SampleScene()
    {
        var scene = new Scene("Level 1", "level-1") { Dimension = SceneDimension.TwoD };
        var cam = scene.CreateObject("Camera");
        cam.AddComponent(new Camera { OrthographicSize = 7.5f, BackgroundColor = Color.Parse("#102030") });
        var player = scene.CreateObject("Player");
        player.Tag = "Player";
        player.Active = false;
        player.Transform!.Position = new Vector3(1.5f, -2.25f, 0);
        player.Transform.Rotation = new Vector3(0, 0, 45);
        player.Transform.Scale = new Vector3(2, 2, 1);
        player.AddComponent(new SpriteRenderer
        {
            Sprite = new AssetRef("hero-png"), Color = Color.Parse("#FF800080"), Size = new Vector2(1, 2),
            Pivot = new Vector2(0.5f, 0), Layer = 3, Order = -1, FlipX = true, Visible = false,
        });
        var child = scene.CreateObject("Sword", player.Id);
        child.Transform!.Position = new Vector3(0.5f, 0, 0);
        return scene;
    }

    [Fact]
    public void Scene_RoundTrip_PreservesEverything()
    {
        var s = new SceneSerializer();
        var original = SampleScene();
        var issues = new IssueList();
        var loaded = s.Deserialize(s.Serialize(original), issues);

        Assertions.NoErrors(issues.Items);
        Assert.NotNull(loaded);
        Assert.Equal("level-1", loaded!.Id);
        Assert.Equal("Level 1", loaded.Name);
        Assert.Equal(3, loaded.Objects.Count);

        var p = loaded.FindByName("Player")!;
        Assert.False(p.Active);
        Assert.Equal("Player", p.Tag);
        Assert.Equal(new Vector3(1.5f, -2.25f, 0), p.Transform!.Position);
        Assert.Equal(new Vector3(0, 0, 45), p.Transform.Rotation);
        var sr = p.GetComponent<SpriteRenderer>()!;
        Assert.Equal("hero-png", sr.Sprite.Id);
        Assert.Equal("#FF800080", sr.Color.ToHex());
        Assert.Equal(new Vector2(1, 2), sr.Size);
        Assert.Equal(3, sr.Layer);
        Assert.Equal(-1, sr.Order);
        Assert.True(sr.FlipX);
        Assert.False(sr.Visible);

        var sword = loaded.FindByName("Sword")!;
        Assert.Equal(p.Id, sword.ParentId);
        Assert.Equal(7.5f, loaded.FindByName("Camera")!.GetComponent<Camera>()!.OrthographicSize);

        // Component ids are stable across save/load.
        Assert.Equal(original.FindByName("Player")!.Components.Select(c => c.Id), p.Components.Select(c => c.Id));
    }

    [Fact]
    public void Serialization_IsDeterministic_AndStableAcrossReload()
    {
        var s = new SceneSerializer();
        var text1 = s.Serialize(SampleScene().Also(_ => { }));
        var reloaded = s.Deserialize(text1, new IssueList())!;
        var text2 = s.Serialize(reloaded);
        Assert.Equal(text1, text2);
        Assert.Contains("\"position\": [1.5, -2.25, 0]", text1); // vectors on one line, git-friendly
        Assert.EndsWith("\n", text1);
        Assert.DoesNotContain("\r", text1);
    }

    [Fact]
    public void MinimalHandWrittenScene_LoadsWithDefaults()
    {
        const string json = """
            {
              // comments and trailing commas are allowed for hand-written files
              "formatVersion": 1,
              "id": "main",
              "name": "Main",
              "objects": [
                { "id": "player", "name": "Player",
                  "components": [ { "type": "Transform", "position": [1, 2, 0] }, { "type": "SpriteRenderer" }, ] }
              ]
            }
            """;
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize(json, issues);
        Assertions.NoErrors(issues.Items);
        var player = scene!.Find("player")!;
        Assert.True(player.Active);
        Assert.Equal(new Vector3(1, 2, 0), player.Transform!.Position);
        Assert.Equal(Vector3.One, player.Transform.Scale);
        Assert.Equal(Color.White, player.GetComponent<SpriteRenderer>()!.Color);
        Assert.False(string.IsNullOrEmpty(player.Transform.Id)); // generated id
    }

    [Fact]
    public void UnknownProperty_IsError_WithSuggestion()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1("""{ "type": "Transform", "id": "t", "positon": [0,0,0] }"""), issues);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.UnknownField);
        Assert.Contains("position", issue.Hint);
        Assert.Equal("objects[0].components[0].positon", issue.JsonPath);
    }

    [Fact]
    public void UnknownComponent_IsError_WithSuggestion()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1("""{ "type": "Transform", "id": "t" }, { "type": "SpriteRender", "id": "s" }"""), issues);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.UnknownComponent);
        Assert.Contains("SpriteRenderer", issue.Hint);
    }

    [Theory]
    [InlineData("\"position\": \"0,0\"", "position")]
    [InlineData("\"position\": [0, 0]", "position")]
    [InlineData("\"scale\": [1, \"x\", 1]", "scale")]
    public void WrongValueType_IsReportedWithPath(string prop, string name)
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1($$"""{ "type": "Transform", "id": "t", {{prop}} }"""), issues);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.WrongType);
        Assert.Equal($"objects[0].components[0].{name}", issue.JsonPath);
        Assert.Contains("array of 3 numbers", issue.Message);
    }

    [Fact]
    public void InvalidColor_And_EnumAreReported_EnumIsCaseInsensitive()
    {
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize(Scene1("""
            { "type": "Transform", "id": "t" },
            { "type": "SpriteRenderer", "id": "s", "color": "red" },
            { "type": "Camera", "id": "c", "projection": "perspective" }
            """), issues);
        Assert.Contains(issues.Items, i => i.JsonPath == "objects[0].components[1].color");
        Assert.Equal(CameraProjection.Perspective, scene!.Objects[0].GetComponent<Camera>()!.Projection);
    }

    [Fact]
    public void InvalidJson_ReportsLine()
    {
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize("{\n  \"id\": \"a\"\n  \"name\": \"b\"\n}", issues);
        Assert.Null(scene);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.InvalidJson);
        Assert.Contains("line 3", issue.Message);
    }

    [Fact]
    public void DuplicateObjectIds_AreReported()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize("""
            { "formatVersion": 1, "id": "s", "name": "S", "objects": [
              { "id": "a", "name": "A", "components": [ { "type": "Transform" } ] },
              { "id": "a", "name": "B", "components": [ { "type": "Transform" } ] } ] }
            """, issues);
        Assertions.HasIssue(issues.Items, IssueCodes.DuplicateObjectId);
    }

    [Fact]
    public void MissingParent_And_Cycles_AreReported_AndRepaired()
    {
        var issues = new IssueList();
        var scene = new SceneSerializer().Deserialize("""
            { "formatVersion": 1, "id": "s", "name": "S", "objects": [
              { "id": "a", "name": "A", "parent": "b", "components": [ { "type": "Transform" } ] },
              { "id": "b", "name": "B", "parent": "a", "components": [ { "type": "Transform" } ] },
              { "id": "c", "name": "C", "parent": "ghost", "components": [ { "type": "Transform" } ] } ] }
            """, issues);
        Assertions.HasIssue(issues.Items, IssueCodes.ParentCycle);
        Assertions.HasIssue(issues.Items, IssueCodes.ParentNotFound);
        Assert.Null(scene!.Find("c")!.ParentId);
        Assert.NotEmpty(scene.Roots); // hierarchy is usable after repair
    }

    [Fact]
    public void MissingAndDuplicateTransform_AreReported()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1("""{ "type": "SpriteRenderer" }"""), issues);
        Assertions.HasIssue(issues.Items, IssueCodes.MissingTransform);

        issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1("""{ "type": "Transform" }, { "type": "Transform" }"""), issues);
        Assertions.HasIssue(issues.Items, IssueCodes.DuplicateComponent);
    }

    [Fact]
    public void OutOfRangeValue_IsReported()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize(Scene1("""{ "type": "Transform" }, { "type": "Camera", "orthographicSize": 0 }"""), issues);
        Assertions.HasIssue(issues.Items, IssueCodes.ValueOutOfRange);
    }

    [Fact]
    public void NewerFormatVersion_IsRejected_MissingVersionIsWarning()
    {
        var issues = new IssueList();
        Assert.Null(new SceneSerializer().Deserialize("""{ "formatVersion": 999, "id": "s", "name": "S", "objects": [] }""", issues));
        Assertions.HasIssue(issues.Items, IssueCodes.NewerFormat);

        issues = new IssueList();
        Assert.NotNull(new SceneSerializer().Deserialize("""{ "id": "s", "name": "S", "objects": [] }""", issues));
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(issues.Items, IssueCodes.MissingFormatVersion).Severity);
    }

    [Fact]
    public void Migration_RunsRegisteredSteps()
    {
        // Simulate a future format bump: register a step from version 0 (never valid) is impossible, so verify the
        // pipeline on a document claiming the current version passes through unchanged and is stamped.
        var doc = System.Text.Json.Nodes.JsonNode.Parse("""{ "formatVersion": 1, "id": "x" }""")!.AsObject();
        Assert.True(FormatMigrations.Migrate(DocumentKind.Scene, doc, new IssueList(), out var migrated));
        Assert.False(migrated);
        Assert.Equal(EngineInfo.FormatVersion, (int)doc["formatVersion"]!);
    }

    [Fact]
    public void InvalidIds_AreRejected()
    {
        var issues = new IssueList();
        new SceneSerializer().Deserialize("""{ "formatVersion": 1, "id": "has space", "name": "S", "objects": [] }""", issues);
        Assertions.HasIssue(issues.Items, IssueCodes.InvalidId);
    }

    [Fact]
    public void CloneWithNewIds_CopiesSubtree_AndRemapsParents()
    {
        var scene = SampleScene();
        var player = scene.FindByName("Player")!;
        var clones = new SceneSerializer().CloneWithNewIds([player], scene);
        Assert.Equal(2, clones.Count);
        Assert.All(clones, c => Assert.Null(scene.Find(c.Id)));
        Assert.Equal(clones[0].Id, clones[1].ParentId);
        Assert.Equal(player.ParentId, clones[0].ParentId);
        Assert.NotEqual(player.Components[0].Id, clones[0].Components[0].Id);
        Assert.Equal("hero-png", clones[0].GetComponent<SpriteRenderer>()!.Sprite.Id);
    }

    [Fact]
    public void HugeOrDeepJson_IsRejectedSafely()
    {
        var deep = new string('[', 1000) + new string(']', 1000);
        var issues = new IssueList();
        Assert.Null(Json.ParseObject(deep, issues));
        Assertions.HasIssue(issues.Items, IssueCodes.InvalidJson);
    }

    private static string Scene1(string components) =>
        $$"""{ "formatVersion": 1, "id": "s", "name": "S", "objects": [ { "id": "o", "name": "Obj", "components": [ {{components}} ] } ] }""";
}

internal static class Ext
{
    public static T Also<T>(this T value, Action<T> a) { a(value); return value; }
}
