namespace Tessera.Drawings;

/// <summary>Issue codes for drawings (TS24xx).</summary>
public static class DrawingIssueCodes
{
    /// <summary>error: a drawing file is too big, or can't be read.</summary>
    public const string Unreadable = "TS2401";
    /// <summary>error: a part of a drawing is wrong or unknown. The file is not opened, so that nothing in it gets lost.</summary>
    public const string Invalid = "TS2402";
    /// <summary>error: the picture made from the drawing is missing.</summary>
    public const string PictureMissing = "TS2403";
}
