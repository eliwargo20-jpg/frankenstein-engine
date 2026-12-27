using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tessera.Core;

/// <summary>Static information about the running engine build.</summary>
public static class EngineInfo
{
    /// <summary>Product name shown to users. Internal names (namespaces, the CLI, .tessera) stay "Tessera"; see ADR 0002.</summary>
    public const string ProductName = "Frankenstein Engine";

    public const string Tagline = "Build Something Extraordinary.";
    /// <summary>Shown on the home screen and in About.</summary>
    public const string Notice = "Private custom game engine";

    /// <summary>Semantic version of the engine.</summary>
    public const string Version = "0.22.0";

    /// <summary>Current version of the on-disk project format. Older files are migrated on load.</summary>
    public const int FormatVersion = 1;

    /// <summary>True when <paramref name="version"/> ("0.10.0") is a later release than this one. False for text that is no version.</summary>
    public static bool IsNewer(string? version) =>
        Parse(version) is { } other && Parse(Version) is { } own && other > own;

    private static System.Version? Parse(string? text)
    {
        if (text is null || text.Length > 64) return null;
        int end = text.IndexOfAny(['-', '+', ' ']);
        return System.Version.TryParse(end < 0 ? text : text[..end], out var v) ? new System.Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    /// <summary>File extension of project files.</summary>
    public const string ProjectExtension = ".gameproj";

    /// <summary>File suffix of scene files.</summary>
    public const string SceneExtension = ".scene.json";

    /// <summary>Suffix of asset sidecar metadata files.</summary>
    public const string MetaExtension = ".meta";

    /// <summary>Hidden per-project folder for engine-managed state (backups, autosave, recovery, caches).</summary>
    public const string InternalFolder = ".tessera";

    /// <summary>Largest JSON file the engine will parse. Protects against hostile or corrupt inputs.</summary>
    public const long MaxJsonFileBytes = 64L * 1024 * 1024;

    /// <summary>Maximum JSON nesting depth of project files, for reading and writing. A nested block takes up to three levels.</summary>
    public const int MaxJsonDepth = 320;
}

/// <summary>RGBA color with float components in the 0..1 range. Serialized as "#RRGGBB" or "#RRGGBBAA".</summary>
public readonly record struct Color(float R, float G, float B, float A = 1f)
{
    public static readonly Color White = new(1, 1, 1);
    public static readonly Color Black = new(0, 0, 0);
    public static readonly Color Transparent = new(0, 0, 0, 0);

    /// <summary>Creates a color from 0..255 byte components.</summary>
    public static Color FromBytes(byte r, byte g, byte b, byte a = 255) => new(r / 255f, g / 255f, b / 255f, a / 255f);

    /// <summary>Parses "#RGB", "#RRGGBB" or "#RRGGBBAA".</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = White;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 3) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length != 6 && s.Length != 8) return false;
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        if (s.Length == 6) v = (v << 8) | 0xFF;
        color = FromBytes((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Parses a color or throws <see cref="FormatException"/>.</summary>
    public static Color Parse(string text) =>
        TryParse(text, out var c) ? c : throw new FormatException($"'{text}' is not a valid color. Use \"#RRGGBB\" or \"#RRGGBBAA\".");

    private static byte ToByte(float f) => (byte)Math.Clamp((int)MathF.Round(f * 255f), 0, 255);

    public byte R8 => ToByte(R);
    public byte G8 => ToByte(G);
    public byte B8 => ToByte(B);
    public byte A8 => ToByte(A);

    /// <summary>Formats as "#RRGGBB" when opaque, otherwise "#RRGGBBAA".</summary>
    public string ToHex() => A8 == 255
        ? $"#{R8:X2}{G8:X2}{B8:X2}"
        : $"#{R8:X2}{G8:X2}{B8:X2}{A8:X2}";

    public override string ToString() => ToHex();
}

/// <summary>
/// Stable identifiers. Every project, scene, object, component and asset has an id that never changes when it is
/// renamed or moved. Ids are opaque strings: the editor generates 32-char hex GUIDs, but hand-written or
/// AI-generated projects may use any readable id that matches <see cref="Pattern"/> (e.g. "player", "enemy-01").
/// </summary>
public static partial class Ids
{
    /// <summary>Allowed id syntax: 1-64 chars of letters, digits, '_', '-', '.'.</summary>
    public const string Pattern = "^[A-Za-z0-9_.-]{1,64}$";

    [GeneratedRegex(Pattern)]
    private static partial Regex IdRegex();

    /// <summary>Creates a new globally unique id.</summary>
    public static string New() => Guid.NewGuid().ToString("N");

    /// <summary>True when <paramref name="id"/> is a syntactically valid id.</summary>
    public static bool IsValid(string? id) => id is not null && IdRegex().IsMatch(id);
}

/// <summary>Reference to an asset by its stable id (from the asset's .meta file). Serialized as the id string or null.</summary>
public readonly record struct AssetRef(string? Id)
{
    public static readonly AssetRef None = new(null);
    public bool IsEmpty => string.IsNullOrEmpty(Id);
    public override string ToString() => Id ?? "(none)";
}

/// <summary>Reference to a game object in the same scene by its stable id. Serialized as the id string or null.</summary>
public readonly record struct EntityRef(string? Id)
{
    public static readonly EntityRef None = new(null);
    public bool IsEmpty => string.IsNullOrEmpty(Id);
    public override string ToString() => Id ?? "(none)";
}

/// <summary>
/// Crash-safe file writing. Content is written to a temporary file, flushed to disk and then atomically swapped into
/// place. The previous version is copied to a backup folder first, so a bad save never destroys data.
/// </summary>
public static class SafeFile
{
    /// <summary>Number of rolling backups kept per file.</summary>
    public static int BackupsPerFile { get; set; } = 10;

    /// <summary>
    /// Atomically writes <paramref name="content"/> to <paramref name="path"/>. If the file already exists and
    /// <paramref name="backupDirectory"/> is given, the old content is copied there first. Returns false when the
    /// file already had identical content (nothing written).
    /// </summary>
    public static bool WriteAllText(string path, string content, string? backupDirectory = null)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full))
        {
            if (File.ReadAllText(full) == content) return false;
        }
        Write(full, new UTF8Encoding(false).GetBytes(content), backupDirectory);
        return true;
    }

