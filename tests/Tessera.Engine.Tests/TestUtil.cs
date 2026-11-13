using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Creates and cleans up an isolated temp folder per test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        // Short base path keeps native loads and Windows path limits out of the picture.
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tessera-tests", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public static class Assertions
{
    public static ValidationIssue HasIssue(IEnumerable<ValidationIssue> issues, string code)
    {
        var list = issues.ToList();
        var found = list.FirstOrDefault(i => i.Code == code);
        Assert.True(found is not null, $"Expected issue {code}. Got:\n{string.Join("\n", list)}");
        return found!;
    }

    public static void NoErrors(IEnumerable<ValidationIssue> issues)
    {
        var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Unexpected errors:\n" + string.Join("\n", errors));
    }

    /// <summary>Finds the repository root (folder with Tessera.sln).</summary>
    public static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "Tessera.sln"))) return d.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}
