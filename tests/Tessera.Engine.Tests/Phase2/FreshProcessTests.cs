using System.Diagnostics;

namespace Tessera.Engine.Tests;

/// <summary>
/// Runs the real CLI in a separate process. In-process tests can't catch bugs where engine start-up order matters
/// (e.g. a registry or indexer that only exists after something else touched it), because the test process has
/// already initialized everything.
/// </summary>
public class FreshProcessTests
{
    private static (int Code, string Output) RunCli(params string[] args)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "tessera.dll");
        Assert.True(File.Exists(dll), $"CLI not found next to the tests: {dll}");
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(dotnet) || !File.Exists(dotnet))
        {
            var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            dotnet = root is null ? "dotnet" : Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        }
        var psi = new ProcessStartInfo(dotnet) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(dll);
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        Assert.True(p.WaitForExit(60_000), "CLI did not exit within 60 s");
        return (p.ExitCode, stdout.Result + stderr.Result);
    }

    [Fact]
    public void Validate_InFreshProcess_ResolvesAnimationClipReferences()
    {
        var demo = Path.Combine(Assertions.RepoRoot(), "examples", "PlatformerDemo");
        var (code, output) = RunCli("validate", demo);
        Assert.True(code == 0, output);
        Assert.DoesNotContain("TS1301", output);
        Assert.Contains("is valid", output);
    }
}