    /// <summary>Like <see cref="WriteAllText"/>, for files that are not text.</summary>
    public static bool WriteAllBytes(string path, byte[] content, string? backupDirectory = null)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full) && new FileInfo(full).Length == content.Length && File.ReadAllBytes(full).AsSpan().SequenceEqual(content)) return false;
        Write(full, content, backupDirectory);
        return true;
    }

    private static void Write(string full, byte[] content, string? backupDirectory)
    {
        if (backupDirectory is not null && File.Exists(full)) Backup(full, backupDirectory);
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(content);
                fs.Flush(flushToDisk: true);
            }
            if (File.Exists(full)) File.Replace(temp, full, null, ignoreMetadataErrors: true);
            else File.Move(temp, full);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>
    /// Deletes the temporary files that stay behind when the program or the computer stops in the middle of a save. Only where the real file is
    /// there too (it is whole: a save replaces it in one step), and not in the last <paramref name="minutes"/>, when another program may still be saving.
    /// Returns how many were deleted.
    /// </summary>
    public static int DeleteLeftovers(string folder, double minutes = 10)
    {
        int deleted = 0;
        try
        {
            var before = DateTime.UtcNow.AddMinutes(-minutes);
            foreach (var file in Directory.EnumerateFiles(folder, "*.tmp-*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                int at = file.LastIndexOf(".tmp-", StringComparison.Ordinal);
                if (at < 0 || file.Length - at != 13 || !file.AsSpan(at + 5).ContainsOnlyHex() || !File.Exists(file[..at]) || File.GetLastWriteTimeUtc(file) > before) continue;
                try { File.Delete(file); deleted++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still in use: next time
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // tidying up must never keep a project from opening
        return deleted;
    }

    private static bool ContainsOnlyHex(this ReadOnlySpan<char> text) => text.IndexOfAnyExcept("0123456789abcdef") < 0;

    /// <summary>
    /// Opens a file for reading without getting in the way: it can still be saved, replaced or deleted meanwhile. For everything that reads
    /// in the background. (File.OpenRead and File.ReadAllText make a save at that moment fail.)
    /// </summary>
    public static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Reads a text file, refusing files larger than <paramref name="maxBytes"/>.</summary>
    public static string ReadAllTextLimited(string path, long maxBytes = EngineInfo.MaxJsonFileBytes)
    {
        var info = new FileInfo(path);
        if (info.Length > maxBytes)
            throw new IOException($"'{path}' is {info.Length / (1024 * 1024)} MB, larger than the {maxBytes / (1024 * 1024)} MB limit for project files.");
        return File.ReadAllText(path);
    }

    private static void Backup(string fullPath, string backupDirectory)
    {
        Directory.CreateDirectory(backupDirectory);
        var name = Path.GetFileName(fullPath);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        File.Copy(fullPath, Path.Combine(backupDirectory, $"{name}.{stamp}.bak"), overwrite: true);
        // Of this file only: the search for "a.png" also finds the backups of "a.png.meta".
        int length = name.Length + stamp.Length + ".".Length + ".bak".Length;
        var old = Directory.GetFiles(backupDirectory, name + ".*.bak").Where(f => Path.GetFileName(f).Length == length).OrderByDescending(f => f, StringComparer.Ordinal).Skip(BackupsPerFile);
        foreach (var f in old) { try { File.Delete(f); } catch (IOException) { } }
    }
}

/// <summary>Path helpers that keep project-relative paths portable and inside the project.</summary>
public static class ProjectPaths
{
    /// <summary>Converts to a forward-slash path relative to <paramref name="root"/>.</summary>
    public static string ToRelative(string root, string fullPath) =>
        Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    /// <summary>
    /// Resolves a project-relative path. Returns null when the path is absolute or escapes the project root
    /// (e.g. "../../secret"), which untrusted project files must never be allowed to do.
    /// </summary>
    public static string? ResolveInside(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) return null;
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, relative));
        var prefix = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
