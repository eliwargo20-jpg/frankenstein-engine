using System.Numerics;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Vectors, dictionaries and "for each" in the block language (milestone 1 of the block-only plan).</summary>
public class BlockLanguageTests
{
    private const string Vars = """
        [ { "name": "t" }, { "name": "n" }, { "name": "item" },
          { "name": "bag", "default": ["a", "b", "c"] }, { "name": "out", "default": [] },
          { "name": "inv", "default": { "sword": 1, "coins": 50 } } ]
        """;

    private static string Set(string variable, string value) => $$"""{ "block": "variables.set", "inputs": { "variable": "{{variable}}", "value": {{value}} } }""";

    private static VisualScript Run(string body, string variables = Vars, int frames = 2)
    {
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("[" + body + "]", variables), new Vector2(1, 2));
        h.Frames(frames);
        return s;
    }

    private static CompiledBlockScript Compile(string body, string variables = Vars) =>
        BlockCompiler.Compile(BlockHarness.Parse(BlockHarness.Script("[" + body + "]", variables)), new IssueList());

    // ---- vectors ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{ "block": "vectors.make", "inputs": { "x": 3, "y": 4 } }""", "(3, 4)")]
    [InlineData("""{ "block": "vectors.make", "inputs": { "x": 1, "y": 2, "z": 3 } }""", "(1, 2, 3)")]
    [InlineData("""{ "block": "vectors.add", "inputs": { "a": "1, 2", "b": "3, 4" } }""", "(4, 6)")]
    [InlineData("""{ "block": "vectors.subtract", "inputs": { "a": "1, 2", "b": "3, 4" } }""", "(-2, -2)")]
    [InlineData("""{ "block": "vectors.scale", "inputs": { "vector": "1, -2", "amount": 3 } }""", "(3, -6)")]
    [InlineData("""{ "block": "vectors.length", "inputs": { "vector": "3, 4" } }""", "5")]
    [InlineData("""{ "block": "vectors.normalize", "inputs": { "vector": "0, 5" } }""", "(0, 1)")]
    [InlineData("""{ "block": "vectors.normalize", "inputs": { "vector": "0, 0" } }""", "(0, 0)")]
    [InlineData("""{ "block": "vectors.distance", "inputs": { "a": "1, 1", "b": "4, 5" } }""", "5")]
    [InlineData("""{ "block": "vectors.part", "inputs": { "part": "y", "vector": "7, 8, 9" } }""", "8")]
    [InlineData("""{ "block": "vectors.part", "inputs": { "part": "z", "vector": "(7, 8, 9)" } }""", "9")]
    [InlineData("""{ "block": "vectors.angle", "inputs": { "vector": "0, 1" } }""", "90")]
    [InlineData("""{ "block": "vectors.fromAngle", "inputs": { "degrees": 180 } }""", "(-1, 0)")]
    [InlineData("""{ "block": "vectors.myPosition" }""", "(1, 2)")]
    public void VectorReporters(string value, string expected) =>
        Assert.Equal(expected, Run(Set("t", value)).GetVariable("t").AsText());

    [Fact]
    public void VectorsStayVectors_InVariables()
    {
        var v = Run(Set("t", """{ "block": "vectors.make", "inputs": { "x": 3, "y": 4 } }""")).GetVariable("t");
        Assert.Equal(BlockType.Vector, v.Type);
        Assert.Equal(new Vector3(3, 4, 0), v.AsVector());
    }

    [Fact]
    public void PositionBlocks_TakeAndGiveVectors()
    {
        var h = new BlockHarness();
        var (_, other) = h.Spawn("Target", BlockHarness.Script("[]", id: "target"), new Vector2(10, 0));
        var (me, s) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "vectors.goTo", "inputs": { "position": "5, 6" } },
              { "block": "vectors.moveBy", "inputs": { "offset": { "block": "vectors.make", "inputs": { "x": 1, "y": -1 } } } },
              { "block": "variables.set", "inputs": { "variable": "t", "value": { "block": "vectors.positionOf", "inputs": { "object": "Target" } } } },
              { "block": "variables.set", "inputs": { "variable": "n", "value": { "block": "vectors.distance", "inputs": { "a": { "block": "vectors.myPosition" }, "b": { "block": "vectors.positionOf", "inputs": { "object": "Target" } } } } } } ]
            """, """[ { "name": "t" }, { "name": "n" } ]"""));
        h.Frames(2);
        Assert.Equal(new Vector3(6, 5, 0), me.Transform!.Position);
        Assert.Equal("(10, 0)", s.GetVariable("t").AsText());
        Assert.Equal(Vector2.Distance(new(6, 5), new(10, 0)), s.GetVariable("n").AsNumber(), 4);
    }

    [Fact]
    public void BadVectors_AreReportedWhenCompiling()
    {
        var text = Compile(Set("t", """{ "block": "vectors.length", "inputs": { "vector": "three" } }"""));
        Assert.Contains(text.Issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("vector"));
        var number = Compile(Set("t", """{ "block": "vectors.length", "inputs": { "vector": { "block": "vectors.length", "inputs": { "vector": "1, 1" } } } }"""));
        Assert.Contains(number.Issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch);
        var asNumber = Compile("""{ "block": "movement.moveBy", "inputs": { "dx": { "block": "vectors.myPosition" } } }""");
        Assert.Contains(asNumber.Issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("vector"));
    }

    // ---- dictionaries -----------------------------------------------------------------------------------------

    [Fact]
    public void Dictionary_SetGetHasRemoveSize()
    {
        var s = Run("""
            { "block": "dictionaries.set", "inputs": { "key": "shield", "value": 2, "dictionary": "inv" } },
            { "block": "dictionaries.change", "inputs": { "key": "Coins", "amount": 25, "dictionary": "inv" } },
            { "block": "dictionaries.change", "inputs": { "key": "gems", "amount": 1, "dictionary": "inv" } },
            { "block": "dictionaries.remove", "inputs": { "key": "sword", "dictionary": "inv" } },
            { "block": "variables.set", "inputs": { "variable": "t", "value": { "block": "dictionaries.get", "inputs": { "key": "COINS", "dictionary": "inv" } } } },
            { "block": "variables.set", "inputs": { "variable": "n", "value": { "block": "dictionaries.size", "inputs": { "dictionary": "inv" } } } },
            { "block": "variables.set", "inputs": { "variable": "item", "value": { "block": "dictionaries.has", "inputs": { "dictionary": "inv", "key": "sword" } } } }
            """);
        Assert.Equal("75", s.GetVariable("t").AsText());
        Assert.Equal(3, s.GetVariable("n").AsNumber());
        Assert.False(s.GetVariable("item").AsBool());
        Assert.Equal("{coins: 75, shield: 2, gems: 1}", s.GetVariable("inv").AsText());
    }

    [Fact]
    public void Dictionary_MissingKeyIsEmpty_AndKeysGoIntoAList()
    {
        var s = Run("""
            { "block": "variables.set", "inputs": { "variable": "t", "value": { "block": "dictionaries.get", "inputs": { "key": "nope", "dictionary": "inv" } } } },
            { "block": "dictionaries.keys", "inputs": { "dictionary": "inv", "list": "out" } }
            """);
        Assert.Equal("", s.GetVariable("t").AsText());
        Assert.Equal("sword, coins", s.GetVariable("out").AsText());
    }

    [Fact]
    public void Dictionary_IsKeptBetweenFrames()
    {
        var s = Run("""
            { "block": "logic.forever", "branches": { "body": [ { "block": "dictionaries.change", "inputs": { "key": "ticks", "amount": 1, "dictionary": "inv" } } ] } }
            """, frames: 5);
        Assert.Equal("5", s.GetVariable("inv").AsDictionary()!.Get("ticks").AsText());
    }

    [Fact]
    public void Dictionary_SavesAndLoads_AndRunningNeverEditsTheDocument()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("[]", Vars));
        var dict = doc.Variables.Single(v => v.Name == "inv");
        Assert.True(dict.IsDictionary);
        var again = BlockHarness.Parse(doc.ToJson().ToJsonString());
        Assert.Equal("{sword: 1, coins: 50}", again.Variables.Single(v => v.Name == "inv").Default.AsText());
        Assert.Equal(BlockCodeParser_Comparable(doc), BlockCodeParser_Comparable(again));

        var h = new BlockHarness();
        h.Spawn("A", BlockHarness.Script("""[ { "block": "dictionaries.clear", "inputs": { "dictionary": "inv" } } ]""", Vars, id: "d"));
        h.Frames(2);
        Assert.Equal(2, h.Library.Get("d")!.Variables.Single(v => v.Name == "inv").Default.AsDictionary()!.Count);
    }

    private static string BlockCodeParser_Comparable(BlockScriptDocument d) => d.ToJson().ToJsonString();

    [Fact]
    public void Dictionaries_AndForEach_SurviveTheInternalTextForm()
    {
        var doc = BlockHarness.Parse(BlockHarness.Script("""
            [ { "block": "lists.forEach", "inputs": { "variable": "item", "list": "bag" }, "branches": { "body": [
                { "block": "dictionaries.change", "inputs": { "key": { "var": "item" }, "amount": 1, "dictionary": "inv" } } ] } } ]
            """, Vars));
        Assert.True(BlockCode.CanShow(doc), BlockCode.Print(doc));
        Assert.Contains("{\"sword\": 1, \"coins\": 50}", BlockCode.Print(doc));
    }

    [Fact]
    public void Dictionaries_CantBeSetLikeAValue_NorUsedAsLists()
    {
        Assert.Contains(Compile(Set("inv", "1")).Issues, i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("dictionary"));
        Assert.Contains(Compile("""{ "block": "lists.add", "inputs": { "item": 1, "list": "inv" } }""").Issues,
            i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("not a list"));
        Assert.Contains(Compile("""{ "block": "dictionaries.clear", "inputs": { "dictionary": "bag" } }""").Issues,
            i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("not a dictionary"));
    }

    // ---- for each ---------------------------------------------------------------------------------------------

    [Fact]
    public void ForEach_VisitsEveryItemInOrder_OneFramePerItem()
    {
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "lists.forEach", "inputs": { "variable": "item", "list": "bag" }, "branches": { "body": [
                { "block": "lists.add", "inputs": { "item": { "var": "item" }, "list": "out" } } ] } } ]
            """, Vars));
        h.Frames(1);
        Assert.Equal("a", s.GetVariable("out").AsText());
        h.Frames(3);
        Assert.Equal("a, b, c", s.GetVariable("out").AsText());
        Assert.Equal("c", s.GetVariable("item").AsText());
    }

    [Fact]
    public void ForEach_WalksACopy_SoChangingTheListCantMakeItEndless()
    {
        var s = Run("""
            { "block": "lists.forEach", "inputs": { "variable": "item", "list": "bag" }, "branches": { "body": [
                { "block": "lists.add", "inputs": { "item": "more", "list": "bag" } },
                { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } } ] } }
            """, frames: 10);
        Assert.Equal(3, s.GetVariable("n").AsNumber());
        Assert.Equal(6, s.GetVariable("bag").AsList()!.Count);
    }

    [Fact]
    public void ForEach_CanBeStopped_AndWorksInsideInstantCustomBlocks()
    {
        const string fn = """
            [ { "name": "total", "instant": true, "returns": "number", "locals": [ { "name": "x" }, { "name": "sum" } ], "body": [
                { "block": "lists.forEach", "inputs": { "variable": "x", "list": "nums" }, "branches": { "body": [
                    { "block": "variables.change", "inputs": { "variable": "sum", "amount": { "var": "x" } } } ] } },
                { "block": "functions.return", "inputs": { "value": { "var": "sum" } } } ] } ]
            """;
        var vars = """[ { "name": "t" }, { "name": "n" }, { "name": "item" }, { "name": "nums", "default": [1, 2, 3, 4] } ]""";
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "t", "value": { "block": "functions.call", "function": "total" } } },
              { "block": "lists.forEach", "inputs": { "variable": "item", "list": "nums" }, "branches": { "body": [
                  { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } },
                  { "block": "logic.if", "inputs": { "condition": { "block": "logic.equals", "inputs": { "a": { "var": "item" }, "b": 2 } } },
                    "branches": { "then": [ { "block": "logic.stop" } ] } } ] } } ]
            """, vars, fn));
        h.Frames(10);
        Assert.Equal(10, s.GetVariable("t").AsNumber());
        Assert.Equal(2, s.GetVariable("n").AsNumber());
    }

    [Fact]
    public void ForEach_NeedsAPlainVariableAndAList()
    {
        Assert.Contains(Compile("""{ "block": "lists.forEach", "inputs": { "variable": "bag", "list": "bag" } }""").Issues,
            i => i.Code == VisualScriptIssueCodes.TypeMismatch);
        Assert.Contains(Compile("""{ "block": "lists.forEach", "inputs": { "variable": "item", "list": "t" } }""").Issues,
            i => i.Code == VisualScriptIssueCodes.TypeMismatch && i.Message.Contains("not a list"));
    }

    // ---- a small game made only of blocks ---------------------------------------------------------------------

    /// <summary>
    /// Acceptance test for milestone 1: a game with no C# at all. A runner walks to each waypoint in a list using
    /// vector blocks, counts visits in a dictionary, then broadcasts "finished"; a flag object hears it and records the win.
    /// </summary>
    [Fact]
    public void BlockOnlyGame_ReachesItsGoal()
    {
        const string runnerVars = """
            [ { "name": "waypoint" }, { "name": "route", "default": ["3, 0", "3, 4", "0, 4"] }, { "name": "visits", "default": {} } ]
            """;
        const string runner = """
            [ { "block": "lists.forEach", "inputs": { "variable": "waypoint", "list": "route" }, "branches": { "body": [
                { "block": "logic.repeatUntil", "inputs": { "condition": { "block": "logic.lessThan", "inputs": {
                    "a": { "block": "vectors.distance", "inputs": { "a": { "block": "vectors.myPosition" }, "b": { "var": "waypoint" } } }, "b": 0.01 } } },
                  "branches": { "body": [
                    { "block": "logic.ifElse", "inputs": { "condition": { "block": "logic.lessThan", "inputs": {
                        "a": { "block": "vectors.distance", "inputs": { "a": { "block": "vectors.myPosition" }, "b": { "var": "waypoint" } } }, "b": 0.25 } } },
                      "branches": {
                        "then": [ { "block": "vectors.goTo", "inputs": { "position": { "var": "waypoint" } } } ],
                        "else": [ { "block": "vectors.moveBy", "inputs": { "offset": { "block": "vectors.scale", "inputs": {
                            "vector": { "block": "vectors.normalize", "inputs": { "vector": { "block": "vectors.subtract", "inputs": { "a": { "var": "waypoint" }, "b": { "block": "vectors.myPosition" } } } } },
                            "amount": 0.25 } } } } ] } } ] } },
                { "block": "dictionaries.set", "inputs": { "key": { "var": "waypoint" }, "value": true, "dictionary": "visits" } } ] } },
              { "block": "events.broadcast", "inputs": { "message": "finished" } } ]
            """;
        const string flag = """
            [ { "block": "variables.set", "inputs": { "variable": "won", "value": true } } ]
            """;
        var h = new BlockHarness();
        var (runnerObj, r) = h.Spawn("Runner", BlockHarness.Script(runner, runnerVars, id: "runner"));
        var (_, f) = h.Spawn("Flag", BlockHarness.Script(flag, """[ { "name": "won", "scope": "scene", "default": false } ]""", id: "flag",
            evt: """{ "block": "events.whenMessage", "inputs": { "message": "finished" } }"""));
        h.Frames(30);
        Assert.False(f.GetVariable("won").AsBool()); // still walking
        h.Frames(120);
        Assert.True(f.GetVariable("won").AsBool());
        Assert.Equal(new Vector3(0, 4, 0), runnerObj.Transform!.Position);
        Assert.Equal(3, r.GetVariable("visits").AsDictionary()!.Count);
    }
}
