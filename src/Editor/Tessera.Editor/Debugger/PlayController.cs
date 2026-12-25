using System.Diagnostics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.ProjectManager;

namespace Tessera.Editor.Debugger;

/// <summary>Play mode state.</summary>
public enum PlayState { Stopped, Starting, Playing, Paused }

/// <summary>
/// Runs the game in a separate process (this executable with --run-game) so a crashing game never takes the editor
/// down and editor and runtime stay decoupled. The current in-memory scene (including unsaved edits) is written to
/// ".tessera/play/" and passed to the runtime; the real scene file is not touched. Pause/resume/stop are sent as lines
/// on the child's standard input; its output is forwarded to the editor console.
/// </summary>
public sealed class PlayController
{
    private Process? _process;
    private bool _stopRequested;

    public PlayState State { get; private set; } = PlayState.Stopped;

    /// <summary>Raised on any state change (from any thread).</summary>
    public event Action<PlayState>? StateChanged;
    /// <summary>One line of runtime output (from any thread).</summary>
    public event Action<string, bool>? Output;
    /// <summary>The game process exited with this code (from any thread).</summary>
    public event Action<int>? Exited;
    /// <summary>One block-debugger message from the game: the JSON after <c>[debug] </c> (from any thread).</summary>
    public event Action<string>? DebugMessage;
    /// <summary>One report of the game's profiler: the JSON after <c>[profile] </c> (from any thread).</summary>
    public event Action<string>? ProfileMessage;

    /// <summary>Block breakpoints to set before the first frame of the next game.</summary>
    public IReadOnlyList<Tessera.VisualScripting.BlockLocation> StartBreakpoints { get; set; } = [];

    /// <summary>Starts the game. <paramref name="debugPhysics"/> passes --debug-physics so collider outlines are drawn from the first frame.
    /// <paramref name="startScene"/> starts in another scene; the open one is still played with its unsaved changes when the game goes there.</summary>
    public void Play(EditorSession session, bool debugPhysics = false, bool trustScripts = false, string? startScene = null)
    {
        if (State != PlayState.Stopped) return;
        var playDir = Path.Combine(session.Project.InternalPath, "play");
        var sceneFile = Path.Combine(playDir, session.Scene.Id + EngineInfo.SceneExtension);
        SafeFile.WriteAllText(sceneFile, session.SerializeForPlay());

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the editor executable.");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = session.Project.RootPath,
        };
        // A host started via 'dotnet FrankensteinEngine.dll' must pass the dll path first.
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "FrankensteinEngine.dll"));
        foreach (var a in new[] { "--run-game", session.Project.RootPath, "--scene-file", sceneFile, "--control-stdin" })
            psi.ArgumentList.Add(a);
        if (startScene is not null) { psi.ArgumentList.Add("--scene"); psi.ArgumentList.Add(startScene); }
        if (debugPhysics) psi.ArgumentList.Add("--debug-physics");
        var breakpointsFile = Path.Combine(playDir, "breakpoints.json");
        SafeFile.WriteAllText(breakpointsFile, Tessera.VisualScripting.BlockDebugChannel.BreakpointsCommand(StartBreakpoints)["debug-breakpoints ".Length..]);
        psi.ArgumentList.Add("--breakpoints-file");
        psi.ArgumentList.Add(breakpointsFile);
        if (trustScripts) psi.ArgumentList.Add("--trust-scripts");

        _stopRequested = _profiling = false;
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (e.Data == "[ready]") { SetState(PlayState.Playing); return; }
            if (e.Data.StartsWith(Tessera.VisualScripting.BlockDebugChannel.Prefix, StringComparison.Ordinal))
            {
                DebugMessage?.Invoke(e.Data[Tessera.VisualScripting.BlockDebugChannel.Prefix.Length..]);
                return;
            }
            if (e.Data.StartsWith(ProfileChannel.Prefix, StringComparison.Ordinal))
            {
                ProfileMessage?.Invoke(e.Data[ProfileChannel.Prefix.Length..]);
                return;
            }
            Output?.Invoke(e.Data, e.Data.StartsWith("[error]") || e.Data.StartsWith("error "));
        };
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) Output?.Invoke(e.Data, true); };
        p.Exited += (_, _) =>
        {
            var code = SafeExitCode(p);
            _process = null;
            SetState(PlayState.Stopped);
            Exited?.Invoke(code);
        };
        SetState(PlayState.Starting);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _process = p;
        Log.Info("play", $"Started game process {p.Id}.");
    }

    public void TogglePause()
    {
        if (State == PlayState.Playing) { Send("pause"); SetState(PlayState.Paused); }
        else if (State == PlayState.Paused) { Send("resume"); SetState(PlayState.Playing); }
    }

    /// <summary>Replaces the running game's block breakpoints.</summary>
    public void SetBreakpoints(IEnumerable<Tessera.VisualScripting.BlockLocation> locations) =>
        Send(Tessera.VisualScripting.BlockDebugChannel.BreakpointsCommand(locations));

    /// <summary>Goes on after the game paused at a block.</summary>
    public void ContinueFromBlock() => Send("debug-continue");

    /// <summary>Runs the paused block and pauses before the next block of the same script.</summary>
    public void StepBlock() => Send("debug-step");

    /// <summary>
    /// Runs one frame and pauses. While paused at a block, the rest of that frame runs and the game then stays paused.
    /// </summary>
    public void NextFrame(bool atBlock)
    {
        if (State == PlayState.Stopped || State == PlayState.Starting) return;
        if (atBlock) { Send("pause"); Send("debug-continue"); SetState(PlayState.Paused); return; }
        if (State == PlayState.Playing) { Send("pause"); SetState(PlayState.Paused); }
        Send("frame");
    }

    /// <summary>Which object's variables the game reports (empty: none).</summary>
    public void Watch(string objectId) => Send("debug-watch " + objectId);

    private bool _profiling;

    /// <summary>Makes the running game measure where its time goes, or stop that. Does nothing while no game runs.</summary>
    public void SetProfiling(bool on)
    {
        if (State is not (PlayState.Playing or PlayState.Paused) || on == _profiling) return;
        _profiling = on;
        Send(ProfileChannel.Command(on));
    }

    /// <summary>Asks the game to stop, killing it if it does not exit within 3 seconds.</summary>
    public async Task StopAsync()
    {
        var p = _process;
        if (p is null || _stopRequested) return;
        _stopRequested = true;
        Send("stop");
        var exited = await Task.Run(() => p.WaitForExit(3000));
        if (!exited)
        {
            try { p.Kill(entireProcessTree: true); Log.Warn("play", "Game did not stop in time and was terminated."); }
            catch (InvalidOperationException) { }
        }
    }

    private void Send(string command)
    {
        try { _process?.StandardInput.WriteLine(command); _process?.StandardInput.Flush(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
    }

    private void SetState(PlayState s)
    {
        State = s;
        StateChanged?.Invoke(s);
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch (InvalidOperationException) { return -1; }
    }
}
