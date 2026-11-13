using System.Text.Json;
using System.Text.Json.Serialization;
using Tessera.Core;

namespace Tessera.Editor.ProjectManager;

/// <summary>Per-user editor preferences (recent projects, panel layout), stored in %APPDATA%/Tessera/editor.json.</summary>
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

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tessera", "editor.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public static EditorSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(FilePath), Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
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
