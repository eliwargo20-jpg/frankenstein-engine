using System.Numerics;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Breakpoints, stepping, running scripts, variables and errors of the block debugger, run without a window.</summary>
public class BlockDebuggerTests
{
    private const string Vars = """[ { "name": "n" }, { "name": "t" } ]""";
    private static string Set(string v, string value) => $$"""{ "block": "variables.set", "inputs": { "variable": "{{v}}", "value": {{value}} } }""";

    /// <summary>A harness with a debugger whose pauses are answered by <paramref name="onPause"/> (true: continue, false: step).</summary>
    private static (BlockHarness H, BlockDebugger D, List<DebugPause> Pauses) Make(Func<DebugPause, string> onPause)
    {
        var h = new BlockHarness();
        var d = new BlockDebugger();
        var pauses = new List<DebugPause>();
        d.Paused += p => pauses.Add(p);
        d.WhilePaused = () =>
        {
            switch (onPause(d.Current!))
            {
                case "continue": d.Continue(); return true;
                case "step": d.Step(); return true;
                default: return false; // stop the game
            }
        };
        h.Services.Register(d);
        return (h, d, pauses);
    }

    [Fact]
    public void Breakpoint_PausesBeforeTheBlock_WithItsVariables()
    {
        VisualScript? s = null;
        double seen = -1;
        var (h, d, pauses) = Make(_ => { seen = s!.GetVariable("n").AsNumber(); return "continue"; });
        (_, s) = h.Spawn("Hero", BlockHarness.Script("[" + Set("n", "1") + "," + Set("n", "2") + "," + Set("n", "3") + "]", Vars));
        d.SetBreakpoints([new BlockLocation("s", "scripts[0].body[1]")]);
        h.Frames(2);
        var p = Assert.Single(pauses);
        Assert.Equal(("breakpoint", "Hero", "s", "scripts[0].body[1]"), (p.Reason, p.ObjectName, p.Script, p.Path));
        Assert.Equal(1, seen); // the block with the breakpoint had not run yet
        Assert.Contains(p.Variables, v => v is { Name: "n", Scope: "object", Value: "1", Kind: "number" });
        Assert.Equal(3, s.GetVariable("n").AsNumber());
        Assert.Null(d.Current);
    }

    [Fact]
    public void Breakpoints_BelongToOneScript()
    {
        var (h, d, pauses) = Make(_ => "continue");
        h.Spawn("A", BlockHarness.Script("[" + Set("n", "1") + "]", Vars, id: "a"));
        h.Spawn("B", BlockHarness.Script("[" + Set("n", "1") + "]", Vars, id: "b"));
        d.SetBreakpoints([new BlockLocation("b", "scripts[0].body[0]")]);
        h.Frames(2);
        Assert.Equal("B", Assert.Single(pauses).ObjectName);
    }

    [Fact]
    public void Step_GoesBlockByBlock_IntoLoops_AndAcrossFrames()
    {
        int steps = 0;
        var (h, d, pauses) = Make(_ => ++steps < 6 ? "step" : "continue");
        var (_, s) = h.Spawn("A", BlockHarness.Script("""
            [ { "block": "variables.set", "inputs": { "variable": "n", "value": 0 } },
              { "block": "logic.repeat", "inputs": { "times": 2 }, "branches": { "body": [
                  { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } } ] } },
              { "block": "variables.set", "inputs": { "variable": "t", "value": "done" } } ]
            """, Vars));
        d.SetBreakpoints([new BlockLocation("s", "scripts[0].body[0]")]);
        h.Frames(5);
        Assert.Equal(new[]
        {
            "scripts[0].body[0]", "scripts[0].body[1]", "scripts[0].body[1].branches.body[0]",
            "scripts[0].body[1].branches.body[0]", "scripts[0].body[2]",
        }, pauses.Select(p => p.Path));
        Assert.Equal(new[] { "breakpoint", "step", "step", "step", "step" }, pauses.Select(p => p.Reason));
        Assert.Equal("done", s.GetVariable("t").AsText());
    }

    [Fact]
    public void Breakpoints_WorkInsideInstantCustomBlocks()
    {
        const string fn = """
            [ { "name": "bump", "instant": true, "body": [ { "block": "variables.change", "inputs": { "variable": "n", "amount": 5 } } ] } ]
            """;
        var (h, d, pauses) = Make(_ => "continue");
        var (_, s) = h.Spawn("A", BlockHarness.Script("""[ { "block": "functions.call", "function": "bump" } ]""", Vars, fn));
        d.SetBreakpoints([new BlockLocation("s", "functions[0].body[0]")]);
        h.Frames(2);
        Assert.Single(pauses);
        Assert.Equal(5, s.GetVariable("n").AsNumber());
    }

    [Fact]
    public void StoppingWhilePaused_EndsThatScriptQuietly()
    {
        var errors = new List<string>();
        void Collect(Debugging.LogEntry e) { if (e.Level == Debugging.LogLevel.Error) errors.Add(e.Message); }
        Debugging.Log.Logged += Collect;
        try
        {
            var (h, d, _) = Make(_ => "stop");
            var (_, s) = h.Spawn("A", BlockHarness.Script("[" + Set("n", "1") + "," + Set("n", "2") + "]", Vars));
            d.SetBreakpoints([new BlockLocation("s", "scripts[0].body[1]")]);
            h.Frames(3);
            Assert.Equal(1, s.GetVariable("n").AsNumber());
            Assert.Equal(0, s.RunningCount);
            Assert.Empty(errors);
        }
        finally { Debugging.Log.Logged -= Collect; }
    }

