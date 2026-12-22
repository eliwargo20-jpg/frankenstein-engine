using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tessera.Editor.Updates;

/// <summary>A version such as <c>0.2.0</c> or <c>v0.3.0-beta.1</c>, compared the way release numbers are.</summary>
public readonly record struct AppVersion(Version Number, string PreRelease) : IComparable<AppVersion>
{
    /// <summary>Reads "0.2.0", "v0.2.0", "0.3.0-beta.1" (a leading v and build metadata after + are ignored).</summary>
    public static bool TryParse(string? text, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        int plus = t.IndexOf('+');
        if (plus >= 0) t = t[..plus];
        string pre = "";
        int dash = t.IndexOf('-');
        if (dash >= 0) { pre = t[(dash + 1)..]; t = t[..dash]; }
        if (!Version.TryParse(t.Contains('.') ? t : t + ".0", out var number)) return false;
        version = new AppVersion(new Version(number.Major, number.Minor, Math.Max(0, number.Build)), pre);
        return true;
    }

    /// <inheritdoc />
    public int CompareTo(AppVersion other)
    {
        int c = Number.CompareTo(other.Number);
        if (c != 0) return c;
        // 1.0.0-beta comes before 1.0.0.
        if (PreRelease.Length == 0) return other.PreRelease.Length == 0 ? 0 : 1;
        if (other.PreRelease.Length == 0) return -1;
        return string.CompareOrdinal(PreRelease, other.PreRelease);
    }

    public static bool operator >(AppVersion a, AppVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersion a, AppVersion b) => a.CompareTo(b) < 0;

    /// <inheritdoc />
    public override string ToString() => PreRelease.Length == 0 ? Number.ToString(3) : $"{Number.ToString(3)}-{PreRelease}";
}

/// <summary>A published release and the installer attached to it (if there is one).</summary>
public sealed record UpdateRelease(string Tag, AppVersion Version, string Name, DateTimeOffset? PublishedAt,
    string? InstallerName, long InstallerSize, string? InstallerSha256, Uri? InstallerAddress = null);

/// <summary>What a check found.</summary>
public enum UpdateStatus
{
    /// <summary>This copy is the newest release (or newer).</summary>
    UpToDate,
    /// <summary>A newer release exists.</summary>
    UpdateAvailable,
    /// <summary>The GitHub CLI (gh) is not installed.</summary>
    GitHubCliMissing,
    /// <summary>gh is installed but not signed in.</summary>
    NotSignedIn,
    /// <summary>The signed-in GitHub account cannot see the repository.</summary>
    NoAccess,
    /// <summary>The repository has no releases yet.</summary>
    NoReleases,
    /// <summary>Anything else (no internet, GitHub down…); <see cref="UpdateCheckResult.Message"/> says what.</summary>
    Failed,
}

/// <summary>The result of <see cref="UpdateService.CheckAsync"/>.</summary>
public sealed record UpdateCheckResult(UpdateStatus Status, string Message, UpdateRelease? Latest = null)
{
    /// <summary>A short line for the status bar or a dialog title.</summary>
    public string Title => Status switch
    {
        UpdateStatus.UpToDate => "You have the newest version",
        UpdateStatus.UpdateAvailable => $"Version {Latest?.Version} is available",
        UpdateStatus.GitHubCliMissing => "Can't check for updates",
        UpdateStatus.NotSignedIn => "Sign in to check for updates",
        UpdateStatus.NoAccess => "Can't see the updates",
        UpdateStatus.NoReleases => "No updates published yet",
        _ => "Couldn't check for updates",
    };
}

/// <summary>Output of one gh command.</summary>
public sealed record GitHubCliResult(int ExitCode, string Output, string Error, bool NotInstalled = false);

/// <summary>Runs the GitHub CLI. The real one is <see cref="GitHubCli"/>; tests use a fake.</summary>
public interface IGitHubCli
{
    Task<GitHubCliResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancel);
}

