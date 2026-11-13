using System.Buffers.Binary;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Engine.Tests;

/// <summary>Builders for tiny image headers and animation test projects.</summary>
internal static class AnimationTestData
{
    public static byte[] Png(int width, int height, string chunk = "IHDR")
    {
        var b = new byte[33];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 13);
        for (int i = 0; i < 4; i++) b[12 + i] = (byte)chunk[i];
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), (uint)height);
        b[24] = 8; b[25] = 6; // bit depth, RGBA
        return b;
    }

    public static byte[] Bmp(int width, int height, int dibSize = 40)
    {
        var b = new byte[54];
        b[0] = (byte)'B'; b[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(2), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(10), 54);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(14), (uint)dibSize);
        if (dibSize == 12)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(20), (ushort)height);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(18), width);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(22), height);
        }
        return b;
    }

    public static byte[] Tga(int width, int height, byte imageType = 2, byte depth = 32)
    {
        var b = new byte[18];
        b[2] = imageType;
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(12), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(14), (ushort)height);
        b[16] = depth;
        return b;
    }

    public static byte[] Jpeg(int width, int height)
    {
        var list = new List<byte> { 0xFF, 0xD8 };
        // APP0 (JFIF) segment of length 16
        list.AddRange([0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        // DHT marker (C4) must be skipped, not mistaken for a frame header
        list.AddRange([0xFF, 0xC4, 0x00, 0x04, 0x00, 0x00]);
        // SOF2 (progressive)
        list.AddRange([0xFF, 0xC2, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1]);
        list.AddRange([0xFF, 0xD9]);
        return list.ToArray();
    }

    public static string Meta(string id, int slice = 16, int margin = 0, int spacing = 0, string type = "Texture") => slice > 0
        ? $$"""{ "formatVersion": 1, "id": "{{id}}", "type": "{{type}}", "filter": "Point", "slice": { "width": {{slice}}, "height": {{slice}}, "margin": {{margin}}, "spacing": {{spacing}} } }"""
        : $$"""{ "formatVersion": 1, "id": "{{id}}", "type": "{{type}}" }""";

    public static string Clip(string id, string texture, string frames, string extra = "") =>
        $$"""{ "formatVersion": 1, "id": "{{id}}", "name": "{{id}}", "texture": "{{texture}}", "frames": {{frames}}, "fps": 10{{extra}} }""";

    public static AnimationClip Code(string id, int[] frames, float fps = 10, bool loop = true, float[]? durations = null, string texture = "tex") =>
        new() { Id = id, Name = id, Texture = texture, Frames = frames, Fps = fps, Loop = loop, Durations = durations };

    /// <summary>Writes a 64x32 sprite sheet (16x16 cells => 4 columns x 2 rows = 8 frames) into the project.</summary>
    public static void WriteSheet(string root, string id = "tex-player", string file = "Assets/player.png")
    {
        var full = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, Png(64, 32));
        File.WriteAllText(full + ".meta", Meta(id));
    }
}