    [Fact]
    public void WithoutAHost_BreakpointsAreOnlyReported()
    {
        var h = new BlockHarness();
        var d = new BlockDebugger();
        var pauses = new List<DebugPause>();
        d.Paused += pauses.Add;
        h.Services.Register(d);
        var (_, s) = h.Spawn("A", BlockHarness.Script("[" + Set("n", "1") + "]", Vars));
        d.SetBreakpoints([new BlockLocation("s", "scripts[0].body[0]")]);
        h.Frames(2);
        Assert.Single(pauses);
        Assert.Equal(1, s.GetVariable("n").AsNumber());
    }

    [Fact]
    public void FailingBlocks_AreReportedWithTheirPlace()
    {
        const string fn = """
            [ { "name": "spin", "instant": true, "body": [
                { "block": "logic.repeatUntil", "inputs": { "condition": false }, "branches": { "body": [
                    { "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } } ] } } ] } ]
            """;
        var (h, d, _) = Make(_ => "continue");
        var errors = new List<DebugError>();
        d.ErrorReported += errors.Add;
        h.Spawn("A", BlockHarness.Script("""[ { "block": "functions.call", "function": "spin" } ]""", Vars, fn));
        h.Frames(2);
        var e = Assert.Single(errors);
        Assert.Equal(("A", "s"), (e.ObjectName, e.Script));
        Assert.StartsWith("functions[0].body[0]", e.Path);
        Assert.Contains("stopped", e.Message);
    }

    [Fact]
    public void Threads_ShowWhatRuns_AndWhatWaits()
    {
        var (h, d, _) = Make(_ => "continue");
        h.Spawn("A", BlockHarness.Script("""[ { "block": "variables.set", "inputs": { "variable": "n", "value": 1 } }, { "block": "logic.wait", "inputs": { "seconds": 10 } } ]""", Vars));
        h.Frames(2);
        var t = Assert.Single(d.Threads(h.Scene));
        Assert.Equal(("A", "s", "scripts[0]", "scripts[0].body[1]", true), (t.ObjectName, t.Script, t.Stack, t.At, t.Waiting));
    }

    [Fact]
    public void Variables_IncludeSceneAndGameVariables()
    {
        var (h, _, _) = Make(_ => "continue");
        var (o, _) = h.Spawn("A", BlockHarness.Script("[" + Set("n", "\"hi\"") + "," + Set("g", """{ "block": "vectors.make", "inputs": { "x": 1, "y": 2 } }""") + "]",
            """[ { "name": "n" }, { "name": "s", "scope": "scene", "default": 4 }, { "name": "g", "scope": "global" } ]"""));
        h.Frames(2);
        var vars = BlockDebugger.Variables(o);
        Assert.Contains(vars, v => v is { Name: "n", Scope: "object", Kind: "text", Value: "hi" });
        Assert.Contains(vars, v => v is { Name: "s", Scope: "scene", Value: "4" });
        Assert.Contains(vars, v => v is { Name: "g", Scope: "global", Kind: "vector", Value: "(1, 2)" });
    }

    // ---- the text channel to the editor -------------------------------------------------------------------------

    [Fact]
    public void Channel_TakesCommands_AndSendsPausesThreadsAndWatches()
    {
        var sent = new List<string>();
        var h = new BlockHarness();
        var d = new BlockDebugger();
        BlockDebugChannel? channel = null;
        d.WhilePaused = () => channel!.Handle("debug-step") || true;
        int pausesSeen = 0;
        d.Paused += _ => { if (++pausesSeen >= 2) d.WhilePaused = () => channel!.Handle("debug-continue"); };
        channel = new BlockDebugChannel(d, () => h.Scene, sent.Add);
        h.Services.Register(d);
        var (o, _) = h.Spawn("A", BlockHarness.Script("[" + Set("n", "1") + "," + Set("n", "2") + "," + """{ "block": "logic.wait", "inputs": { "seconds": 5 } }""" + "]", Vars));

        Assert.True(channel.Handle(BlockDebugChannel.BreakpointsCommand([new BlockLocation("s", "scripts[0].body[0]")])));
        Assert.True(channel.Handle("debug-watch " + o.Id));
        Assert.False(channel.Handle("pause"));
        h.Frames(2);
        channel.Report();

        Assert.All(sent, l => Assert.StartsWith(BlockDebugChannel.Prefix, l));
        var types = sent.Select(l => System.Text.Json.Nodes.JsonNode.Parse(l[BlockDebugChannel.Prefix.Length..])!["type"]!.GetValue<string>()).ToList();
        Assert.Equal(["paused", "resumed", "paused", "resumed"], types.Take(4));
        Assert.Contains("threads", types);
        Assert.Contains("watch", types);
        Assert.Contains(sent, l => l.Contains("\"path\":\"scripts[0].body[1]\"") && l.Contains("\"reason\":\"step\""));
        Assert.Contains(sent, l => l.Contains("\"type\":\"watch\"") && l.Contains("\"name\":\"n\"") && l.Contains("\"value\":\"2\""));
    }

    [Theory]
    [InlineData("""[["a","scripts[0].body[1]"],["b","functions[0].body[0]"]]""", 2)]
    [InlineData("""[["a"],["b",3],"x",{"a":1}]""", 0)]
    [InlineData("not json", 0)]
    [InlineData("", 0)]
    public void Channel_ReadsBreakpointsSafely(string json, int count) =>
        Assert.Equal(count, BlockDebugChannel.ParseBreakpoints(json).Count);

    [Fact]
    public void BreakpointPaths_KeepTheirCase()
    {
        var list = BlockDebugChannel.ParseBreakpoints(BlockDebugChannel.BreakpointsCommand([new BlockLocation("MyScript", "scripts[0].body[0]")])["debug-breakpoints ".Length..]);
        Assert.Equal(new BlockLocation("MyScript", "scripts[0].body[0]"), Assert.Single(list));
    }
}