/// <summary>
/// Runs <c>gh</c> with the person's own GitHub sign-in (gh keeps it; this program never sees or stores a token).
/// </summary>
public sealed class GitHubCli : IGitHubCli
{
    /// <summary>gh found on PATH or in its usual install folders; null when it is not installed.</summary>
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "gh.exe" : "gh";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        var candidates = OperatingSystem.IsWindows()
            ? new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", name),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI", name),
            }
            : new[] { "/usr/local/bin/gh", "/opt/homebrew/bin/gh", "/usr/bin/gh" };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <inheritdoc />
    public async Task<GitHubCliResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancel)
    {
        var exe = Find();
        if (exe is null) return new GitHubCliResult(-1, "", "gh was not found", NotInstalled: true);
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        info.Environment["GH_PROMPT_DISABLED"] = "1"; // never wait for an answer nobody can type
        info.Environment["NO_COLOR"] = "1";
        using var process = new Process { StartInfo = info };
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new GitHubCliResult(-1, "", ex.Message, NotInstalled: true);
        }
        var output = process.StandardOutput.ReadToEndAsync(cancel);
        var error = process.StandardError.ReadToEndAsync(cancel);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(timeout);
        try { await process.WaitForExitAsync(timer.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            return new GitHubCliResult(-1, "", $"gh did not answer within {timeout.TotalSeconds:0} seconds");
        }
        return new GitHubCliResult(process.ExitCode, await output, await error);
    }
}

/// <summary>
/// Looks for a newer Frankenstein Engine on the GitHub repository's Releases page and downloads its installer when asked. Nothing is
/// downloaded or installed on its own. A public repository needs no account; for a private one it uses the GitHub CLI and the
/// person's own sign-in.
/// </summary>
public sealed class UpdateService(IGitHubCli gh, IPublicReleases? web = null, string repository = UpdateService.DefaultRepository)
{
    /// <summary>Where releases are published.</summary>
    public const string DefaultRepository = "eliwargo20-jpg/frankenstein-engine";

    /// <summary>Installer file names look like FrankensteinEngine-Setup-0.3.0.exe.</summary>
    public const string InstallerPrefix = "FrankensteinEngine-Setup-";

    public string Repository { get; } = repository;

