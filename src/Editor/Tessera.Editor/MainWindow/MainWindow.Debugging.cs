using Avalonia.Threading;
using Tessera.Debugging;
using Tessera.Editor.Debugger;
using Tessera.VisualScripting;

namespace Tessera.Editor.MainWindow;

/// <summary>Block debugger: breakpoints from the Logic workspace, the Debugger tab and the running game, tied together.</summary>
public partial class MainWindow
{
    private readonly BlockDebugState _debug = new();

    private void SetupDebugger()
    {
        var view = Bottom.Debugger;
        view.ScriptName = _blocks.ScriptName;
        _play.DebugMessage += json => Dispatcher.UIThread.Post(() => OnDebugMessage(json));
        _play.StateChanged += state => Dispatcher.UIThread.Post(() =>
        {
            if (state == PlayState.Starting) _debug.Reset();
            else if (state == PlayState.Stopped)
            {
                if (_debug.Paused is not null) SetStatus("Ready");
                _debug.Reset(keepErrors: true);
            }
            else if (state == PlayState.Playing && TutorialWatch() is { } coin) _play.Watch(coin);
            else if (state == PlayState.Playing && view.WatchedId.Length > 0) _play.Watch(view.WatchedId);
            RefreshDebugger();
            TutorialPlayState(state);
        });
        _debug.Changed += RefreshDebugger;
        _debug.Changed += TutorialWatched;
        _blocks.BreakpointsChanged += () =>
        {
            if (_play.State is PlayState.Playing or PlayState.Paused) _play.SetBreakpoints(_blocks.Breakpoints());
        };
        view.ContinueRequested += ContinueGame;
        view.StepRequested += StepBlock;
        view.FrameRequested += NextFrame;
        view.WatchChanged += id => { if (_play.State != PlayState.Stopped) _play.Watch(id); };
        view.RevealRequested += (script, path) => RevealBlock(script, path);
    }

    private void OnDebugMessage(string json)
    {
        var wasPaused = _debug.Paused;
        if (!_debug.Apply(json)) return;
        if (_debug.Paused is { } p && !ReferenceEquals(p, wasPaused))
        {
            // Paused at a block: show it, and the variables of its object.
            RevealBlock(p.Script, p.Path);
            ShowBottom();
            Bottom.ShowDebugger();
            Bottom.Debugger.WatchObject(p.ObjectId);
            Activate();
            SetStatus(BlockDebugState.Describe(p) + " F10: next block · F8: continue · Shift+F10: next frame");
        }
        else if (wasPaused is not null && _debug.Paused is null) SetStatus("The game goes on.");
    }

    private void RefreshDebugger()
    {
        var running = _play.State is PlayState.Playing or PlayState.Paused;
        if (_session is not null)
            Bottom.Debugger.SetObjects(_session.Scene.Objects
                .Where(o => o.GetComponents<VisualScript>().Any())
                .Select(o => (o.Id, o.Name)));
        Bottom.Debugger.Show(_debug, running, pausedFrame: _play.State == PlayState.Paused && _debug.Paused is null);
        _blocks.ShowDebugState(running || _debug.Errors.Count > 0 ? _debug : null);
        UpdateState();
    }

    private void RevealBlock(string script, string path)
    {
        Navigate(Destination.Logic);
        if (!_blocks.RevealBlock(script, path))
            Log.Warn("debug", $"Could not find that block in '{_blocks.ScriptName(script)}' (was the script changed since the game started?).");
    }

    /// <summary>F8 / Continue: lets the game run on after a breakpoint, or after a pause.</summary>
    private void ContinueGame()
    {
        if (_debug.Paused is not null)
        {
            if (_play.State == PlayState.Paused) _play.TogglePause(); // also undo a plain pause made at the breakpoint
            _play.ContinueFromBlock();
        }
        else if (_play.State == PlayState.Paused) _play.TogglePause();
    }

    /// <summary>F10 / Next Block.</summary>
    private void StepBlock()
    {
        if (_debug.Paused is not null) _play.StepBlock();
    }

    /// <summary>Shift+F10 / Next Frame.</summary>
    private void NextFrame() => _play.NextFrame(atBlock: _debug.Paused is not null);

    /// <summary>F6 / pause button: at a breakpoint it continues instead.</summary>
    private void TogglePauseOrContinue()
    {
        if (_debug.Paused is not null) ContinueGame();
        else _play.TogglePause();
    }
}
