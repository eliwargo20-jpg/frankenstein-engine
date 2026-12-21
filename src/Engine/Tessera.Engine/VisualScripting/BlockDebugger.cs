using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

/// <summary>A block in a script file: the script's id and the block's path in the document ("scripts[0].body[2]").</summary>
public readonly record struct BlockLocation(string Script, string Path);

/// <summary>One variable as the debugger shows it.</summary>
/// <param name="Scope">"object", "scene" or "global".</param>
/// <param name="Kind">The value's type: number, text, boolean, object, list, dictionary, vector or none.</param>
public sealed record DebugVariable(string Name, string Scope, string Kind, string Value);

/// <summary>A running script stack.</summary>
/// <param name="Stack">Path of the script stack in its document ("scripts[1]").</param>
/// <param name="At">Path of the block it ran last, or null before its first block.</param>
public sealed record DebugThread(string ObjectId, string ObjectName, string Script, string Stack, string? At, bool Waiting);

/// <summary>Where and why the game paused at a block.</summary>
/// <param name="Reason">"breakpoint" or "step".</param>
public sealed record DebugPause(string Reason, string ObjectId, string ObjectName, string Script, string ScriptName, string Path,
    IReadOnlyList<DebugVariable> Variables);

/// <summary>A block that failed while the game ran.</summary>
public sealed record DebugError(string ObjectId, string ObjectName, string Script, string Path, string Message);

/// <summary>
/// Pauses block scripts at breakpoints and steps through them one block at a time. Register one in
/// <see cref="GameServices"/> before the scene starts; without one, blocks run with no checks at all.
/// <para>
/// A breakpoint pauses the whole game right before the block runs, in the middle of the frame: nothing else moves until
/// <see cref="Continue"/> or <see cref="Step"/>. While paused, <see cref="WhilePaused"/> is called again and again on the game
/// thread so the host can keep its window alive and read commands; it returns false to stop the game, which ends the paused
/// script. Everything here runs on the game thread.
/// </para>
/// </summary>
public sealed class BlockDebugger
{
    private enum Resume { None, Continue, Step }

    private readonly HashSet<(string Script, string Path)> _breakpoints = new();
    private object? _stepThread;
    private Resume _resume;

    /// <summary>Called repeatedly while paused at a block. Return false to stop the game. Null: breakpoints are reported but don't pause.</summary>
    public Func<bool>? WhilePaused { get; set; }

    /// <summary>Raised when the game pauses at a block.</summary>
    public event Action<DebugPause>? Paused;
    /// <summary>Raised when the game goes on after <see cref="Paused"/>.</summary>
    public event Action? Resumed;
    /// <summary>Raised when a block fails and its script is stopped.</summary>
    public event Action<DebugError>? ErrorReported;

    /// <summary>Where the game is paused now, or null while it runs.</summary>
    public DebugPause? Current { get; private set; }

    public IReadOnlyCollection<(string Script, string Path)> Breakpoints => _breakpoints;

    /// <summary>Replaces every breakpoint.</summary>
    public void SetBreakpoints(IEnumerable<BlockLocation> locations)
    {
        _breakpoints.Clear();
        foreach (var l in locations) _breakpoints.Add((l.Script, l.Path));
    }

    /// <summary>Goes on after a pause.</summary>
    public void Continue() { if (Current is not null) _resume = Resume.Continue; }

    /// <summary>Goes on after a pause and pauses again before the next block of the same script run.</summary>
    public void Step() { if (Current is not null) _resume = Resume.Step; }

    /// <summary>Called by every block sequence before each statement.</summary>
    internal void Before(BlockContext c, CStmt s)
    {
        var thread = c.Thread;
        if (thread is not null) thread.At = s;
        if (_stepThread is not null)
        {
            if (!ReferenceEquals(thread, _stepThread)) return;
            Pause(c, s, "step");
        }
        else if (_breakpoints.Count > 0 && _breakpoints.Contains((c.Program.Document.Id, s.Path)))
            Pause(c, s, "breakpoint");
    }

    private void Pause(BlockContext c, CStmt s, string reason)
    {
        _stepThread = null;
        _resume = Resume.None;
        var doc = c.Program.Document;
        Current = new DebugPause(reason, c.Self.Id, c.Self.Name, doc.Id, doc.Name, s.Path, Variables(c.Self));
        Paused?.Invoke(Current);
        if (WhilePaused is not { } wait)
        {
            Current = null;
            return;
        }
        while (_resume == Resume.None)
        {
            if (!wait())
            {
                Current = null;
                throw new DebugStopException();
            }
        }
        if (_resume == Resume.Step) _stepThread = c.Thread;
        Current = null;
        Resumed?.Invoke();
    }

    internal void ReportError(BlockContext c, string path, string message) =>
        ErrorReported?.Invoke(new DebugError(c.Self.Id, c.Self.Name, c.Program.Document.Id, path, message));

    /// <summary>Every running script stack in the scene.</summary>
    public IReadOnlyList<DebugThread> Threads(Scene scene)
    {
        var list = new List<DebugThread>();
        foreach (var o in scene.Objects)
            foreach (var vs in o.GetComponents<VisualScript>())
            {
                if (vs.DebugDocument is not { } doc) continue;
                foreach (var t in vs.DebugThreads)
                    list.Add(new DebugThread(o.Id, o.Name, doc.Id, t.Script.Path, t.At?.Path, t.IsWaiting));
            }
        return list;
    }

    /// <summary>The variables an object's block scripts see: its own, then the scene's and the game's.</summary>
    public static IReadOnlyList<DebugVariable> Variables(GameObject obj)
    {
        var list = new List<DebugVariable>();
        foreach (var vs in obj.GetComponents<VisualScript>())
            foreach (var (name, value) in vs.DebugVariables())
                if (!list.Any(v => v.Scope == "object" && string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
                    list.Add(Describe(name, "object", value));
        var shared = SharedVariables.For(obj.GetComponents<VisualScript>().FirstOrDefault()?.Game);
        foreach (var (name, value) in shared.All(VariableScope.Scene).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
            list.Add(Describe(name, "scene", value));
        foreach (var (name, value) in shared.All(VariableScope.Global).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase))
            list.Add(Describe(name, "global", value));
        return list;
    }

    /// <summary>Longest value text sent to the editor.</summary>
    public const int MaxValueLength = 300;

    private static DebugVariable Describe(string name, string scope, BlockValue v)
    {
        var text = v.AsText();
        if (text.Length > MaxValueLength) text = text[..MaxValueLength] + "…";
        return new DebugVariable(name, scope, v.Type.ToString().ToLowerInvariant(), text);
    }
}
