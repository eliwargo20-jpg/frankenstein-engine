using Avalonia.Threading;
using Tessera.Debugging;
using Tessera.Editor.Debugger;

namespace Tessera.Editor.MainWindow;

/// <summary>Profiler: the running game measures itself while the Profiler tab can be seen.</summary>
public partial class MainWindow
{
    private void SetupProfiler()
    {
        _play.ProfileMessage += json => Dispatcher.UIThread.Post(() =>
        {
            if (ProfileChannel.Read(json) is { } r) Bottom.Profiler.Show(r.Report, r.Counts);
        });
        _play.StateChanged += state => Dispatcher.UIThread.Post(() =>
        {
            Bottom.Profiler.SetRunning(state is PlayState.Playing or PlayState.Paused, state == PlayState.Paused);
            UpdateProfiling();
        });
        Bottom.TabChanged += UpdateProfiling;
        Bottom.Profiler.RevealRequested += RevealProfiled;
        Bottom.Profiler.ObjectRequested += RevealObject;
    }

    /// <summary>Measuring costs a little time, so the game does it only while someone looks.</summary>
    private void UpdateProfiling() => _play.SetProfiling(Bottom.IsProfilerOpen && _settings.ShowBottomPanel && !_drawMode);

    private void ShowProfiler()
    {
        ShowBottom();
        Bottom.ShowProfiler();
    }

    private void RevealProfiled(ProfileItem item)
    {
        if (_session is null) return;
        switch (item.Kind)
        {
            case ProfileKind.Script:
                Navigate(Destination.Logic);
                if (!_blocks.OpenScriptById(item.Id)) SetStatus($"The script '{item.Name}' is not in the project any more.");
                break;
            case ProfileKind.Effect when _session.Project.Assets.Get(item.Id) is not null: EditEffect(item.Id); break;
            case ProfileKind.Effect or ProfileKind.Body: RevealObject(item.Id); break;
            default: SetStatus($"{item.Name} is a component. It took the longest on '{item.TopObject}'."); break;
        }
    }

    private void RevealObject(string id)
    {
        if (_session?.Scene.Find(id) is not { } o) { SetStatus("That object is not in the open scene. It was made while the game ran, or belongs to another scene."); return; }
        Navigate(Destination.Scene);
        _session.Select(o);
    }
}
