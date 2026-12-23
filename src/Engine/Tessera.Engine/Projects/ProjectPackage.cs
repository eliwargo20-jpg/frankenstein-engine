using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Projects;

/// <summary>What a package says about itself.</summary>
public sealed record PackageInfo(string Name, string EngineVersion, int FormatVersion, DateTime? CreatedUtc);

/// <summary>
/// Portable, editable project packages (<c>.frankpack</c>): a ZIP file with a manifest and the project's files, for moving
/// a project to another computer or keeping a backup. Build output and engine-managed state (backups, autosaves) are left out.
/// Packages come from other people, so importing treats every entry as untrusted: names that leave the target folder are
/// refused, sizes and counts are limited, and nothing in a package is ever run or trusted.
/// </summary>
public static class ProjectPackage
{
    public const string Extension = ".frankpack";
    public const string ManifestName = "frankenstein-package.json";
    private const string ContentPrefix = "project/";

    public const int MaxEntries = 50_000;
    /// <summary>Largest total unpacked size (protects against "zip bombs").</summary>
    public const long MaxTotalBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Writes a package of the files saved on disk. The package is written next to its destination and moved into place
    /// when complete, so a failed export never damages an existing package. Returns the number of project files.
    /// </summary>
    public static int Export(GameProject project, string packagePath)
    {
        var target = Path.GetFullPath(packagePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        var count = 0;
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry(ManifestName).Open(), new UTF8Encoding(false)))
                    w.Write(Json.Format(new JsonObject
                    {
                        ["formatVersion"] = EngineInfo.FormatVersion,
                        ["name"] = project.Name,
                        ["engineVersion"] = EngineInfo.Version,
                        ["createdUtc"] = DateTime.UtcNow.ToString("O"),
                    }));
                foreach (var (full, relative) in ContentFiles(project.RootPath))
                {
                    if (full.Equals(target, StringComparison.OrdinalIgnoreCase) || full.Equals(temp, StringComparison.OrdinalIgnoreCase)) continue;
                    zip.CreateEntryFromFile(full, ContentPrefix + relative, CompressionLevel.Optimal);
                    count++;
                }
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
        return count;
    }

    /// <summary>The files that belong to a project: everything except hidden folders (.tessera, .git), Builds/ output and older packages.</summary>
    private static IEnumerable<(string Full, string Relative)> ContentFiles(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var rel = ProjectPaths.ToRelative(root, file);
            var parts = rel.Split('/');
            if (parts.SkipLast(1).Any(p => p.StartsWith('.'))) continue;
            if (parts[0].Equals("Builds", StringComparison.OrdinalIgnoreCase) && parts[^1] != ".gitkeep") continue;
            if (rel.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) continue;
            yield return (file, rel);
        }
    }

    /// <summary>Reads a package's manifest. Throws <see cref="InvalidDataException"/> when the file is not a usable package.</summary>
    public static PackageInfo ReadInfo(string packagePath)
    {
        using var zip = Open(packagePath);
        return ReadInfo(zip);
    }

    /// <summary>
    /// Unpacks a package into a new folder "&lt;parentDirectory&gt;/&lt;project name&gt;" (a number is added if that exists) and
    /// opens it. Existing files are never overwritten, and the new folder is removed again if anything goes wrong.
    /// </summary>
    public static GameProject Import(string packagePath, string parentDirectory)
    {
        using var zip = Open(packagePath);
        var info = ReadInfo(zip);
        var entries = zip.Entries.Where(e => e.FullName.StartsWith(ContentPrefix, StringComparison.Ordinal) && !e.FullName.EndsWith('/')).ToList();
        if (entries.Count == 0) throw new InvalidDataException("This package has no project files in it.");
        if (entries.Count > MaxEntries) throw new InvalidDataException($"This package has more than {MaxEntries} files.");

        var parent = Path.GetFullPath(parentDirectory);
        Directory.CreateDirectory(parent);
        var root = UniqueFolder(parent, GameProject.SafeFileName(info.Name));
        Directory.CreateDirectory(root);
        try
        {
            long remaining = MaxTotalBytes;
            foreach (var entry in entries)
            {
                var rel = entry.FullName[ContentPrefix.Length..];
                var dest = IsSafeRelative(rel) ? ProjectPaths.ResolveInside(root, rel) : null;
                if (dest is null) throw new InvalidDataException($"This package contains an unsafe file name ('{rel}') and was not imported.");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var source = entry.Open();
                using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
                remaining = CopyLimited(source, output, remaining);
            }
            foreach (var folder in GameProject.StandardFolders) Directory.CreateDirectory(Path.Combine(root, folder));

            var opened = ProjectLoader.Open(root);
            if (opened.NewerFiles.Count > 0)
                throw new InvalidDataException($"The project in this package was made by a newer version of {EngineInfo.ProductName} ({opened.NewerEngine ?? "unknown"}). Update the engine to open it.");
            var (project, issues) = opened;
            return project ?? throw new InvalidDataException("The project in this package cannot be opened:\n" +
                string.Join("\n", issues.Items.Where(i => i.Severity == IssueSeverity.Error)));
        }
        catch
        {
            try { Directory.Delete(root, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static ZipArchive Open(string packagePath)
    {
        if (!File.Exists(packagePath)) throw new FileNotFoundException($"'{packagePath}' does not exist.");
        try { return ZipFile.OpenRead(packagePath); }
        catch (InvalidDataException) { throw new InvalidDataException("This file is damaged or is not a Frankenstein Engine package."); }
    }

    private static PackageInfo ReadInfo(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("This file is not a Frankenstein Engine package (it has no manifest).");
        using var buffer = new MemoryStream();
        using (var s = entry.Open()) CopyLimited(s, buffer, 64 * 1024);
        var root = Json.ParseObject(Encoding.UTF8.GetString(buffer.ToArray()), new IssueList())
            ?? throw new InvalidDataException("This package's manifest is damaged.");
        string? Text(string key) => root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var format = root["formatVersion"] is JsonValue f && f.TryGetValue<int>(out var n) ? n : 0;
        if (format < 1) throw new InvalidDataException("This package's manifest has no valid format version.");
        if (format > EngineInfo.FormatVersion)
            throw new InvalidDataException($"This package was made by a newer version of {EngineInfo.ProductName} ({Text("engineVersion") ?? "unknown"}). Update the engine to open it.");
        return new PackageInfo(Text("name") is { Length: > 0 } name ? name : "Imported Project", Text("engineVersion") ?? "unknown", format,
            DateTime.TryParse(Text("createdUtc"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null);
    }

    /// <summary>Rejects absolute paths, "..", drive or stream separators and hidden folders (.tessera, .git) on every platform.</summary>
    private static bool IsSafeRelative(string rel)
    {
        if (rel.Length == 0 || rel.Contains('\\') || rel.Contains(':') || rel.Contains('\0')) return false;
        var parts = rel.Split('/');
        return parts.All(p => p.Length > 0 && p is not ("." or "..")) && !parts.SkipLast(1).Any(p => p.StartsWith('.'));
    }

    private static long CopyLimited(Stream from, Stream to, long remaining)
    {
        var buffer = new byte[81920];
        int read;
        while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
        {
            remaining -= read; // counts real bytes: the sizes written in a ZIP header can lie
            if (remaining < 0) throw new InvalidDataException("This package is too large to import.");
            to.Write(buffer, 0, read);
        }
        return remaining;
    }

    private static string UniqueFolder(string parent, string name)
    {
        var path = Path.Combine(parent, name);
        for (int i = 2; Directory.Exists(path) || File.Exists(path); i++) path = Path.Combine(parent, $"{name} {i}");
        return path;
    }
}
