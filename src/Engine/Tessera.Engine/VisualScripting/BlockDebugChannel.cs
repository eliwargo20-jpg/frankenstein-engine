using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

/// <summary>
/// The text protocol between the editor and a game it started, for <see cref="BlockDebugger"/>. Each message is one line.
/// <para>Editor to game:</para>
/// <list type="bullet">
/// <item><c>debug-breakpoints [["scriptId","scripts[0].body[2]"], ...]</c>: replaces every breakpoint.</item>
/// <item><c>debug-continue</c>, <c>debug-step</c>: go on after a pause at a block.</item>
/// <item><c>debug-watch objectId</c>: which object's variables to send (empty: none besides a paused one).</item>
/// </list>
/// <para>Game to editor: <c>[debug] {json}</c> with <c>"type"</c> one of <c>paused</c>, <c>resumed</c>, <c>threads</c>,
/// <c>watch</c> and <c>error</c>.</para>
/// </summary>
public sealed class BlockDebugChannel
{
    /// <summary>Start of every line the game sends.</summary>
    public const string Prefix = "[debug] ";
    /// <summary>Seconds between two reports of running scripts and watched variables.</summary>
    public const double ReportInterval = 0.2;

    private readonly BlockDebugger _debugger;
    private readonly Func<Scene?> _scene;
    private readonly Action<string> _send;
    private string _watch = "";
    private double _sinceReport = ReportInterval;
    private string _lastThreads = "";
    private string _lastWatch = "";

    public BlockDebugChannel(BlockDebugger debugger, Func<Scene?> scene, Action<string> send)
    {
        _debugger = debugger;
        _scene = scene;
        _send = send;
        debugger.Paused += p => Send(new JsonObject
        {
            ["type"] = "paused", ["reason"] = p.Reason, ["object"] = p.ObjectId, ["objectName"] = p.ObjectName,
            ["script"] = p.Script, ["scriptName"] = p.ScriptName, ["path"] = p.Path, ["variables"] = Vars(p.Variables),
        });
        debugger.Resumed += () => Send(new JsonObject { ["type"] = "resumed" });
        debugger.ErrorReported += e => Send(new JsonObject
        {
            ["type"] = "error", ["object"] = e.ObjectId, ["objectName"] = e.ObjectName, ["script"] = e.Script, ["path"] = e.Path, ["message"] = e.Message,
        });
    }

    /// <summary>Handles one command line. Returns false when it is not a debugger command.</summary>
    public bool Handle(string line)
    {
        var space = line.IndexOf(' ');
        var word = space < 0 ? line : line[..space];
        var rest = space < 0 ? "" : line[(space + 1)..].Trim();
        switch (word)
        {
            case "debug-continue": _debugger.Continue(); return true;
            case "debug-step": _debugger.Step(); return true;
            case "debug-watch": _watch = rest; _lastWatch = ""; _sinceReport = ReportInterval; return true;
            case "debug-breakpoints":
                _debugger.SetBreakpoints(ParseBreakpoints(rest));
                return true;
            default: return false;
        }
    }

    /// <summary>Reads <c>[["script","path"], ...]</c>; anything malformed is skipped.</summary>
    public static IReadOnlyList<BlockLocation> ParseBreakpoints(string json)
    {
        var list = new List<BlockLocation>();
        try
        {
            if (JsonNode.Parse(json.Length == 0 ? "[]" : json) is not JsonArray items) return list;
            foreach (var item in items)
                if (item is JsonArray { Count: 2 } pair && pair[0]?.GetValueKind() == JsonValueKind.String && pair[1]?.GetValueKind() == JsonValueKind.String)
                    list.Add(new BlockLocation(pair[0]!.GetValue<string>(), pair[1]!.GetValue<string>()));
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>Writes the breakpoint command the editor sends.</summary>
    public static string BreakpointsCommand(IEnumerable<BlockLocation> locations) =>
        "debug-breakpoints " + new JsonArray(locations.Select(l => (JsonNode)new JsonArray(l.Script, l.Path)).ToArray()).ToJsonString();

    /// <summary>Call once per frame with the real time it took; reports running scripts and watched variables a few times a second.</summary>
    public void AfterFrame(double seconds)
    {
        _sinceReport += seconds;
        if (_sinceReport < ReportInterval) return;
        _sinceReport = 0;
        Report();
    }

    /// <summary>Sends the running scripts and the watched object's variables, each only when it changed.</summary>
    public void Report()
    {
        if (_scene() is not { } scene) return;
        var threads = new JsonArray(_debugger.Threads(scene).Select(t => (JsonNode)new JsonObject
        {
            ["object"] = t.ObjectId, ["objectName"] = t.ObjectName, ["script"] = t.Script, ["stack"] = t.Stack, ["at"] = t.At, ["waiting"] = t.Waiting,
        }).ToArray());
        var text = threads.ToJsonString();
        if (text != _lastThreads)
        {
            _lastThreads = text;
            Send(new JsonObject { ["type"] = "threads", ["threads"] = threads });
        }
        if (_watch.Length > 0)
        {
            var obj = scene.Find(_watch);
            var watch = new JsonObject
            {
                ["type"] = "watch", ["object"] = _watch, ["objectName"] = obj?.Name, ["exists"] = obj is not null,
                ["variables"] = obj is null ? new JsonArray() : Vars(BlockDebugger.Variables(obj)),
            };
            var json = watch.ToJsonString();
            if (json != _lastWatch) { _lastWatch = json; Send(watch); }
        }
    }

    private static JsonArray Vars(IEnumerable<DebugVariable> vars) => new(vars.Select(v => (JsonNode)new JsonObject
    {
        ["name"] = v.Name, ["scope"] = v.Scope, ["kind"] = v.Kind, ["value"] = v.Value,
    }).ToArray());

    private void Send(JsonObject message) => _send(Prefix + message.ToJsonString());
}
