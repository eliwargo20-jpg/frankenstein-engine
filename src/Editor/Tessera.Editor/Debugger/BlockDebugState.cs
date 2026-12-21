using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.VisualScripting;

namespace Tessera.Editor.Debugger;

/// <summary>Where the game is paused at a block, as the game reported it.</summary>
public sealed record BlockPauseInfo(string Reason, string ObjectId, string ObjectName, string Script, string ScriptName, string Path,
    IReadOnlyList<DebugVariable> Variables);

/// <summary>A block that failed while the game ran.</summary>
public sealed record BlockErrorInfo(string ObjectName, string Script, string Path, string Message);

/// <summary>
/// What the editor knows about the block scripts of the running game: where it is paused, which blocks run, the watched
/// object's variables and failed blocks. Fed with the <c>[debug] {json}</c> lines of <see cref="BlockDebugChannel"/>.
/// Not thread-safe: call <see cref="Apply"/> on the UI thread.
/// </summary>
public sealed class BlockDebugState
{
    /// <summary>Failed blocks kept for the Debugger tab.</summary>
    public const int MaxErrors = 100;

    private readonly List<DebugThread> _threads = new();
    private readonly List<BlockErrorInfo> _errors = new();

    public BlockPauseInfo? Paused { get; private set; }
    public IReadOnlyList<DebugThread> Threads => _threads;
    public IReadOnlyList<BlockErrorInfo> Errors => _errors;
    /// <summary>The watched object's name and variables (null until the game sends them).</summary>
    public string? WatchName { get; private set; }
    public bool WatchExists { get; private set; }
    public IReadOnlyList<DebugVariable> WatchVariables { get; private set; } = [];

    /// <summary>Raised after any change.</summary>
    public event Action? Changed;

    /// <summary>Forgets everything (a new game starts or the game stopped).</summary>
    public void Reset(bool keepErrors = false)
    {
        Paused = null;
        _threads.Clear();
        if (!keepErrors) _errors.Clear();
        WatchName = null;
        WatchExists = false;
        WatchVariables = [];
        Changed?.Invoke();
    }

    /// <summary>Applies one message (the JSON after <see cref="BlockDebugChannel.Prefix"/>). Returns false when it isn't one.</summary>
    public bool Apply(string json)
    {
        JsonObject? m;
        try { m = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return false; }
        if (m is null) return false;
        switch (Str(m, "type"))
        {
            case "paused":
                Paused = new BlockPauseInfo(Str(m, "reason"), Str(m, "object"), Str(m, "objectName"), Str(m, "script"), Str(m, "scriptName"),
                    Str(m, "path"), Vars(m["variables"]));
                break;
            case "resumed":
                Paused = null;
                break;
            case "threads":
                _threads.Clear();
                if (m["threads"] is JsonArray ts)
                    foreach (var t in ts.OfType<JsonObject>())
                        _threads.Add(new DebugThread(Str(t, "object"), Str(t, "objectName"), Str(t, "script"), Str(t, "stack"),
                            t["at"]?.GetValueKind() == JsonValueKind.String ? Str(t, "at") : null, t["waiting"]?.GetValueKind() == JsonValueKind.True));
                break;
            case "watch":
                WatchName = Str(m, "objectName");
                WatchExists = m["exists"]?.GetValueKind() == JsonValueKind.True;
                WatchVariables = Vars(m["variables"]);
                break;
            case "error":
                _errors.Add(new BlockErrorInfo(Str(m, "objectName"), Str(m, "script"), Str(m, "path"), Str(m, "message")));
                if (_errors.Count > MaxErrors) _errors.RemoveAt(0);
                break;
            default:
                return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Paths of blocks running now in a script (the block each running stack ran last).</summary>
    public IEnumerable<string> RunningPaths(string scriptId) =>
        _threads.Where(t => t.Script == scriptId && t.At is not null).Select(t => t.At!);

    private static string Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    private static IReadOnlyList<DebugVariable> Vars(JsonNode? node)
    {
        if (node is not JsonArray a) return [];
        return a.OfType<JsonObject>().Select(v => new DebugVariable(Str(v, "name"), Str(v, "scope"), Str(v, "kind"), Str(v, "value"))).ToList();
    }

    /// <summary>A friendly sentence for where the game is paused.</summary>
    public static string Describe(BlockPauseInfo p) =>
        $"{(p.Reason == "step" ? "Stepped to" : "Stopped at")} a block of '{p.ScriptName}' on '{p.ObjectName}'.";
}
