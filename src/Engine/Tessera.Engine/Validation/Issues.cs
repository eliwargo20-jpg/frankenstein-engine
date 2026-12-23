using System.Text;

namespace Tessera.Validation;

/// <summary>Severity of a validation issue. Errors prevent running/building; warnings do not.</summary>
public enum IssueSeverity { Info, Warning, Error }

/// <summary>
/// A problem found in project data. Designed to be actionable by humans and AI agents: it names the file, the JSON
/// location, what is wrong, and how to fix it.
/// </summary>
/// <param name="Severity">Error, warning or info.</param>
/// <param name="Code">Stable machine-readable code (see <see cref="IssueCodes"/>), e.g. "TS1201".</param>
/// <param name="Message">What is wrong.</param>
/// <param name="File">Project-relative file path, when the issue belongs to a file.</param>
/// <param name="JsonPath">Location inside the file, e.g. "objects[2].components[1].color".</param>
/// <param name="Hint">How to fix it.</param>
public sealed record ValidationIssue(
    IssueSeverity Severity,
    string Code,
    string Message,
    string? File = null,
    string? JsonPath = null,
    string? Hint = null)
{
    /// <summary>Single-line human readable form: "error TS1201: Scenes/Main.scene.json objects[0]: message (hint)".</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Severity.ToString().ToLowerInvariant()).Append(' ').Append(Code).Append(": ");
        if (File is not null) sb.Append(File);
        if (JsonPath is not null) sb.Append(File is null ? "" : " ").Append(JsonPath);
        if (File is not null || JsonPath is not null) sb.Append(": ");
        sb.Append(Message);
        if (Hint is not null) sb.Append(" Fix: ").Append(Hint);
        return sb.ToString();
    }
}

/// <summary>Collects issues while loading or validating. Carries the current file for convenience.</summary>
public sealed class IssueList
{
    private readonly List<ValidationIssue> _items = [];

    public IReadOnlyList<ValidationIssue> Items => _items;
    public bool HasErrors => _items.Any(i => i.Severity == IssueSeverity.Error);
    public int ErrorCount => _items.Count(i => i.Severity == IssueSeverity.Error);
    public int WarningCount => _items.Count(i => i.Severity == IssueSeverity.Warning);

    /// <summary>Project-relative file that subsequently added issues belong to.</summary>
    public string? CurrentFile { get; set; }

    public void Add(ValidationIssue issue) => _items.Add(issue);
    public void AddRange(IEnumerable<ValidationIssue> issues) => _items.AddRange(issues);

    public void Error(string code, string message, string? path = null, string? hint = null) =>
        _items.Add(new ValidationIssue(IssueSeverity.Error, code, message, CurrentFile, path, hint));

    public void Warning(string code, string message, string? path = null, string? hint = null) =>
        _items.Add(new ValidationIssue(IssueSeverity.Warning, code, message, CurrentFile, path, hint));

    public void Info(string code, string message, string? path = null, string? hint = null) =>
        _items.Add(new ValidationIssue(IssueSeverity.Info, code, message, CurrentFile, path, hint));
}

/// <summary>
/// Stable issue codes. Ranges: TS1xxx project file, TS12xx scenes/objects/components, TS13xx assets, TS14xx
/// structure. Codes never change meaning; new checks get new codes. Documented in docs/ai/VALIDATION_CODES.md.
/// </summary>
public static class IssueCodes
{
    // Generic JSON / files
    public const string InvalidJson = "TS1001";
    public const string FileUnreadable = "TS1002";
    public const string MissingField = "TS1003";
    public const string WrongType = "TS1004";
    public const string UnknownField = "TS1005";
    public const string InvalidId = "TS1006";
    public const string NewerFormat = "TS1007";
    public const string MissingFormatVersion = "TS1008";
    public const string InvalidValue = "TS1009";
    /// <summary>The same property name appears twice in one JSON object.</summary>
    public const string DuplicateProperty = "TS1010";
    /// <summary>warning: the project was last saved by a newer engine version, in a format this one can read.</summary>
    public const string NewerEngine = "TS1011";

    // Project
    public const string ProjectNotFound = "TS1101";
    public const string MultipleProjectFiles = "TS1102";
    public const string StartupSceneMissing = "TS1103";
    public const string NoScenes = "TS1104";

    // Scenes, objects, components
    public const string DuplicateSceneId = "TS1201";
    public const string DuplicateObjectId = "TS1202";
    public const string DuplicateComponentId = "TS1203";
    public const string UnknownComponent = "TS1204";
    public const string MissingTransform = "TS1205";
    public const string DuplicateComponent = "TS1206";
    public const string ParentNotFound = "TS1207";
    public const string ParentCycle = "TS1208";
    public const string EntityRefNotFound = "TS1209";
    public const string ValueOutOfRange = "TS1210";
    public const string SceneFileNaming = "TS1211";

    // Assets
    public const string MissingAsset = "TS1301";
    public const string AssetTypeMismatch = "TS1302";
    public const string MetaWithoutFile = "TS1303";
    public const string FileWithoutMeta = "TS1304";
    public const string DuplicateAssetId = "TS1305";
    public const string UnsupportedAssetFile = "TS1306";

    // Structure
    public const string MissingFolder = "TS1401";
    public const string PathOutsideProject = "TS1402";
}
