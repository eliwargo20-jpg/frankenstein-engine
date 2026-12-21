using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Tessera.Editor.Updates;

namespace Tessera.Editor.Tests;

internal static class NoUpdateChecksInTests
{
    /// <summary>Editor windows made by tests never ask GitHub for updates.</summary>
    [ModuleInitializer]
    internal static void Init() => Environment.SetEnvironmentVariable(MainWindow.MainWindow.NoUpdateCheckVariable, "1");
}

/// <summary>Update checking against a fake GitHub CLI.</summary>
public class UpdateServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-update-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    private sealed class FakeGh(Func<IReadOnlyList<string>, GitHubCliResult> answer) : IGitHubCli
    {
        public readonly List<IReadOnlyList<string>> Calls = new();

        public Task<GitHubCliResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancel)
        {
            Calls.Add(arguments);
            return Task.FromResult(answer(arguments));
        }
    }

    private static string ReleaseJson(string tag, string? digest = null) =>
        $$"""
        {"assets":[{"name":"notes.txt","size":10},{"name":"FrankensteinEngine-Setup-{{tag.TrimStart('v')}}.exe","size":39027989{{(digest is null ? "" : $",\"digest\":\"sha256:{digest}\"")}}}],
         "isDraft":false,"isPrerelease":false,"name":"Frankenstein Engine {{tag}}","publishedAt":"2026-12-19T07:24:42Z","tagName":"{{tag}}"}
        """;

    [Theory]
    [InlineData("0.2.0", "0.3.0", true)]
    [InlineData("v0.2.0", "0.2.1", true)]
    [InlineData("0.10.0", "0.9.9", false)]
    [InlineData("1.0.0-beta.1", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0-beta.1", false)]
    [InlineData("1.0", "1.0.0", false)]
    public void Versions_CompareLikeReleaseNumbers(string older, string newer, bool isNewer)
    {
        Assert.True(AppVersion.TryParse(older, out var a));
        Assert.True(AppVersion.TryParse(newer, out var b));
        Assert.Equal(isNewer, b > a);
    }

    [Fact]
    public void Versions_RejectNonsense()
    {
        Assert.False(AppVersion.TryParse("", out _));
        Assert.False(AppVersion.TryParse("latest", out _));
    }

    [Fact]
    public void ParseRelease_FindsTheInstallerAndItsFingerprint()
    {
        var r = UpdateService.ParseRelease(ReleaseJson("v0.3.0", "ABCDEF"))!;
        Assert.Equal("v0.3.0", r.Tag);
        Assert.Equal("0.3.0", r.Version.ToString());
        Assert.Equal("FrankensteinEngine-Setup-0.3.0.exe", r.InstallerName);
        Assert.Equal(39027989, r.InstallerSize);
        Assert.Equal("abcdef", r.InstallerSha256);
    }

    [Fact]
    public async Task Check_NewerRelease_IsOffered_AndUsesThePrivateRepository()
    {
        var gh = new FakeGh(_ => new GitHubCliResult(0, ReleaseJson("v0.3.0"), ""));
        var result = await new UpdateService(gh).CheckAsync("0.2.0");
        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.3.0", result.Latest!.Version.ToString());
        Assert.Contains(UpdateService.DefaultRepository, gh.Calls[0]);
        Assert.Equal(["release", "view"], gh.Calls[0].Take(2));
    }

    [Fact]
    public async Task Check_SameOrOlderRelease_IsUpToDate()
    {
        var gh = new FakeGh(_ => new GitHubCliResult(0, ReleaseJson("v0.2.0"), ""));
        Assert.Equal(UpdateStatus.UpToDate, (await new UpdateService(gh).CheckAsync("0.2.0")).Status);
        Assert.Equal(UpdateStatus.UpToDate, (await new UpdateService(gh).CheckAsync("0.4.0")).Status);
    }

    [Theory]
    [InlineData(-1, "", true, UpdateStatus.GitHubCliMissing)]
    [InlineData(4, "To get started with GitHub CLI, please run:  gh auth login", false, UpdateStatus.NotSignedIn)]
    [InlineData(1, "GraphQL: Could not resolve to a Repository with the name 'x/y'. (repository)", false, UpdateStatus.NoAccess)]
    [InlineData(1, "release not found", false, UpdateStatus.NoReleases)]
    [InlineData(1, "error connecting to api.github.com", false, UpdateStatus.Failed)]
    public async Task Check_Problems_GetPlainExplanations(int code, string error, bool missing, UpdateStatus expected)
    {
        var gh = new FakeGh(_ => new GitHubCliResult(code, "", error, missing));
        var result = await new UpdateService(gh).CheckAsync("0.2.0");
        Assert.Equal(expected, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
        Assert.False(string.IsNullOrWhiteSpace(result.Title));
    }

    private FakeGh Downloader(byte[] content) => new(args =>
    {
        int dir = args.ToList().IndexOf("--dir");
        int pattern = args.ToList().IndexOf("--pattern");
        File.WriteAllBytes(Path.Combine(args[dir + 1], args[pattern + 1]), content);
        return new GitHubCliResult(0, "", "");
    });

    [Fact]
    public async Task Download_MatchingFingerprint_ReturnsTheInstaller()
    {
        var bytes = Encoding.UTF8.GetBytes("pretend installer");
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var release = UpdateService.ParseRelease(ReleaseJson("v0.3.0", sha))!;
        var gh = Downloader(bytes);
        var path = await new UpdateService(gh).DownloadInstallerAsync(release, _dir);
        Assert.Equal(Path.Combine(_dir, "FrankensteinEngine-Setup-0.3.0.exe"), path);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(["release", "download", "v0.3.0"], gh.Calls[0].Take(3));
    }

    [Fact]
    public async Task Download_WrongFingerprint_IsDeletedAndRefused()
    {
        var release = UpdateService.ParseRelease(ReleaseJson("v0.3.0", new string('0', 64)))!;
        var ex = await Assert.ThrowsAsync<UpdateException>(() => new UpdateService(Downloader([1, 2, 3])).DownloadInstallerAsync(release, _dir));
        Assert.Contains("doesn't match", ex.Message);
        Assert.False(File.Exists(Path.Combine(_dir, "FrankensteinEngine-Setup-0.3.0.exe")));
    }

    [Fact]
    public async Task Download_ReleaseWithoutInstaller_IsRefused()
    {
        var release = UpdateService.ParseRelease("""{"tagName":"v0.3.0","assets":[]}""")!;
        await Assert.ThrowsAsync<UpdateException>(() => new UpdateService(Downloader([1])).DownloadInstallerAsync(release, _dir));
    }

    [Fact]
    public void Schedule_ChecksAtMostOnceADay_AndHonoursSkippedVersions()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdateSchedule.IsDue(true, null, now));
        Assert.False(UpdateSchedule.IsDue(true, now.AddHours(-2), now));
        Assert.True(UpdateSchedule.IsDue(true, now.AddDays(-1), now));
        Assert.False(UpdateSchedule.IsDue(false, null, now));
        Assert.True(UpdateSchedule.IsDue(true, now.AddDays(3), now)); // clock went backwards

        var available = new UpdateCheckResult(UpdateStatus.UpdateAvailable, "", UpdateService.ParseRelease(ReleaseJson("v0.3.0")));
        Assert.True(UpdateSchedule.ShouldOffer(available, null));
        Assert.False(UpdateSchedule.ShouldOffer(available, "0.3.0"));
        Assert.True(UpdateSchedule.ShouldOffer(available, "0.2.5"));
    }
}
