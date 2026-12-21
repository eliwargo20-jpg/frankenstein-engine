using System.Diagnostics;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.Updates;

namespace Tessera.Editor.MainWindow;

/// <summary>
/// Update checking: Help → Check for Updates, and a quiet check at start-up (at most once a day) that shows a bar when a
/// newer version is out. Downloading and installing only ever happen when the person clicks for it.
/// </summary>
public partial class MainWindow
{
    /// <summary>Set (to anything) to turn the start-up check off, e.g. in tests.</summary>
    public const string NoUpdateCheckVariable = "FRANKENSTEIN_NO_UPDATE_CHECK";

    private readonly UpdateService _updates = new(new GitHubCli());
    private UpdateRelease? _offeredUpdate;
    private bool _updateBusy;

    private void SetupUpdates()
    {
        MenuCheckUpdates.Click += async (_, _) => await CheckForUpdatesAsync(manual: true);
        MenuAutoUpdates.IsChecked = _settings.CheckForUpdates;
        MenuAutoUpdates.Click += (_, _) =>
        {
            _settings.CheckForUpdates = !_settings.CheckForUpdates;
            MenuAutoUpdates.IsChecked = _settings.CheckForUpdates;
            _settings.Save();
        };
        BtnUpdateInstall.Click += async (_, _) => { if (_offeredUpdate is { } r) await InstallUpdateAsync(r); };
        BtnUpdateSkip.Click += (_, _) =>
        {
            if (_offeredUpdate is { } r)
            {
                _settings.SkippedUpdateVersion = r.Version.ToString();
                _settings.Save();
            }
            HideUpdateBar();
        };
        BtnUpdateLater.Click += (_, _) => HideUpdateBar();
        Opened += async (_, _) =>
        {
            if (Environment.GetEnvironmentVariable(NoUpdateCheckVariable) is { Length: > 0 }) return;
            if (UpdateSchedule.IsDue(_settings.CheckForUpdates, _settings.LastUpdateCheckUtc, DateTime.UtcNow))
                await CheckForUpdatesAsync(manual: false);
        };
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        if (manual) SetStatus("Checking for updates…");
        UpdateCheckResult result;
        try { result = await _updates.CheckAsync(EngineInfo.Version); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            result = new UpdateCheckResult(UpdateStatus.Failed, ex.Message);
        }
        finally { _updateBusy = false; }

        if (result.Status is UpdateStatus.UpToDate or UpdateStatus.UpdateAvailable or UpdateStatus.NoReleases)
        {
            _settings.LastUpdateCheckUtc = DateTime.UtcNow; // problems are retried at the next start instead
            _settings.Save();
        }

        if (!manual)
        {
            if (UpdateSchedule.ShouldOffer(result, _settings.SkippedUpdateVersion)) ShowUpdateBar(result.Latest!);
            else if (result.Status is not (UpdateStatus.UpToDate or UpdateStatus.NoReleases)) Log.Info("editor", $"Update check: {result.Message}");
            return;
        }

        SetStatus(result.Title);
        if (result is { Status: UpdateStatus.UpdateAvailable, Latest: { } latest })
        {
            var answer = await Dialogs.Ask(this, result.Title, result.Message, "Download and Install", "Later");
            if (answer == "Download and Install") await InstallUpdateAsync(latest);
            else ShowUpdateBar(latest);
        }
        else
        {
            await Dialogs.Ask(this, result.Title, result.Message, "OK");
        }
    }

    private void ShowUpdateBar(UpdateRelease release)
    {
        _offeredUpdate = release;
        UpdateText.Text = $"Frankenstein Engine {release.Version} is available (you have {EngineInfo.Version}).";
        UpdateBar.IsVisible = true;
    }

    private void HideUpdateBar()
    {
        UpdateBar.IsVisible = false;
        _offeredUpdate = null;
    }

    private async Task InstallUpdateAsync(UpdateRelease release)
    {
        if (_updateBusy) return;
        if (!OperatingSystem.IsWindows() || release.InstallerName is null)
        {
            await Dialogs.Ask(this, $"Update to {release.Version}",
                "This release has no installer for this computer. Download it from the Releases page of the project on GitHub.", "OK");
            return;
        }
        var size = release.InstallerSize > 0 ? $" ({release.InstallerSize / (1024.0 * 1024.0):0} MB)" : "";
        var answer = await Dialogs.Ask(this, $"Update to {release.Version}",
            $"Frankenstein Engine will download the installer{size} from GitHub with your GitHub sign-in, then close and open the installer.\n\nYour projects are not changed.",
            "Download and Install", "Cancel");
        if (answer != "Download and Install") return;
        if (!await ConfirmDiscardAsync()) return;

        _updateBusy = true;
        BtnUpdateInstall.IsEnabled = false;
        SetStatus($"Downloading Frankenstein Engine {release.Version}…");
        try
        {
            var folder = Path.Combine(Path.GetTempPath(), "FrankensteinEngine-Update", release.Version.ToString());
            var installer = await _updates.DownloadInstallerAsync(release, folder);
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
            Log.Info("editor", $"Opened the installer for Frankenstein Engine {release.Version}; closing so it can update.");
            _closingConfirmed = true;
            Close();
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            SetStatus("The update was not installed.");
            await Dialogs.Ask(this, "The update could not be installed", ex.Message, "OK");
        }
        finally
        {
            _updateBusy = false;
            BtnUpdateInstall.IsEnabled = true;
        }
    }
}
