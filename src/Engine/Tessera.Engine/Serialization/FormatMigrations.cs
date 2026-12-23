using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Validation;

namespace Tessera.Serialization;

/// <summary>Kinds of versioned documents.</summary>
public enum DocumentKind { Project, Scene, AssetMeta, VisualScript, Material, ParticleEffect, Prefab, Drawing }

/// <summary>
/// Upgrades documents written by older engine versions to <see cref="EngineInfo.FormatVersion"/>. Each step converts
/// version N to N+1 on the raw JSON before it is read, so loaders only ever see the current format. Files written by
/// a newer engine are rejected rather than misread.
/// </summary>
public static class FormatMigrations
{
    private static readonly Dictionary<(DocumentKind Kind, int From), Action<JsonObject>> Steps = new();

    /// <summary>Registers a migration step from <paramref name="fromVersion"/> to fromVersion + 1.</summary>
    public static void Register(DocumentKind kind, int fromVersion, Action<JsonObject> step) => Steps[(kind, fromVersion)] = step;

    /// <summary>
    /// Brings <paramref name="doc"/> up to the current version in place. Returns false if it cannot be loaded.
    /// Sets <paramref name="migrated"/> when any step ran (callers may offer to re-save).
    /// </summary>
    public static bool Migrate(DocumentKind kind, JsonObject doc, IssueList issues, out bool migrated)
    {
        migrated = false;
        int version;
        if (!doc.TryGetPropertyValue("formatVersion", out var vNode) || vNode is null)
        {
            issues.Warning(IssueCodes.MissingFormatVersion, $"No \"formatVersion\"; assuming {EngineInfo.FormatVersion}.", "formatVersion",
                $"Add \"formatVersion\": {EngineInfo.FormatVersion}.");
            version = EngineInfo.FormatVersion;
        }
        else if (!Json.TryNumber(vNode, out var d) || d != Math.Floor(d) || d < 1)
        {
            issues.Error(IssueCodes.WrongType, "\"formatVersion\" must be a positive whole number.", "formatVersion");
            return false;
        }
        else version = (int)d;

        if (version > EngineInfo.FormatVersion)
        {
            issues.Error(IssueCodes.NewerFormat,
                $"This {kind} file was made with a newer version of {EngineInfo.ProductName}. It uses format version {version}; this version ({EngineInfo.Version}) reads up to {EngineInfo.FormatVersion}.",
                "formatVersion", "Update the engine, or set formatVersion to a supported value if the file was written by hand.");
            return false;
        }

        while (version < EngineInfo.FormatVersion)
        {
            if (!Steps.TryGetValue((kind, version), out var step))
            {
                issues.Error(IssueCodes.NewerFormat, $"No migration from {kind} format {version} to {version + 1}.", "formatVersion");
                return false;
            }
            step(doc);
            version++;
            migrated = true;
        }
        doc["formatVersion"] = EngineInfo.FormatVersion;
        return true;
    }
}
