using System.Numerics;
using System.Text;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.UI;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>Font files of a project: reading them, the letters they make, and texts that use them.</summary>
public sealed class FontTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static byte At(FileFont f, char c, float x, float y)
    {
        // x and y in font units: 1000 = letter size. The atlas has 48 pixels for it.
        var g = f.Glyph(new Rune(c)).Glyph;
        int px = (int)MathF.Floor(x * 0.048f) - g.OffsetX, py = (int)MathF.Floor((800 - y) * 0.048f) - g.OffsetY;
        return px < 0 || py < 0 || px >= g.Source.Width || py >= g.Source.Height ? (byte)0 : f.Pixels[(g.Source.Y + py) * FileFont.AtlasWidth + g.Source.X + px];
    }

    public static TheoryData<string> Kinds => new("TrueType", "OpenType");
    private static byte[] Data(string kind) => kind == "TrueType" ? TestFonts.TrueType() : TestFonts.OpenType();

    [Theory, MemberData(nameof(Kinds))]
    public void Letters_AreWhereTheFontSays(string kind)
    {
        var f = new FileFont(Data(kind));
        Assert.Equal(6, f.CharacterCount);
        Assert.Equal(1.1f, f.LineHeight, 3);
        Assert.Equal(28.8f, f.Glyph(new Rune('A')).Glyph.Advance, 2);
        Assert.True(At(f, 'A', 300, 350) > 200 && At(f, 'A', 120, 20) > 128 && At(f, 'A', 60, 350) < 128 && At(f, 'A', 300, 740) < 128, "box");
        // C is the box of A, 100 to the right and 50 up.
        Assert.True(At(f, 'C', 150, 350) < 128 && At(f, 'C', 220, 80) > 128 && At(f, 'C', 580, 730) > 128, "moved box");
        // The round letter: a hole in the middle, ink at the sides, nothing in the corners.
        Assert.True(At(f, 'o', 300, 250) < 60 && At(f, 'o', 100, 250) > 160 && At(f, 'o', 300, 450) > 160 && At(f, 'o', 70, 20) < 110, "ring");
        Assert.Equal(0, f.Glyph(new Rune(' ')).Glyph.Source.Width);
    }

    [Theory, MemberData(nameof(Kinds))]
    public void PartsThatOverlap_HaveNoSeam(string kind)
    {
        var f = new FileFont(Data(kind));
        // Along the right side of the first box, which is inside the second one.
        for (int y = 260; y <= 440; y += 20) Assert.True(At(f, 'B', 300, y) > 170, $"seam at {y}: {At(f, 'B', 300, y)}");
        Assert.True(At(f, 'B', 300, 350) > 220 && At(f, 'B', 120, 350) > 128 && At(f, 'B', 120, 20) > 128);
        Assert.True(At(f, 'B', 540, 350) < 128 && At(f, 'B', 340, 100) < 128 && At(f, 'B', 60, 350) < 128, "outside");
        Assert.True(At(f, 'B', 400, 600) < 60);
    }

    [Fact]
    public void DamagedFiles_NeverCrash()
    {
        Assert.Throws<InvalidDataException>(() => new FileFont([]));
        Assert.Throws<InvalidDataException>(() => new FileFont(Encoding.ASCII.GetBytes("This is a text and not a font.")));
        var random = new Random(5);
        int fonts = 0;
        foreach (var good in new[] { TestFonts.TrueType(), TestFonts.OpenType() })
            for (int i = 0; i < 1500; i++)
            {
                var bad = (byte[])good.Clone();
                if (i % 3 == 0) bad = bad[..random.Next(bad.Length)];
                else for (int n = random.Next(1, 6); n > 0; n--) bad[random.Next(bad.Length)] = (byte)random.Next(256);
                try
                {
                    var f = new FileFont(bad);
                    foreach (var c in "ABCo 漢") f.Glyph(new Rune(c));
                    fonts++;
                }
                catch (InvalidDataException) { }
            }
        Assert.True(fonts > 100, $"{fonts}");
    }

    [Fact]
    public void TheAtlasGrows_AndLettersStayWhereTheyAre()
    {
        var f = new FileFont(TestFonts.TrueType());
        var a = f.Glyph(new Rune('A')).Glyph;
        int version = f.Version;
        Assert.Equal(a, f.Glyph(new Rune('A')).Glyph);
        Assert.Equal(version, f.Version);
        f.Glyph(new Rune('B'));
        Assert.True(f.Version > version);
        var (rgba, height, _) = f.CopyRgba();
        Assert.Equal(FileFont.AtlasWidth * height * 4, rgba.Length);
        Assert.Equal(f.Pixels[a.Source.Y * FileFont.AtlasWidth + a.Source.X + 20], rgba[(a.Source.Y * FileFont.AtlasWidth + a.Source.X + 20) * 4]);
    }

    [Fact]
    public void MissingCharacters_ComeFromTheBuiltInFont_OnTheSameLine()
    {
        var f = new FileFont(TestFonts.TrueType());
        var both = TextLayout.Create("AZ", 1, font: f);
        Assert.Equal([f.TextureId, BuiltInFont.Texture], both.Glyphs.Select(g => g.Texture));
        // Both stand on the line, 0.8 below the top. The border around a letter is 6 of 48 pixels.
        Assert.All(both.Glyphs, g => Assert.Equal(-0.8f, g.Min.Y + 6 / 48f, 0.03f));
        Assert.Equal(1.1f, both.Size.Y, 3);
        Assert.Equal(2.2f, TextLayout.Create("A\nA", 1, font: f).Size.Y, 3);
        Assert.False(TextFont.IsFont("some-picture"));
        Assert.All(both.Glyphs, g => Assert.True(TextFont.IsFont(g.Texture)));
    }

    private (GameProject Project, AssetRef Font) WithFont(byte[] data, string name = "Mine.ttf")
    {
        var project = ProjectCreator.Create(_tmp.Path, "Game", "blank");
        Directory.CreateDirectory(project.FullPath("Assets"));
        File.WriteAllBytes(project.FullPath("Assets/" + name), data);
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        return (project, new AssetRef(project.Assets.GetByPath("Assets/" + name)!.Id));
    }

    [Fact]
    public void EveryTextOnTheScreen_UsesItsFont()
    {
        var (project, font) = WithFont(TestFonts.TrueType());
        var scene = new Scene("Main");
        scene.CreateObject("Camera").AddComponent(new Camera());
        scene.CreateObject("a").AddComponent(new TextRenderer { Text = "A", Font = font });
        scene.CreateObject("b").AddComponent(new UiLabel { Text = "A", Font = font });
        scene.CreateObject("c").AddComponent(new UiButton { Text = "A", Font = font });
        scene.CreateObject("d").AddComponent(new UiTextBox { Text = "A", Font = font });
        scene.CreateObject("e").AddComponent(new UiDialogue { Text = "A", Speaker = "", Font = font });
        scene.CreateObject("f").AddComponent(new UiLabel { Text = "A" });
        scene = new Serialization.SceneSerializer().Deserialize(new Serialization.SceneSerializer().Serialize(scene), new IssueList())!;
        var queue = new RenderQueue2D { Assets = project.Assets };
        queue.Build(scene);
        var own = ProjectFonts.For(project.Assets, font);
        Assert.IsType<FileFont>(own);
        foreach (var name in "abcde") Assert.Contains(queue.Sprites, d => d.Owner?.Name == name.ToString() && d.TextureId == own.TextureId);
        Assert.DoesNotContain(queue.Sprites, d => d.Owner?.Name == "f" && d.TextureId == own.TextureId);
        Assert.Same(own, ProjectFonts.ByTexture(project.Assets, own.TextureId));
    }

    [Fact]
    public void AFontThatIsReplaced_IsReadAgain_AndADamagedOneFallsBack()
    {
        var (project, font) = WithFont(TestFonts.TrueType());
        var first = ProjectFonts.For(project.Assets, font);
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        Assert.Same(first, ProjectFonts.For(project.Assets, font));
        File.WriteAllBytes(project.FullPath("Assets/Mine.ttf"), TestFonts.OpenType());
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        Assert.NotSame(first, ProjectFonts.For(project.Assets, font));
        File.WriteAllText(project.FullPath("Assets/Mine.ttf"), "broken");
        project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        Assert.Same(BuiltInFont.Default, ProjectFonts.For(project.Assets, font));
        Assert.Same(BuiltInFont.Default, ProjectFonts.For(project.Assets, new AssetRef("gone")));
        Assert.Same(BuiltInFont.Default, ProjectFonts.For(null, font));
    }

    [Fact]
    public void Validation_KnowsWhatTheFontHas()
    {
        var (project, font) = WithFont(TestFonts.TrueType());
        List<string> Check(AssetRef f)
        {
            var scene = new Scene("Main");
            scene.CreateObject("t").AddComponent(new TextRenderer { Text = "漢字", Font = f });
            var issues = new IssueList();
            TextValidation.Validate(scene, issues, project.Assets);
            return issues.Items.Select(i => i.Message).ToList();
        }
        Assert.Contains("漢 字", Check(default).Single());
        Assert.DoesNotContain("漢", Check(font).Single());
        Assert.True(new FileFont(TestFonts.TrueType(embedding: 2)).EmbeddingForbidden);
        Assert.False(((FileFont)ProjectFonts.For(project.Assets, font)).EmbeddingForbidden);
    }
}