    /// <summary>Asks GitHub for the latest release and compares it with <paramref name="currentVersion"/>.</summary>
    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken cancel = default)
    {
        if (!AppVersion.TryParse(currentVersion, out var current))
            return new UpdateCheckResult(UpdateStatus.Failed, $"This copy's version number \"{currentVersion}\" could not be read.");
        string? found = null;
        if (web is not null)
        {
            try { found = await web.LatestAsync(Repository, cancel); }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                return new UpdateCheckResult(UpdateStatus.Failed, "GitHub could not be reached. Check your internet connection and try again.");
            }
        }
        if (found is null)
        {
            var result = await gh.RunAsync(
            ["release", "view", "--repo", Repository, "--json", "tagName,name,publishedAt,assets,isDraft,isPrerelease"],
            TimeSpan.FromSeconds(30), cancel);
            if (Problem(result) is { } problem) return problem;
            found = result.Output;
        }

        UpdateRelease? release;
        try { release = ParseRelease(found); }
        catch (JsonException ex) { return new UpdateCheckResult(UpdateStatus.Failed, $"GitHub's answer could not be read: {ex.Message}"); }
        if (release is null) return new UpdateCheckResult(UpdateStatus.Failed, "The latest release has a tag that is not a version number.");
        if (release.Version > current)
            return new UpdateCheckResult(UpdateStatus.UpdateAvailable,
                $"Frankenstein Engine {release.Version} is out. You have {current}.", release);
        return new UpdateCheckResult(UpdateStatus.UpToDate, $"Frankenstein Engine {current} is the newest version.", release);
    }

    private UpdateCheckResult? Problem(GitHubCliResult result)
    {
        if (result.NotInstalled)
            return new UpdateCheckResult(UpdateStatus.GitHubCliMissing,
                "No public release was found. If the engine's GitHub page is private, the GitHub CLI is needed to see it, and it isn't installed. Install it from cli.github.com, then open a terminal and run:  gh auth login");
        if (result.ExitCode == 0) return null;
        var error = result.Error.Trim();
        if (Has(error, "gh auth login", "not logged in", "authentication", "HTTP 401"))
            return new UpdateCheckResult(UpdateStatus.NotSignedIn,
                "The GitHub CLI isn't signed in. Open a terminal and run:  gh auth login");
        if (Has(error, "release not found"))
            return new UpdateCheckResult(UpdateStatus.NoReleases, "No release has been published on GitHub yet.");
        if (Has(error, "Could not resolve to a Repository", "HTTP 404", "Not Found"))
            return new UpdateCheckResult(UpdateStatus.NoAccess,
                $"The GitHub account gh is signed in with can't see {Repository}. Sign in with the account that owns it (gh auth login).");
        var first = error.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return new UpdateCheckResult(UpdateStatus.Failed,
            string.IsNullOrEmpty(first) ? $"gh stopped with code {result.ExitCode}." : $"GitHub said: {first}");
    }

    private static bool Has(string text, params string[] parts) => parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads <c>gh release view --json</c> output or the answer of GitHub's public address, which names some fields differently. Returns null when the tag is not a version number.</summary>
    public static UpdateRelease? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tagName", out var t) || root.TryGetProperty("tag_name", out t) ? t.GetString() ?? "" : "";
        if (!AppVersion.TryParse(tag, out var version)) return null;
        var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag;
        DateTimeOffset? published = (root.TryGetProperty("publishedAt", out var p) || root.TryGetProperty("published_at", out p)) && p.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(p.GetString(), out var when) ? when : null;
        string? installer = null, sha = null;
        long size = 0;
        Uri? address = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                var assetName = a.TryGetProperty("name", out var an) ? an.GetString() : null;
                if (assetName is null || !assetName.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase)
                    || !assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                installer = assetName;
                size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sz) ? sz : 0;
                var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = digest[7..].ToLowerInvariant();
                if (a.TryGetProperty("browser_download_url", out var u)) Uri.TryCreate(u.GetString(), UriKind.Absolute, out address);
                break;
            }
        }
        return new UpdateRelease(tag, version, name, published, installer, size, sha, address);
    }

    /// <summary>
    /// Downloads the release's installer into <paramref name="folder"/> and checks it against the fingerprint GitHub
    /// published. Returns the installer's path, or throws <see cref="UpdateException"/> with a readable reason.
    /// </summary>
    public async Task<string> DownloadInstallerAsync(UpdateRelease release, string folder, CancellationToken cancel = default)
    {
        if (release.InstallerName is null)
            throw new UpdateException($"Release {release.Version} has no Windows installer attached.");
        if (release.InstallerName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || release.InstallerName.Contains(".."))
            throw new UpdateException("The installer's file name is not safe to use.");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, release.InstallerName);
        if (File.Exists(path)) File.Delete(path);
        if (web is not null && release.InstallerAddress is { } address)
        {
            // Only this repository's own release files.
            if (address.Scheme != Uri.UriSchemeHttps || address.Host != "github.com" || !address.AbsolutePath.StartsWith($"/{Repository}/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("The installer's address is not on the engine's GitHub page, so it was not downloaded.");
            try { await web.DownloadAsync(address, path, cancel); }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                File.Delete(path);
                throw new UpdateException("The download stopped. Check your internet connection and try again.");
            }
        }
        else if (Problem(await gh.RunAsync(
            ["release", "download", release.Tag, "--repo", Repository, "--pattern", release.InstallerName, "--dir", folder, "--clobber"],
            TimeSpan.FromMinutes(15), cancel)) is { } problem) throw new UpdateException(problem.Message);
        if (!File.Exists(path)) throw new UpdateException("The download finished but the installer file isn't there.");

        if (release.InstallerSha256 is { } expected)
        {
            string actual;
            await using (var stream = File.OpenRead(path))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel)).ToLowerInvariant();
            if (actual != expected)
            {
                File.Delete(path);
                throw new UpdateException("The downloaded installer doesn't match the one on GitHub (it may be damaged), so it was deleted. Try again.");
            }
        }
        return path;
    }
}

/// <summary>An update could not be downloaded; the message is written for the person using the editor.</summary>
public sealed class UpdateException(string message) : Exception(message);

/// <summary>When to check by itself: at most once a day, and never for a version the person chose to skip.</summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(20);

    public static bool IsDue(bool enabled, DateTime? lastCheckUtc, DateTime nowUtc) =>
        enabled && (lastCheckUtc is not { } last || nowUtc - last >= Interval || last > nowUtc);

    public static bool ShouldOffer(UpdateCheckResult result, string? skippedVersion) =>
        result.Status == UpdateStatus.UpdateAvailable && result.Latest is { } r && r.Version.ToString() != skippedVersion;
}
