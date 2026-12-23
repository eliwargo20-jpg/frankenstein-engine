namespace Tessera.Editor.Drawings;

/// <summary>How the Draw page is arranged. Kept with the settings of the editor.</summary>
public sealed class DrawLayout
{
    public const double MinSide = 220, MaxSide = 560, MinPreview = 110, MaxPreview = 600, MinStrip = 90, MaxStrip = 400;

    /// <summary>Settings of a newer version. They are written back as they were.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, System.Text.Json.JsonElement>? Unknown { get; set; }

    public bool ShowTools { get; set; } = true;
    public bool ShowPreview { get; set; } = true;
    public bool ShowSettings { get; set; } = true;
    public bool ShowCostumes { get; set; } = true;
    public double SideWidth { get; set; } = 290;
    public double PreviewHeight { get; set; } = 210;
    public double CostumesHeight { get; set; } = 158;
    public bool Grid { get; set; }
    public int GridSize { get; set; } = 16;
    public bool PixelLines { get; set; } = true;
    public bool Neighbours { get; set; }

    /// <summary>Puts the panels back as they were at first. The grid stays.</summary>
    public void Reset()
    {
        var first = new DrawLayout();
        (ShowTools, ShowPreview, ShowSettings, ShowCostumes) = (true, true, true, true);
        (SideWidth, PreviewHeight, CostumesHeight) = (first.SideWidth, first.PreviewHeight, first.CostumesHeight);
    }
}