public class AnimationImageInfoTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(64, 32)]
    [InlineData(4096, 300)]
    public void Png_ReadsIhdrSize(int w, int h)
    {
        Assert.True(ImageInfo.TryGetSize(AnimationTestData.Png(w, h), ".png", out var width, out var height));
        Assert.Equal((w, h), (width, height));
    }

    [Fact]
    public void Png_FromFile_ReportsFormat()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "a.png");
        File.WriteAllBytes(path, AnimationTestData.Png(48, 16));
        Assert.True(ImageInfo.TryGetSize(path, out var w, out var h, out var format));
        Assert.Equal((48, 16, ImageInfo.ImageFormat.Png), (w, h, format));
    }

    [Fact]
    public void Png_CorruptOrTruncated_ReturnsFalse()
    {
        var png = AnimationTestData.Png(10, 10);
        Assert.False(ImageInfo.TryGetSize(png[..20], ".png", out _, out _));            // truncated inside IHDR
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Png(10, 10, "IDAT"), ".png", out _, out _)); // first chunk not IHDR
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Png(0, 10), ".png", out _, out _));
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Png(100000, 10), ".png", out _, out _)); // absurd size
        Assert.False(ImageInfo.TryGetSize(png[..4], ".png", out var w, out var h));
        Assert.Equal((0, 0), (w, h));
    }

    [Fact]
    public void Bmp_InfoHeader_TopDown_AndCoreHeader()
    {
        Assert.True(ImageInfo.TryGetSize(AnimationTestData.Bmp(30, 20), ".bmp", out var w, out var h));
        Assert.Equal((30, 20), (w, h));
        Assert.True(ImageInfo.TryGetSize(AnimationTestData.Bmp(30, -20), ".bmp", out w, out h)); // top-down
        Assert.Equal((30, 20), (w, h));
        Assert.True(ImageInfo.TryGetSize(AnimationTestData.Bmp(7, 9, dibSize: 12), ".bmp", out w, out h));
        Assert.Equal((7, 9), (w, h));
        Assert.True(ImageInfo.TryGetSize(AnimationTestData.Bmp(5, 6, dibSize: 124), ".bmp", out w, out h)); // V5 header
        Assert.Equal((5, 6), (w, h));
    }

    [Fact]
    public void Bmp_Corrupt_ReturnsFalse()
    {
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Bmp(30, 20)[..20], ".bmp", out _, out _));
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Bmp(30, 20, dibSize: 7), ".bmp", out _, out _));
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Bmp(-3, 20), ".bmp", out _, out _));
    }

    [Fact]
    public void Tga_NeedsExtensionHint_AndValidHeader()
    {
        var tga = AnimationTestData.Tga(40, 24);
        Assert.True(ImageInfo.TryGetSize(tga, ".tga", out var w, out var h));
        Assert.Equal((40, 24), (w, h));
        Assert.True(ImageInfo.TryGetSize(tga, ".TGA", out _, out _));
        Assert.False(ImageInfo.TryGetSize(tga, ".png", out _, out _)); // no signature => not guessed
        Assert.False(ImageInfo.TryGetSize(tga, null, out _, out _));
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Tga(40, 24, imageType: 77), ".tga", out _, out _));
        Assert.False(ImageInfo.TryGetSize(AnimationTestData.Tga(40, 24, depth: 13), ".tga", out _, out _));
        Assert.False(ImageInfo.TryGetSize(tga[..10], ".tga", out _, out _));

        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "s.tga");
        File.WriteAllBytes(path, tga);
        Assert.True(ImageInfo.TryGetSize(path, out w, out h, out var format));
        Assert.Equal((40, 24, ImageInfo.ImageFormat.Tga), (w, h, format));
    }

    [Fact]
    public void Jpeg_WalksSegmentsToFrameHeader()
    {
        var jpg = AnimationTestData.Jpeg(640, 480);
        Assert.True(ImageInfo.TryGetSize(jpg, ".jpg", out var w, out var h));
        Assert.Equal((640, 480), (w, h));

        // Through a non-seekable-from-prefix path: from a file.
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "p.jpeg");
        File.WriteAllBytes(path, jpg);
        Assert.True(ImageInfo.TryGetSize(path, out w, out h));
        Assert.Equal((640, 480), (w, h));
    }

    [Fact]
    public void Jpeg_TruncatedOrGarbage_ReturnsFalse()
    {
        var jpg = AnimationTestData.Jpeg(640, 480);
        Assert.False(ImageInfo.TryGetSize(jpg[..12], ".jpg", out _, out _));
        Assert.False(ImageInfo.TryGetSize(jpg[..30], ".jpg", out _, out _));
        var bad = (byte[])jpg.Clone();
        bad[2] = 0x00; bad[3] = 0x00; // breaks the marker chain after SOI
        Assert.False(ImageInfo.TryGetSize(bad, ".jpg", out _, out _));
        Assert.False(ImageInfo.TryGetSize(new byte[] { 0xFF, 0xD8, 0xFF, 0xDA, 0, 2 }, ".jpg", out _, out _)); // scan before frame
    }

    [Fact]
    public void MissingEmptyOrRandomFiles_ReturnFalse_NeverThrow()
    {
        using var tmp = new TempDir();
        Assert.False(ImageInfo.TryGetSize(Path.Combine(tmp.Path, "nope.png"), out _, out _));
        Assert.False(ImageInfo.TryGetSize("", out _, out _));
        Assert.False(ImageInfo.TryGetSize(tmp.Path, out _, out _)); // a directory
        var empty = Path.Combine(tmp.Path, "empty.png");
        File.WriteAllBytes(empty, []);
        Assert.False(ImageInfo.TryGetSize(empty, out _, out _));
        var rnd = new Random(1234);
        for (int i = 0; i < 200; i++)
        {
            var data = new byte[rnd.Next(0, 64)];
            rnd.NextBytes(data);
            if (data.Length > 1 && i % 3 == 0) { data[0] = 0xFF; data[1] = 0xD8; } // fuzz the JPEG walker too
            ImageInfo.TryGetSize(data, i % 2 == 0 ? ".tga" : ".png", out _, out _);
        }
        Assert.False(ImageInfo.TryGetSize((byte[])null!, ".png", out _, out _));
    }
}

public class AnimationSpriteSheetTests
{
    [Fact]
    public void FrameRects_AreRowMajorFromTopLeft_WithMarginAndSpacing()
    {
        var meta = new AssetMeta { Type = AssetType.Texture, SliceWidth = 16, SliceHeight = 16, SliceMargin = 2, SliceSpacing = 1 };
        // 2 + 16*3 + 1*2 + 2 = 54 wide => 3 columns; 2 + 16*2 + 1 + 2 = 37 high => 2 rows.
        Assert.Equal((3, 2), SpriteSheet.GridSize(meta, 54, 37));
        Assert.Equal(6, SpriteSheet.FrameCount(meta, 54, 37));
        Assert.Equal(new PixelRect(2, 2, 16, 16), SpriteSheet.GetFrameRect(meta, 54, 37, 0));
        Assert.Equal(new PixelRect(36, 2, 16, 16), SpriteSheet.GetFrameRect(meta, 54, 37, 2));
        Assert.Equal(new PixelRect(2, 19, 16, 16), SpriteSheet.GetFrameRect(meta, 54, 37, 3));
        Assert.Equal(new PixelRect(19, 19, 16, 16), SpriteSheet.GetFrameRect(meta, 54, 37, 4));
        // Out of range / negative / not a sheet => whole texture
        Assert.Equal(new PixelRect(0, 0, 54, 37), SpriteSheet.GetFrameRect(meta, 54, 37, 6));
        Assert.Equal(new PixelRect(0, 0, 54, 37), SpriteSheet.GetFrameRect(meta, 54, 37, -1));
        Assert.Equal(new PixelRect(0, 0, 54, 37), SpriteSheet.GetFrameRect(new AssetMeta(), 54, 37, 1));
    }

    [Fact]
    public void FrameCount_PartialCellsAreDropped_AndTooSmallImageHasNone()
    {
        var meta = new AssetMeta { Type = AssetType.Texture, SliceWidth = 16, SliceHeight = 16 };
        Assert.Equal(4 * 2, SpriteSheet.FrameCount(meta, 70, 40)); // 70/16 = 4 cols, 40/16 = 2 rows
        Assert.Equal(0, SpriteSheet.FrameCount(meta, 8, 8));
    }
}

public class AnimationClipTests
{
    private static (AnimationClip? Clip, IssueList Issues) Parse(string text)
    {
        var issues = new IssueList { CurrentFile = "Animations/Test.anim.json" };
        return (AnimationClip.Deserialize(text, issues), issues);
    }

