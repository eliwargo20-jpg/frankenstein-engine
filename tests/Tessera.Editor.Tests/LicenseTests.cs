using System.Text.Json;

namespace Tessera.Editor.Tests;

/// <summary>Every library that ships with the editor and with exported games is named in the notices that go with them.</summary>
public sealed class LicenseTests
{
    private static readonly string Licenses = Path.Combine(AppContext.BaseDirectory, "licenses");

    [Fact]
    public void EveryLibrary_IsInTheNotices_WithItsVersion()
    {
        var notices = File.ReadAllText(Path.Combine(Licenses, "THIRD-PARTY-NOTICES.txt"));
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FrankensteinEngine.deps.json")));
        var packages = deps.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(l => l.Value.GetProperty("type").GetString() == "package").Select(l => l.Name.Split('/')).ToList();
        Assert.NotEmpty(packages);
        var missing = new List<string>();
        foreach (var p in packages)
        {
            var (name, version) = (p[0], p[1]);
            // Only used while building; nothing of them is shipped.
            if (name is "Avalonia.BuildServices" or "Microsoft.CodeAnalysis.Analyzers") continue;
            // Parts of .NET itself, listed as one entry.
            var dotnet = name.StartsWith("System.") || name is "Microsoft.CSharp" or "Microsoft.Extensions.DependencyModel" or "Microsoft.DotNet.PlatformAbstractions";
            var found = dotnet ? notices.Contains(name.StartsWith("System.") ? "System.*" : name)
                : notices.Contains(name.StartsWith("Silk.NET.OpenAL.Soft") || name.StartsWith("Avalonia.Angle") ? name : string.Join('.', name.Split('.').Take(name.StartsWith("Microsoft.") ? 2 : 1)))
                  && notices.Contains(string.Join('.', version.Split('.').Take(3)));
            if (!found) missing.Add(string.Join(' ', p));
        }
        Assert.True(missing.Count == 0, "Not in src/Engine/Tessera.Engine/Licenses/THIRD-PARTY-NOTICES.txt: " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryFileTheNoticesPointTo_IsThere()
    {
        var notices = File.ReadAllText(Path.Combine(Licenses, "THIRD-PARTY-NOTICES.txt"));
        var files = System.Text.RegularExpressions.Regex.Matches(notices, @"[\w.-]+\.(txt|rtf)\b").Select(m => m.Value).Distinct().ToList();
        Assert.True(files.Count >= 5);
        Assert.All(files, f => Assert.True(File.Exists(Path.Combine(Licenses, f)), f));
    }
}
