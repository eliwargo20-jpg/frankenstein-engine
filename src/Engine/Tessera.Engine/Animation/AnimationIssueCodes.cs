namespace Tessera.Animation;

/// <summary>
/// Stable validation codes of the sprite animation system (range TS1601-TS1649). Codes never change meaning; new checks
/// get new codes. Generic JSON problems in clip files (invalid JSON, unknown fields, wrong types, bad ids) use the
/// shared codes in <see cref="Validation.IssueCodes"/> (TS1001-TS1009).
/// </summary>
public static class AnimationIssueCodes
{
    /// <summary>error: "fps" is not a number in (0, 240].</summary>
    public const string InvalidFps = "TS1601";
    /// <summary>error: "frames" is missing or empty.</summary>
    public const string EmptyFrames = "TS1602";
    /// <summary>error: an entry of "frames" is not a whole number &gt;= 0.</summary>
    public const string InvalidFrameIndex = "TS1603";
    /// <summary>error: "durations" does not have one entry per frame.</summary>
    public const string DurationsLengthMismatch = "TS1604";
    /// <summary>error: an entry of "durations" is not a number in (0, 60] seconds.</summary>
    public const string InvalidDuration = "TS1605";
    /// <summary>error: two clip files use the same id.</summary>
    public const string DuplicateClipId = "TS1606";
    /// <summary>error: the clip's "texture" id does not match any asset.</summary>
    public const string ClipTextureMissing = "TS1607";
    /// <summary>error: the clip's "texture" points to an asset that is not a Texture.</summary>
    public const string ClipTextureWrongType = "TS1608";
    /// <summary>error: the clip's texture has no "slice" in its .meta, so it has no frames.</summary>
    public const string TextureNotSpriteSheet = "TS1609";
    /// <summary>error: a frame index is not smaller than the texture's frame count.</summary>
    public const string FrameOutOfRange = "TS1610";
    /// <summary>warning: the texture's pixel size could not be read, so frame indices could not be checked.</summary>
    public const string TextureSizeUnknown = "TS1611";
    /// <summary>warning: a .json file in Animations/ does not end with ".anim.json" and is ignored.</summary>
    public const string ClipFileNaming = "TS1612";
    /// <summary>error: a clip file is larger than <see cref="AnimationLibrary.MaxClipFileBytes"/> or cannot be read.</summary>
    public const string ClipFileTooLarge = "TS1613";
    /// <summary>error: a clip has more than <see cref="AnimationClip.MaxFrames"/> frames.</summary>
    public const string TooManyFrames = "TS1614";
    /// <summary>warning: Animations/ holds more than <see cref="AnimationLibrary.MaxClipFiles"/> clip files; the rest are ignored.</summary>
    public const string TooManyClipFiles = "TS1615";
    /// <summary>warning: a SpriteAnimator has no SpriteRenderer on the same object, so it has nothing to animate.</summary>
    public const string AnimatorWithoutRenderer = "TS1616";
    /// <summary>error: the clip's "formatVersion" is newer than this engine supports or malformed.</summary>
    public const string UnsupportedClipFormat = "TS1617";
    /// <summary>error: an entry of "events" has no name, or its frame is not a position in "frames".</summary>
    public const string InvalidEvent = "TS1618";
}