    [Fact]
    public void Parse_ValidClip_AndSerializeIsDeterministic()
    {
        const string text = """{ "formatVersion": 1, "id": "player-run", "name": "Player Run", "texture": "tex-player", "frames": [8,9,10,11], "fps": 12, "loop": true }""";
        var (clip, issues) = Parse(text);
        Assertions.NoErrors(issues.Items);
        Assert.NotNull(clip);
        Assert.Equal("player-run", clip!.Id);
        Assert.Equal("Player Run", clip.Name);
        Assert.Equal("tex-player", clip.Texture);
        Assert.Equal([8, 9, 10, 11], clip.Frames);
        Assert.Equal(12f, clip.Fps);
        Assert.True(clip.Loop);
        Assert.Null(clip.Durations);
        Assert.Equal(4.0 / 12.0, clip.Duration, 6);

        var json = clip.Serialize();
        Assert.Equal(
            "{\n  \"formatVersion\": 1,\n  \"id\": \"player-run\",\n  \"name\": \"Player Run\",\n  \"texture\": \"tex-player\",\n  \"frames\": [8, 9, 10, 11],\n  \"fps\": 12,\n  \"loop\": true\n}\n",
            json);
        var (again, issues2) = Parse(json);
        Assertions.NoErrors(issues2.Items);
        Assert.Equal(json, again!.Serialize());
    }

    [Fact]
    public void Parse_Durations_OverrideFps_AndRoundTrip()
    {
        var (clip, issues) = Parse(AnimationTestData.Clip("hit", "tex", "[0, 1, 2]", ", \"loop\": false, \"durations\": [0.1, 0.5, 0.25]"));
        Assertions.NoErrors(issues.Items);
        Assert.False(clip!.Loop);
        Assert.Equal(0.85, clip.Duration, 5);
        Assert.Equal(0.5, clip.GetStepDuration(1), 5);
        Assert.Contains("\"durations\": [0.1, 0.5, 0.25]", clip.Serialize());
        var (again, _) = Parse(clip.Serialize());
        Assert.Equal(clip.Durations, again!.Durations);
    }

    [Fact]
    public void Parse_DefaultsLoopTrue_NameFallsBackToId_AndWarnsWithoutFormatVersion()
    {
        var (clip, issues) = Parse("""{ "id": "idle", "texture": "tex", "frames": [0] }""");
        Assert.NotNull(clip);
        Assert.True(clip!.Loop);
        Assert.Equal("idle", clip.Name);
        Assert.Equal(12f, clip.Fps);
        var w = Assertions.HasIssue(issues.Items, IssueCodes.MissingFormatVersion);
        Assert.Equal(IssueSeverity.Warning, w.Severity);
    }

