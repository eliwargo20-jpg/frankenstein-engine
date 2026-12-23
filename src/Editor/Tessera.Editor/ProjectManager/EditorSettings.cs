using System.Text.Json;
using System.Text.Json.Serialization;
using Tessera.Core;

namespace Tessera.Editor.ProjectManager;

/// <summary>
/// Per-user editor preferences (recent projects, panel layout), stored in %APPDATA%/Frankenstein Engine/editor.json
/// (override with the FRANKENSTEIN_SETTINGS environment variable).
/// </summary>
public sealed class EditorSettings
{
    public List<string> RecentProjects { get; set; } = [];
    public double LeftPanelWidth { get; set; } = 260;
    public double RightPanelWidth { get; set; } = 320;
    public double BottomPanelHeight { get; set; } = 200;
    public bool ShowLeftPanel { get; set; } = true;
    public bool ShowRightPanel { get; set; } = true;
    public bool ShowBottomPanel { get; set; } = true;
    public int AutosaveSeconds { get; set; } = 60;
    /// <summary>Scene view draws every collider outline; play mode starts with the physics overlay on.</summary>
    public bool ShowAllColliders { get; set; }
    /// <summary>Shows expert tools (C#, 3D, physics blocks, validation). Only changes what is visible, never the project.</summary>
    public bool AdvancedMode { get; set; }
    /// <summary>Look for a newer version on GitHub when the editor starts, at most once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>When the last update check reached GitHub (UTC).</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>A version the person chose to skip; the start-up check doesn't offer it again.</summary>
    public string? SkippedUpdateVersion { get; set; }

    /// <summary>The panels of the Draw page.</summary>
    public Drawings.DrawLayout Draw { get; set; } = new();

    /// <summary>The "make your first game" guide is shown.</summary>
    public bool TutorialActive { get; set; }
    /// <summary>The project file made in the tutorial, or null before it was made.</summary>
    public string? TutorialProject { get; set; }
    /// <summary>Tutorial steps that can't be read from the project, such as having played the game.</summary>
    public List<string> TutorialDone { get; set; } = [];
    /// <summary>Settings of a newer version. They are written back as they were.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string? OverridePath => Environment.GetEnvironmentVariable("FRANKENSTEIN_SETTINGS") is { Length: > 0 } f ? f : null;
    private static string FilePath => OverridePath ?? Path.Combine(AppData, "Frankenstein Engine", "editor.json");
    /// <summary>Settings written before the engine was renamed. Read until the new file exists, never changed.</summary>
    private static string LegacyFilePath => Path.Combine(AppData, "Tessera", "editor.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public static EditorSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var settings = JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(FilePath), Options) ?? new();
                // Version 0.2.0 could save sizes of 0 when it was closed on the home screen.
                if (settings.LeftPanelWidth <= 0) settings.LeftPanelWidth = 260;
                if (settings.RightPanelWidth <= 0) settings.RightPanelWidth = 320;
                if (settings.BottomPanelHeight <= 0) settings.BottomPanelHeight = 200;
                settings.Draw ??= new();
                return settings;
            }
            if (OverridePath is null && File.Exists(LegacyFilePath)
                && JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(LegacyFilePath), Options) is { } legacy)
            {
                legacy.AdvancedMode = true; // keep every tool this person already had
                return legacy;
            }
        }
        catch (JsonException) { KeepDamaged(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new();
    }

    /// <summary>The next save replaces a file that can't be read, so a copy stays next to it.</summary>
    private static void KeepDamaged()
    {
        try
        {
            if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Save()
    {
        try { SafeFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void AddRecent(string projectFile)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, projectFile, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, projectFile);
        if (RecentProjects.Count > 10) RecentProjects.RemoveRange(10, RecentProjects.Count - 10);
        Save();
    }
}