    [Fact]
    public void Parse_UnknownField_ErrorWithDidYouMeanHint()
    {
        var (clip, issues) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0], "fsp": 10, "_note": "custom ok" }""");
        Assert.Null(clip);
        var issue = Assertions.HasIssue(issues.Items, IssueCodes.UnknownField);
        Assert.Equal("fsp", issue.JsonPath);
        Assert.Equal("Animations/Test.anim.json", issue.File);
        Assert.Contains("\"fps\"", issue.Hint);
        Assert.Single(issues.Items, i => i.Code == IssueCodes.UnknownField); // "_note" allowed
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("241")]
    [InlineData("\"fast\"")]
    public void Parse_InvalidFps(string fps)
    {
        var (clip, issues) = Parse($$"""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0], "fps": {{fps}} }""");
        Assert.Null(clip);
        var issue = Assertions.HasIssue(issues.Items, AnimationIssueCodes.InvalidFps);
        Assert.Equal("fps", issue.JsonPath);
        Assert.NotNull(issue.Hint);
    }

    [Fact]
    public void Parse_Fps240_IsAllowed()
    {
        var (clip, issues) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0], "fps": 240 }""");
        Assertions.NoErrors(issues.Items);
        Assert.Equal(240f, clip!.Fps);
    }

    [Theory]
    [InlineData("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [] }""")]
    [InlineData("""{ "formatVersion": 1, "id": "a", "texture": "t" }""")]
    public void Parse_EmptyOrMissingFrames(string text)
    {
        var (clip, issues) = Parse(text);
        Assert.Null(clip);
        var issue = Assertions.HasIssue(issues.Items, AnimationIssueCodes.EmptyFrames);
        Assert.Equal("frames", issue.JsonPath);
        Assert.Contains("[0, 1, 2", issue.Hint);
    }

    [Fact]
    public void Parse_BadFrameEntries_ReportEachIndexPath()
    {
        var (clip, issues) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [1, -1, 2.5, "x"] }""");
        Assert.Null(clip);
        var paths = issues.Items.Where(i => i.Code == AnimationIssueCodes.InvalidFrameIndex).Select(i => i.JsonPath).ToList();
        Assert.Equal(["frames[1]", "frames[2]", "frames[3]"], paths);
    }

    [Fact]
    public void Parse_FramesNotArray_WrongType()
    {
        var (_, issues) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": 3 }""");
        Assert.Equal("frames", Assertions.HasIssue(issues.Items, IssueCodes.WrongType).JsonPath);
    }

    [Fact]
    public void Parse_TooManyFrames()
    {
        var frames = "[" + string.Join(",", Enumerable.Repeat("0", AnimationClip.MaxFrames + 1)) + "]";
        var (_, issues) = Parse($$"""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": {{frames}} }""");
        Assertions.HasIssue(issues.Items, AnimationIssueCodes.TooManyFrames);
    }

    [Fact]
    public void Parse_DurationsLengthMismatch_AndInvalidValues()
    {
        var (c1, i1) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0, 1], "durations": [0.1] }""");
        Assert.Null(c1);
        var mismatch = Assertions.HasIssue(i1.Items, AnimationIssueCodes.DurationsLengthMismatch);
        Assert.Equal("durations", mismatch.JsonPath);
        Assert.Contains("one duration", mismatch.Hint);

        var (c2, i2) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0, 1, 2], "durations": [0.1, 0, 61] }""");
        Assert.Null(c2);
        Assert.Equal(["durations[1]", "durations[2]"], i2.Items.Where(i => i.Code == AnimationIssueCodes.InvalidDuration).Select(i => i.JsonPath));

        var (_, i3) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0], "durations": 0.1 }""");
        Assert.Equal("durations", Assertions.HasIssue(i3.Items, IssueCodes.WrongType).JsonPath);
    }

    [Fact]
    public void Parse_InvalidIdsAndMissingTexture()
    {
        var (c1, i1) = Parse("""{ "formatVersion": 1, "id": "bad id!", "texture": "t", "frames": [0] }""");
        Assert.Null(c1);
        Assert.Equal("id", Assertions.HasIssue(i1.Items, IssueCodes.InvalidId).JsonPath);

        var (c2, i2) = Parse("""{ "formatVersion": 1, "id": "a", "texture": "../x", "frames": [0] }""");
        Assert.Null(c2);
        Assert.Equal("texture", Assertions.HasIssue(i2.Items, IssueCodes.InvalidId).JsonPath);

        var (c3, i3) = Parse("""{ "formatVersion": 1, "id": "a", "frames": [0] }""");
        Assert.Null(c3);
        var missing = Assertions.HasIssue(i3.Items, IssueCodes.MissingField);
        Assert.Equal("texture", missing.JsonPath);
        Assert.Contains("slice", missing.Hint);

        var (c4, i4) = Parse("""{ "formatVersion": 1, "texture": "t", "frames": [0] }""");
        Assert.Null(c4);
        Assertions.HasIssue(i4.Items, IssueCodes.MissingField);
    }

    [Fact]
    public void Parse_NewerOrBadFormatVersion()
    {
        var (c1, i1) = Parse("""{ "formatVersion": 2, "id": "a", "texture": "t", "frames": [0] }""");
        Assert.Null(c1);
        Assert.Equal("formatVersion", Assertions.HasIssue(i1.Items, AnimationIssueCodes.UnsupportedClipFormat).JsonPath);
        var (c2, i2) = Parse("""{ "formatVersion": "one", "id": "a", "texture": "t", "frames": [0] }""");
        Assert.Null(c2);
        Assertions.HasIssue(i2.Items, AnimationIssueCodes.UnsupportedClipFormat);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{ \"id\": ")]
    [InlineData("{ \"frames\": [[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]] }")]
    public void Parse_GarbageNeverThrows(string text)
    {
        var (clip, issues) = Parse(text);
        Assert.Null(clip);
        Assert.True(issues.HasErrors);
    }

    [Fact]
    public void StepTiming_FpsAndBoundaries()
    {
        var clip = AnimationTestData.Code("c", [5, 6, 7], fps: 10);
        Assert.Equal(0, clip.GetStepAt(-1));
        Assert.Equal(0, clip.GetStepAt(0));
        Assert.Equal(0, clip.GetStepAt(0.05));
        Assert.Equal(1, clip.GetStepAt(0.1));
        Assert.Equal(2, clip.GetStepAt(0.25));
        Assert.Equal(2, clip.GetStepAt(99));
        Assert.Equal(0, clip.GetStepDuration(-1));
        Assert.Equal(0, clip.GetStepDuration(3));
    }
}

public class AnimationLibraryTests
{
    static AnimationLibraryTests() => AnimationModule.Initialize(ComponentRegistry.Default);

    [Fact]
    public void Load_ScansNestedFolders_InPathOrder_AndIgnoresOtherFiles()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/Player/Run.anim.json", AnimationTestData.Clip("player-run", "tex", "[0, 1]"));
        tmp.File("Animations/Idle.anim.json", AnimationTestData.Clip("idle", "tex", "[0]"));
        tmp.File("Animations/.gitkeep", "");
        tmp.File("Animations/notes.txt", "hello");
        tmp.File("Animations/readme.json", "{}");

        var issues = new IssueList();
        var lib = AnimationLibrary.Load(tmp.Path, issues);
        Assert.Equal(["idle", "player-run"], lib.All.Select(c => c.Id));
        Assert.Equal("Animations/Player/Run.anim.json", lib.Get("player-run")!.RelativePath);
        Assert.Null(lib.Get("nope"));
        Assert.Null(lib.Get(null));
        Assertions.NoErrors(issues.Items);
        var naming = Assertions.HasIssue(issues.Items, AnimationIssueCodes.ClipFileNaming);
        Assert.Equal("Animations/readme.json", naming.File);
        Assert.Equal(IssueSeverity.Warning, naming.Severity);
    }

    [Fact]
    public void Load_NoFolder_IsEmpty()
    {
        using var tmp = new TempDir();
        var issues = new IssueList();
        Assert.Equal(0, AnimationLibrary.Load(tmp.Path, issues).Count);
        Assert.Empty(issues.Items);
    }

    [Fact]
    public void Load_DuplicateIds_FirstWins_AndErrorNamesBothFiles()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/A.anim.json", AnimationTestData.Clip("run", "tex", "[0]"));
        tmp.File("Animations/B.anim.json", AnimationTestData.Clip("run", "tex", "[1]"));
        var issues = new IssueList();
        var lib = AnimationLibrary.Load(tmp.Path, issues);
        Assert.Equal(1, lib.Count);
        Assert.Equal([0], lib.Get("run")!.Frames);
        var dup = Assertions.HasIssue(issues.Items, AnimationIssueCodes.DuplicateClipId);
        Assert.Equal("Animations/B.anim.json", dup.File);
        Assert.Equal("id", dup.JsonPath);
        Assert.Contains("Animations/A.anim.json", dup.Message);
        Assert.Contains("run-2", dup.Hint);
    }

    [Fact]
    public void Load_InvalidAndOversizedFiles_AreReportedWithFile_AndSkipped()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/Good.anim.json", AnimationTestData.Clip("good", "tex", "[0]"));
        tmp.File("Animations/Bad.anim.json", """{ "formatVersion": 1, "id": "bad", "texture": "tex", "frames": [0], "fps": 0 }""");
        tmp.File("Animations/Huge.anim.json", new string(' ', (int)AnimationLibrary.MaxClipFileBytes + 1));
        var issues = new IssueList();
        var lib = AnimationLibrary.Load(tmp.Path, issues);
        Assert.Equal(["good"], lib.All.Select(c => c.Id));
        Assert.Equal("Animations/Bad.anim.json", Assertions.HasIssue(issues.Items, AnimationIssueCodes.InvalidFps).File);
        Assert.Equal("Animations/Huge.anim.json", Assertions.HasIssue(issues.Items, AnimationIssueCodes.ClipFileTooLarge).File);
    }

    [Fact]
    public void Add_RejectsDuplicates()
    {
        var lib = new AnimationLibrary([AnimationTestData.Code("a", [0]), AnimationTestData.Code("a", [1])]);
        Assert.Equal(1, lib.Count);
        Assert.False(lib.Add(AnimationTestData.Code("a", [2])));
        Assert.True(lib.Add(AnimationTestData.Code("b", [2])));
    }

    [Fact]
    public void Indexer_ProducesAnimationClipEntries()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/Run.anim.json", AnimationTestData.Clip("player-run", "tex", "[0]"));
        var entries = AnimationLibrary.Indexer(tmp.Path, new IssueList()).ToList();
        var e = Assert.Single(entries);
        Assert.Equal(("player-run", AssetType.AnimationClip, "Animations/Run.anim.json"), (e.Id, e.Type, e.RelativePath));
        Assert.Equal(AssetType.AnimationClip, e.Meta.Type);
        Assert.Equal("player-run", e.Meta.Id);
        Assert.True(File.Exists(e.FullPath));
    }

    [Fact]
    public void Indexer_RegisteredWithAssetDatabase_ResolvesClipIds()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/Run.anim.json", AnimationTestData.Clip("player-run", "tex", "[0]"));
        var db = new AssetDatabase(tmp.Path);
        var issues = new IssueList();
        db.Refresh(issues, createMissingMeta: false);
        Assert.Equal(AssetType.AnimationClip, db.Get("player-run")!.Type);
        Assert.Equal("player-run", db.GetByPath("Animations/Run.anim.json")!.Id);
    }

    // ---- Project validation ----------------------------------------------------------------------------------

    private static GameProject CreateProject(TempDir tmp, Action<string>? populate = null, string clipId = "player-run", bool addRenderer = true)
    {
        ComponentRegistry.Default.Register<SpriteAnimator>();
        var project = ProjectCreator.Create(tmp.Path, "Game");
        AnimationTestData.WriteSheet(project.RootPath);
        populate?.Invoke(project.RootPath);
        var issues = new IssueList();
        var scene = project.LoadScene(project.Scenes[0].Id, issues)!;
        var hero = scene.CreateObject("Hero");
        if (addRenderer) hero.AddComponent(new SpriteRenderer());
        hero.AddComponent(new SpriteAnimator { Clip = new AssetRef(clipId) });
        project.SaveScene(scene);
        return project;
    }

    private static void WriteRunClip(string root, string frames = "[4, 5, 6, 7]") =>
        File.WriteAllText(Path.Combine(root, "Animations", "Run.anim.json"), AnimationTestData.Clip("player-run", "tex-player", frames));

    [Fact]
    public void ProjectValidator_ClipAssetRef_PassesThroughIndexer()
    {
        using var tmp = new TempDir();
        var project = CreateProject(tmp, root => WriteRunClip(root));
        var report = ProjectValidator.Validate(project.RootPath);
        Assert.True(report.IsValid, string.Join("\n", report.Issues));

        var issues = new IssueList();
        var reopened = ProjectLoader.Open(project.RootPath).Project!;
        var lib = AnimationLibrary.ValidateProject(reopened, issues);
        Assertions.NoErrors(issues.Items);
        Assert.Empty(issues.Items);
        Assert.NotNull(lib.Get("player-run"));
    }

    [Fact]
    public void ProjectValidator_UnknownClipId_And_WrongAssetType()
    {
        using var tmp = new TempDir();
        var project = CreateProject(tmp, root => WriteRunClip(root), clipId: "no-such-clip");
        var missing = Assertions.HasIssue(ProjectValidator.Validate(project.RootPath).Issues, IssueCodes.MissingAsset);
        Assert.Contains("player-run", missing.Hint); // suggests the existing clip

        using var tmp2 = new TempDir();
        var project2 = CreateProject(tmp2, root => WriteRunClip(root), clipId: "tex-player");
        var mismatch = Assertions.HasIssue(ProjectValidator.Validate(project2.RootPath).Issues, IssueCodes.AssetTypeMismatch);
        Assert.Contains("AnimationClip", mismatch.Message);
    }

    [Fact]
    public void ProjectValidator_ReportsClipParseErrors_ThroughIndexer()
    {
        using var tmp = new TempDir();
        var project = CreateProject(tmp, root => File.WriteAllText(Path.Combine(root, "Animations", "Run.anim.json"),
            """{ "formatVersion": 1, "id": "player-run", "texture": "tex-player", "frames": [0], "loop": "yes" }"""));
        var issue = Assertions.HasIssue(ProjectValidator.Validate(project.RootPath).Issues, IssueCodes.WrongType);
        Assert.Equal("Animations/Run.anim.json", issue.File);
        Assert.Equal("loop", issue.JsonPath);
    }

    [Fact]
    public void ValidateProject_FrameOutOfRange_HasPathAndHint()
    {
        using var tmp = new TempDir();
        var project = CreateProject(tmp, root => WriteRunClip(root, "[0, 7, 8, 12]"));
        var issues = new IssueList();
        AnimationLibrary.ValidateProject(ProjectLoader.Open(project.RootPath).Project!, issues);
        var errors = issues.Items.Where(i => i.Code == AnimationIssueCodes.FrameOutOfRange).ToList();
        Assert.Equal(["frames[2]", "frames[3]"], errors.Select(e => e.JsonPath));
        Assert.All(errors, e => Assert.Equal("Animations/Run.anim.json", e.File));
        Assert.Contains("4 column(s) x 2 row(s) = 8 frames", errors[0].Hint);
        Assert.Contains("0 to 7", errors[0].Hint);
    }

    [Fact]
    public void ValidateProject_TextureProblems()
    {
        using var tmp = new TempDir();
        var root = tmp.Path;
        tmp.File("Assets/plain.png.meta", AnimationTestData.Meta("tex-plain", slice: 0));
        File.WriteAllBytes(Path.Combine(root, "Assets/plain.png"), AnimationTestData.Png(32, 32));
        tmp.File("Assets/sound.wav", "RIFF");
        tmp.File("Assets/sound.wav.meta", AnimationTestData.Meta("snd", slice: 0, type: "Audio"));
        tmp.File("Assets/broken.png", "not an image");
        tmp.File("Assets/broken.png.meta", AnimationTestData.Meta("tex-broken"));
        AnimationTestData.WriteSheet(root);

        tmp.File("Animations/A.anim.json", AnimationTestData.Clip("a", "tex-missing", "[0]"));
        tmp.File("Animations/B.anim.json", AnimationTestData.Clip("b", "snd", "[0]"));
        tmp.File("Animations/C.anim.json", AnimationTestData.Clip("c", "tex-plain", "[0]"));
        tmp.File("Animations/D.anim.json", AnimationTestData.Clip("d", "tex-broken", "[0]"));

        var db = new AssetDatabase(root);
        db.Refresh(new IssueList(), createMissingMeta: false);
        var issues = new IssueList();
        AnimationLibrary.ValidateProject(root, db, issues);

        var missing = Assertions.HasIssue(issues.Items, AnimationIssueCodes.ClipTextureMissing);
        Assert.Equal(("Animations/A.anim.json", "texture"), (missing.File, missing.JsonPath));
        Assert.Contains("tex-player", missing.Hint); // suggests the sliced sheet
        Assert.Equal("Animations/B.anim.json", Assertions.HasIssue(issues.Items, AnimationIssueCodes.ClipTextureWrongType).File);
        var notSheet = Assertions.HasIssue(issues.Items, AnimationIssueCodes.TextureNotSpriteSheet);
        Assert.Contains("Assets/plain.png.meta", notSheet.Hint);
        var unknown = Assertions.HasIssue(issues.Items, AnimationIssueCodes.TextureSizeUnknown);
        Assert.Equal(IssueSeverity.Warning, unknown.Severity);
        Assert.Equal("Animations/D.anim.json", unknown.File);
    }

    [Fact]
    public void ValidateClip_CodeBuiltClip_DurationsMismatchAndEmpty()
    {
        using var tmp = new TempDir();
        AnimationTestData.WriteSheet(tmp.Path);
        var db = new AssetDatabase(tmp.Path);
        db.Refresh(new IssueList(), false);
        var issues = new IssueList();
        AnimationLibrary.ValidateClip(AnimationTestData.Code("x", [0, 1], durations: [0.1f], texture: "tex-player"), db, issues);
        Assertions.HasIssue(issues.Items, AnimationIssueCodes.DurationsLengthMismatch);
        AnimationLibrary.ValidateClip(AnimationTestData.Code("y", [], texture: "tex-player"), db, issues);
        Assertions.HasIssue(issues.Items, AnimationIssueCodes.EmptyFrames);
    }

    [Fact]
    public void ValidateScene_AnimatorWithoutRenderer_Warns()
    {
        var scene = new Scene("S");
        var o = scene.CreateObject("Ghost");
        o.AddComponent(new SpriteAnimator());
        var ok = scene.CreateObject("Fine");
        ok.AddComponent(new SpriteRenderer());
        ok.AddComponent(new SpriteAnimator());
        var issues = new IssueList();
        AnimationLibrary.ValidateScene(scene, issues);
        var w = Assert.Single(issues.Items);
        Assert.Equal(AnimationIssueCodes.AnimatorWithoutRenderer, w.Code);
        Assert.Equal(IssueSeverity.Warning, w.Severity);
        Assert.Equal("objects[0].components[1]", w.JsonPath);
    }

    [Fact]
    public void SpriteAnimator_SerializesThroughSceneSerializer()
    {
        ComponentRegistry.Default.Register<SpriteAnimator>();
        var scene = new Scene("S");
        var o = scene.CreateObject("Hero");
        o.AddComponent(new SpriteRenderer());
        o.AddComponent(new SpriteAnimator { Clip = new AssetRef("player-run"), PlayOnStart = false, Speed = 2 });
        var serializer = new SceneSerializer(ComponentRegistry.Default);
        var json = serializer.Serialize(scene);
        Assert.Contains("\"type\": \"SpriteAnimator\"", json);
        Assert.Contains("\"clip\": \"player-run\"", json);
        var issues = new IssueList();
        var back = serializer.Deserialize(json, issues)!;
        Assertions.NoErrors(issues.Items);
        var anim = back.FindByName("Hero")!.GetComponent<SpriteAnimator>()!;
        Assert.Equal(("player-run", false, 2f), (anim.Clip.Id, anim.PlayOnStart, anim.Speed));

        var desc = ComponentRegistry.Default.Get("SpriteAnimator")!;
        Assert.Equal("2D", desc.Category);
        Assert.Equal(AssetType.AnimationClip, desc.FindProperty("clip")!.AssetType);
        Assert.Equal(0, desc.FindProperty("speed")!.Min);
    }
}

public class AnimationAnimatorTests
{
    private static (SpriteAnimator Anim, SpriteRenderer Renderer, GameServices Services, Scene Scene) Setup(params AnimationClip[] clips)
    {
        var scene = new Scene("S");
        var services = new GameServices();
        services.Register(new AnimationLibrary(clips));
        scene.Services = services;
        var o = scene.CreateObject("Hero-" + Guid.NewGuid().ToString("N")[..6]);
        var r = o.AddComponent(new SpriteRenderer());
        var a = o.AddComponent(new SpriteAnimator());
        return (a, r, services, scene);
    }

    private static List<string> CaptureWarnings(Action action, string mustContain)
    {
        var list = new List<string>();
        void Handler(LogEntry e) { if (e.Level == LogLevel.Warning && e.Message.Contains(mustContain)) lock (list) list.Add(e.Message); }
        Log.Logged += Handler;
        try { action(); }
        finally { Log.Logged -= Handler; }
        return list;
    }

    [Fact]
    public void Play_SetsTextureAndFirstFrame_AndLoopsAtFps()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("run", [8, 9, 10, 11], fps: 10, texture: "tex-player"));
        a.Play("run");
        Assert.Equal("run", a.CurrentClipId);
        Assert.True(a.IsPlaying);
        Assert.Equal("tex-player", r.Sprite.Id);
        Assert.Equal(8, r.Frame);
        Assert.Equal(8, a.CurrentFrameIndex);

        a.OnUpdate(0.05f);
        Assert.Equal(8, r.Frame);
        a.OnUpdate(0.05f);
        Assert.Equal(9, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(10, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(11, r.Frame);
        Assert.Equal(3, a.CurrentStep);
        a.OnUpdate(0.1f); // wraps
        Assert.Equal(8, r.Frame);
        Assert.True(a.IsPlaying);
        Assert.InRange(a.NormalizedTime, 0f, 0.01f);

        a.OnUpdate(0.4f * 3 + 0.25f); // several loops in one large step => 0.25 into the clip
        Assert.Equal(10, r.Frame);
    }

    [Fact]
    public void NonLoopingClip_HoldsLastFrame_AndRaisesFinishedOnce()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("hit", [0, 1, 2], fps: 10, loop: false));
        int finished = 0;
        a.Finished += s => { Assert.Same(a, s); finished++; };
        a.Play("hit");
        a.OnUpdate(0.1f);
        Assert.Equal(1, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(2, r.Frame);
        Assert.Equal(0, finished);
        a.OnUpdate(0.1f);
        Assert.Equal(1, finished);
        Assert.Equal(2, r.Frame);
        Assert.False(a.IsPlaying);
        Assert.True(a.IsFinished);
        Assert.Equal(1f, a.NormalizedTime);
        Assert.Equal("hit", a.CurrentClipId); // still assigned

        for (int i = 0; i < 10; i++) a.OnUpdate(0.1f);
        a.Play("hit"); // same clip without restart: stays finished
        a.OnUpdate(0.1f);
        Assert.Equal(1, finished);
        Assert.Equal(2, r.Frame);

        a.Play("hit", restart: true);
        Assert.Equal(0, r.Frame);
        Assert.True(a.IsPlaying);
        a.OnUpdate(1f);
        Assert.Equal(2, finished);
    }

    [Fact]
    public void Durations_OverrideFps()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("d", [3, 4, 5], fps: 1, durations: [0.1f, 0.5f, 0.2f]));
        a.Play("d");
        a.OnUpdate(0.1f);
        Assert.Equal(4, r.Frame);
        a.OnUpdate(0.4f);
        Assert.Equal(4, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(5, r.Frame);
        a.OnUpdate(0.2f);
        Assert.Equal(3, r.Frame); // looped
    }

    [Fact]
    public void Speed_ZeroPauses_TwoDoubles_NegativeActsAsZero()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("run", [0, 1, 2, 3], fps: 10));
        a.Play("run");
        a.Speed = 0;
        a.OnUpdate(5f);
        Assert.Equal(0, r.Frame);
        Assert.True(a.IsPlaying);
        a.Speed = -3;
        a.OnUpdate(5f);
        Assert.Equal(0, r.Frame);
        a.Speed = 2;
        a.OnUpdate(0.05f);
        Assert.Equal(1, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(3, r.Frame);
        a.Speed = float.NaN;
        a.OnUpdate(0.1f);
        Assert.Equal(3, r.Frame);
    }

    [Fact]
    public void Play_SwitchingAndRestartSemantics()
    {
        var (a, r, _, _) = Setup(
            AnimationTestData.Code("run", [0, 1, 2, 3], fps: 10, texture: "tex-a"),
            AnimationTestData.Code("idle", [6, 7], fps: 2, texture: "tex-b"));
        a.Play("run");
        a.OnUpdate(0.15f);
        Assert.Equal(1, r.Frame);

        a.Play("run"); // already playing: continue uninterrupted
        Assert.Equal(1, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(2, r.Frame);

        a.Play("run", restart: true);
        Assert.Equal(0, r.Frame);
        Assert.Equal(0, a.Time);

        a.Play("idle");
        Assert.Equal(("idle", "tex-b", 6), (a.CurrentClipId, r.Sprite.Id, r.Frame));
        a.OnUpdate(0.5f);
        Assert.Equal(7, r.Frame);

        a.Play("run");
        Assert.Equal(("tex-a", 0), (r.Sprite.Id, r.Frame));
    }

    [Fact]
    public void Play_UnknownId_WarnsOnce_AndKeepsCurrentClip()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("run", [0, 1], fps: 10));
        a.Play("run");
        var id = "missing-" + Guid.NewGuid().ToString("N")[..8];
        var warnings = CaptureWarnings(() => { a.Play(id); a.Play(id); a.Play(id, restart: true); }, id);
        Assert.Single(warnings);
        Assert.Equal("run", a.CurrentClipId);
        Assert.True(a.IsPlaying);
    }

    [Fact]
    public void Play_NullStops_AndStopKeepsFrame_PlayResumes()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("run", [0, 1, 2, 3], fps: 10));
        a.Play("run");
        a.OnUpdate(0.1f);
        a.Stop();
        Assert.False(a.IsPlaying);
        a.OnUpdate(0.5f);
        Assert.Equal(1, r.Frame);
        Assert.Equal("run", a.CurrentClipId);

        a.Play("run"); // resumes where it stopped
        Assert.True(a.IsPlaying);
        Assert.Equal(1, r.Frame);
        a.OnUpdate(0.1f);
        Assert.Equal(2, r.Frame);

        a.Play(null);
        Assert.Null(a.CurrentClipId);
        Assert.False(a.IsPlaying);
        Assert.Equal(-1, a.CurrentFrameIndex);
        Assert.Equal(2, r.Frame); // renderer keeps the last frame
        a.OnUpdate(1f);
        Assert.Equal(2, r.Frame);
    }

    [Fact]
    public void MissingRenderer_WarnsOnce_AndDoesNothing()
    {
        var scene = new Scene("S");
        var services = new GameServices();
        services.Register(new AnimationLibrary([AnimationTestData.Code("run", [0, 1], fps: 10)]));
        scene.Services = services;
        var name = "Lonely-" + Guid.NewGuid().ToString("N")[..8];
        var o = scene.CreateObject(name);
        var a = o.AddComponent(new SpriteAnimator { Clip = new AssetRef("run") });
        var warnings = CaptureWarnings(() =>
        {
            a.OnStart();
            for (int i = 0; i < 5; i++) a.OnUpdate(0.1f);
            a.Play("run", restart: true);
        }, name);
        Assert.Single(warnings);
        Assert.Equal(0, a.Time);
    }

    [Fact]
    public void OnStart_PlaysClipProperty_OnlyWhenPlayOnStart()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("run", [4, 5], fps: 10, texture: "tex"));
        a.Clip = new AssetRef("run");
        a.OnStart();
        Assert.True(a.IsPlaying);
        Assert.Equal(4, r.Frame);

        var (b, r2, _, _) = Setup(AnimationTestData.Code("run", [4, 5], fps: 10));
        b.Clip = new AssetRef("run");
        b.PlayOnStart = false;
        b.OnStart();
        Assert.False(b.IsPlaying);
        Assert.Null(b.CurrentClipId);
        Assert.Equal(-1, r2.Frame);
    }

    [Fact]
    public void Library_LoadedLazilyFromProjectRoot_AndShared()
    {
        using var tmp = new TempDir();
        tmp.File("Animations/Run.anim.json", AnimationTestData.Clip("run", "tex", "[2, 3]"));
        var scene = new Scene("S");
        var services = new GameServices { ProjectRoot = tmp.Path };
        scene.Services = services;
        var o = scene.CreateObject("Hero");
        var r = o.AddComponent(new SpriteRenderer());
        var a = o.AddComponent(new SpriteAnimator());
        a.Play("run");
        Assert.Equal(2, r.Frame);
        var lib = services.Get<AnimationLibrary>();
        Assert.NotNull(lib);
        Assert.NotNull(lib!.Get("run"));
    }

    [Fact]
    public void ExplicitLibrary_And_ClipObject_WorkWithoutGame()
    {
        var scene = new Scene("S"); // no services: editor-like
        var o = scene.CreateObject("Preview");
        var r = o.AddComponent(new SpriteRenderer());
        var a = o.AddComponent(new SpriteAnimator { Library = new AnimationLibrary([AnimationTestData.Code("x", [1, 2], fps: 10)]) });
        a.Play("x");
        a.Advance(0.1f);
        Assert.Equal(2, r.Frame);

        var clip = AnimationTestData.Code("code", [9], fps: 10);
        a.PlayClip(clip);
        Assert.Equal(("code", 9), (a.CurrentClipId, r.Frame));
    }

    [Fact]
    public void IAnimationPlayer_GameplayCodeCanSwitchClips()
    {
        var (a, r, _, _) = Setup(AnimationTestData.Code("idle", [0], fps: 10), AnimationTestData.Code("run", [1, 2], fps: 10));
        IAnimationPlayer player = a.GameObject!.Components.OfType<IAnimationPlayer>().Single();
        player.Play("idle");
        Assert.Equal("idle", player.CurrentClipId);
        player.Play("run");
        Assert.Equal(1, r.Frame);
        player.Stop();
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public void SceneRunner_DrivesAnimator_WithTimeScale()
    {
        var (a, r, services, scene) = Setup(AnimationTestData.Code("run", [0, 1, 2, 3], fps: 10));
        a.Clip = new AssetRef("run");
        var runner = new SceneRunner(scene, services);
        runner.Update(0.0f); // OnStart
        Assert.Equal(0, r.Frame);
        runner.Update(0.1f);
        Assert.Equal(1, r.Frame);
        services.Time.TimeScale = 0.5f;
        runner.Update(0.1f);
        Assert.Equal(1, r.Frame); // 0.15 s
        runner.Update(0.1f);
        Assert.Equal(2, r.Frame); // 0.20 s
        runner.Paused = true;
        runner.Update(0.1f);
        Assert.Equal(2, r.Frame);
        runner.Shutdown();
    }
}
