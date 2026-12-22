using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Drawings;
using Tessera.EntityComponentSystem;
using Tessera.Engine.Tests.Phase3;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Engine.Tests.Phase7;

public sealed class DrawingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tessera-draw-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static readonly Rgba Red = new(255, 0, 0), Blue = new(0, 0, 255);

    /// <summary>Everything the editor writes is described in docs/schemas/drawing.schema.json.</summary>
    [Fact]
    public void Schema_DescribesWhatIsWritten()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Assertions.RepoRoot(), "docs", "schemas", "drawing.schema.json")))!;
        JsonNode Follow(JsonNode s) => s["$ref"] is { } r ? schema["$defs"]![r.GetValue<string>().Split('/')[^1]]! : s;
        void Check(JsonNode? value, JsonNode s, string at)
        {
            s = Follow(s);
            if (s["oneOf"] is JsonArray kinds) s = kinds.Select(k => Follow(k!)).Single(k => (string?)k["properties"]!["type"]!["const"] == (string?)value!["type"]);
            if (s["enum"] is JsonArray names) Assert.Contains((string?)value, names.Select(n => (string?)n));
            if (value is JsonObject o)
                foreach (var (key, child) in o) { Assert.True(s["properties"]?[key] is not null, $"{at}.{key} is not in the schema"); Check(child, s["properties"]![key]!, $"{at}.{key}"); }
            else if (value is JsonArray a)
            {
                if (s["minItems"] is { } least) Assert.True(a.Count >= (int)least, at);
                foreach (var child in a) Check(child, s["items"]!, at + "[]");
            }
        }
        Check(JsonNode.Parse(DrawingFormat.Serialize(Sample())), schema, "drawing");
        foreach (var (name, type) in new[] { ("layer", typeof(LayerBlend)), ("costume", typeof(CostumeKind)) })
            Assert.Equal(Enum.GetNames(type), schema["$defs"]![name]!["properties"]![type == typeof(LayerBlend) ? "blend" : "kind"]!["enum"]!.AsArray().Select(n => (string?)n));
    }

    // ------------------------------------------------------------------------------------------------ pixels

    [Fact]
    public void Copies_ShareTiles_UntilOneIsChanged()
    {
        var a = new PixelImage(200, 100);
        a[3, 3] = Red;
        a[150, 90] = Blue;
        var b = a.Clone();
        Assert.Same(a.Tile(0, 0), b.Tile(0, 0));
        Assert.Equal(a.Stamp(0, 0), b.Stamp(0, 0));
        b[4, 4] = Blue;
        a[5, 5] = Red;
        Assert.Equal(default, a[4, 4]);
        Assert.Equal(default, b[5, 5]);
        Assert.NotEqual(a.Stamp(0, 0), b.Stamp(0, 0));
        Assert.Same(a.Tile(2, 1), b.Tile(2, 1));
        Assert.Equal(new PixelBox(3, 3, 148, 88), b.Bounds());
        a[1000, -5] = Red; // outside: nothing happens
    }

    [Fact]
    public void Pixels_SurviveEncoding_AndDamageIsReported()
    {
        var a = new PixelImage(130, 70);
        for (int i = 0; i < 70; i++) a[i, i] = new((byte)i, 7, 9, (byte)(i + 1));
        var text = a.Encode();
        Assert.Equal(a.ToRgba(), PixelImage.Decode(130, 70, text).ToRgba());
        Assert.Equal(a.ToRgba(), PixelImage.FromRgba(130, 70, a.ToRgba()).ToRgba());
        Assert.Throws<InvalidDataException>(() => PixelImage.Decode(500, 70, text));
        Assert.Throws<InvalidDataException>(() => PixelImage.Decode(20, 20, text));
        Assert.ThrowsAny<Exception>(() => PixelImage.Decode(130, 70, text[..(text.Length / 8 * 4)]));
    }

    [Fact]
    public void AHalfTransparentStroke_DoesNotAddUp_AndTheEraserTakesAway()
    {
        var a = new PixelImage(60, 20);
        var stroke = new PixelStroke(a, new PixelBrush(Red, 8, 1, 0.5f));
        stroke.To(new(10, 10));
        stroke.To(new(50, 10));
        stroke.To(new(10, 10));
        Assert.Equal(128, a[30, 10].A, 1.0);
        Assert.Equal(0, a[30, 1].A);
        new PixelStroke(a, new PixelBrush(default, 4, Erase: true)).To(new(30, 10));
        Assert.Equal(0, a[30, 10].A);
        Assert.Equal(128, a[20, 10].A, 1.0);
    }

    [Fact]
    public void CrispStrokes_OnlySetWholePixels_AndStayInTheSelection()
    {
        var a = new PixelImage(16, 16);
        var pen = new PixelStroke(a, new PixelBrush(Red, 1, Crisp: true), PixelMask.Of(new(0, 0, 8, 16), 16, 16));
        pen.To(new(0.5f, 0.5f));
        pen.To(new(15.5f, 15.5f));
        for (int i = 0; i < 16; i++) Assert.Equal(i < 8 ? Red : default, a[i, i]);
        Assert.Equal(default, a[1, 0]);
    }

    [Fact]
    public void Fill_StopsAtOtherColors_AndCanFillEverywhere()
    {
        var a = new PixelImage(20, 20);
        for (int y = 0; y < 20; y++) a[10, y] = Blue;
        var all = a.Clone();
        PixelTools.Fill(a, 2, 2, Red);
        Assert.Equal(Red, a[9, 19]);
        Assert.Equal(default, a[11, 0]);
        PixelTools.Fill(all, 2, 2, Red, everywhere: true);
        Assert.Equal(Red, all[11, 0]);
        Assert.Equal(Blue, all[10, 5]);
    }

    [Fact]
    public void Selections_CutAndPaste()
    {
        var a = new PixelImage(20, 20);
        for (int y = 0; y < 20; y++) for (int x = 0; x < 20; x++) a[x, y] = Red;
        var lasso = PixelMask.Inside([new(2, 2), new(8, 2), new(8, 8), new(2, 8)], 20, 20);
        Assert.Equal(new PixelBox(2, 2, 6, 6), lasso.Bounds());
        var part = PixelTools.Cut(a, lasso);
        Assert.Equal((6, 6), (part.Width, part.Height));
        Assert.Equal(default, a[2, 2]);
        PixelTools.Paste(a, part, 2, 2);
        Assert.Equal(Red, a[2, 2]);
    }

    // ------------------------------------------------------------------------------------------------ shapes

    [Fact]
    public void Shapes_FillTheirBox_AndKnowInsideFromOutside()
    {
        var box = new DrawBox(new(10, 20), new(110, 80));
        foreach (var c in new[] { DrawShapes.Rectangle(box), DrawShapes.Rectangle(box, 12), DrawShapes.Ellipse(box), DrawShapes.Polygon(box, 5), DrawShapes.Polygon(box, 5, 0.5f) })
        {
            var item = new DrawPathItem(c) { Fill = DrawPaint.Solid(Red) };
            Assert.True(Vector2.Distance(box.Min, item.Bounds!.Value.Min) < 0.1f && Vector2.Distance(box.Max, item.Bounds!.Value.Max) < 0.1f);
            Assert.True(item.Hit(new(60, 50), 0));
            Assert.False(item.Hit(new(5, 5), 1));
        }
        var ring = new DrawPathItem(DrawShapes.Rectangle(box), DrawShapes.Rectangle(new(new(40, 40), new(80, 60)))) { Fill = DrawPaint.Solid(Red) };
        Assert.False(ring.Hit(new(60, 50), 1)); // the hole
        Assert.True(ring.Hit(new(20, 50), 1));
    }

    [Fact]
    public void AddingAPoint_KeepsTheFormOfTheLine()
    {
        var c = DrawShapes.Ellipse(new(default, new(100, 100)));
        var before = c.Segment(0);
        var middle = DrawMath.Curve(before.A, before.B, before.C, before.D, 0.7f);
        int at = c.Split(0, 0.5f);
        Assert.Equal(5, c.Nodes.Count);
        Assert.Equal(1, at);
        var (_, _, distance) = DrawMath.Nearest(c, middle);
        Assert.True(distance < 0.5f, $"{distance}");
        c.SetSmooth(1, false);
        Assert.Equal(default, c.Nodes[1].Out);
        c.SetSmooth(1, true);
        Assert.NotEqual(default, c.Nodes[1].Out);
    }

    [Fact]
    public void ALineDrawnByHand_GetsFewPoints()
    {
        var wave = Enumerable.Range(0, 200).Select(i => new Vector2(i, 30 * MathF.Sin(i / 20f))).ToList();
        var c = DrawMath.Smooth(wave, 1.5f, false);
        Assert.InRange(c.Nodes.Count, 4, 40);
        Assert.All(wave, p => Assert.True(DrawMath.Nearest(c, p).Distance < 4));
        Assert.Single(DrawMath.Smooth([new(3, 3)], 1, false).Nodes); // a click
    }

    [Fact]
    public void Tracing_FindsAreasHolesAndColors()
    {
        var a = new PixelImage(40, 40);
        for (int y = 5; y < 35; y++) for (int x = 5; x < 35; x++) if (x is < 15 or >= 25 || y is < 15 or >= 25) a[x, y] = Red;
        for (int y = 18; y < 22; y++) for (int x = 18; x < 22; x++) a[x, y] = Blue;
        var made = PixelTracer.Trace(a, smooth: false).Cast<DrawPathItem>().ToList();
        Assert.Equal([Red, Blue], made.Select(m => m.Fill.A));
        Assert.Equal(2, made[0].Contours.Count);
        Assert.All(made[0].Contours, c => Assert.Equal(4, c.Nodes.Count));
        Assert.True(made[0].Hit(new(10, 10), 0));
        Assert.False(made[0].Hit(new(16.5f, 16.5f), 0));
        Assert.Empty(PixelTracer.Trace(new PixelImage(5, 5)));
    }

    // ------------------------------------------------------------------------------------------------ the file

    private static Drawing Sample()
    {
        var d = new Drawing { Name = "Hero", Width = 100, Height = 80, Origin = new(0.5f, 1) };
        var v = Costume.Empty(CostumeKind.Vector, "stand", 100, 80);
        v.Layers[0].Items.Add(new DrawPathItem(DrawShapes.Ellipse(new(default, new(50, 50))))
        {
            Opacity = 0.5f, Fill = new(PaintKind.Radial, Red, Blue with { A = 100 }, 45), Stroke = new(Blue, 3, LineCap.Flat, LineJoin.Sharp, LineDash.Dashed),
        });
        v.Layers[0].Items.Add(new DrawGroupItem([new DrawTextItem { Text = "Hi \"you\"\nthere", Bold = true, Matrix = Matrix3x2.CreateRotation(0.3f) }, new DrawGroupItem([new DrawPathItem(DrawShapes.Line(default, new(9, 9)))])]));
        v.Layers.Add(new DrawLayer { Name = "Top", Visible = false, Locked = true, Opacity = 0.25f, Blend = LayerBlend.Multiply });
        d.Costumes.Add(v);
        var b = Costume.Empty(CostumeKind.Bitmap, "jump", 100, 80);
        b.Layers[0].Pixels![99, 79] = Red;
        d.Costumes.Add(b);
        return d;
    }

    [Fact]
    public void ADrawing_SurvivesSaving()
    {
        var text = DrawingFormat.Serialize(Sample());
        var issues = new IssueList();
        var read = DrawingFormat.Deserialize(text, issues);
        Assert.True(read is not null, string.Join("\n", issues.Items));
        Assert.Empty(issues.Items);
        Assert.Equal(text, DrawingFormat.Serialize(read!));
        Assert.Equal(Red, read!.Costumes[1].Layers[0].Pixels![99, 79]);
        Assert.Equal("Hi \"you\"\nthere", ((DrawTextItem)((DrawGroupItem)read.Costumes[0].Layers[0].Items[1]).Items[0]).Text);
        Assert.Equal(text, DrawingFormat.Serialize(read.Clone()));
    }

    [Theory]
    [InlineData("\"type\": \"path\"", "\"type\": \"mesh\"")]
    [InlineData("\"kind\": \"Radial\"", "\"kind\": \"Conic\"")]
    [InlineData("\"blend\": \"Multiply\"", "\"blend\": \"Burn\"")]
    [InlineData("\"width\": 100", "\"width\": 100000")]
    [InlineData("\"width\": 100", "\"width\": 300")] // the pixels no longer fit
    [InlineData("\"crisp\": false", "\"crips\": false")]
    [InlineData("\"color\": \"#0000FF\"", "\"color\": \"blue\"")]
    public void AnUnknownOrWrongPart_IsNeverReadHalf(string from, string to)
    {
        var text = DrawingFormat.Serialize(Sample());
        Assert.Contains(from, text);
        var issues = new IssueList();
        Assert.Null(DrawingFormat.Deserialize(text.Replace(from, to), issues));
        Assert.True(issues.HasErrors);
    }

    [Fact]
    public void TheHeader_IsReadWithoutThePixels()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        var d = Sample();
        var random = new Random(1);
        for (int y = 0; y < 80; y++) for (int x = 0; x < 100; x++) d.Costumes[1].Layers[0].Pixels![x, y] = new((byte)random.Next(256), (byte)random.Next(256), 0);
        var path = project.FullPath("Drawings/Hero.drawing.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, DrawingFormat.Serialize(d));
        Assert.True(new FileInfo(path).Length > 16 * 1024);
        Assert.Equal(new DrawingLibrary.Header(d.Id, "Hero", d.Texture), DrawingLibrary.ReadHeader(path));

        project.Assets.Refresh(new IssueList(), true);
        Assert.Equal(AssetType.Drawing, project.Assets.Get(d.Id)!.Type);
        var issues = new IssueList();
        DrawingLibrary.ValidateProject(project, issues);
        Assert.Contains(issues.Items, i => i.Code == DrawingIssueCodes.PictureMissing);

        File.WriteAllText(path, "{ \"id\": ");
        issues = new IssueList();
        project.Assets.Refresh(issues, true);
        Assert.Contains(issues.Items, i => i.Code == DrawingIssueCodes.Unreadable);
        Assert.Equal("{ \"id\": ", File.ReadAllText(path));
    }

    [Fact]
    public void ACopyOfTheFile_GetsItsOwnPicture()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        var d = Sample();
        var path = project.FullPath("Drawings/Hero.drawing.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, DrawingFormat.Serialize(d));
        project.Assets.Refresh(new IssueList(), true);
        AssetFiles.Duplicate(project, project.Assets.Get(d.Id)!);
        project.Assets.Refresh(new IssueList(), true);
        var copy = Assert.Single(DrawingLibrary.Files(project.RootPath), f => f.Relative != "Drawings/Hero.drawing.json");
        var header = DrawingLibrary.ReadHeader(copy.Full)!;
        Assert.NotEqual(d.Id, header.Id);
        Assert.NotEqual(d.Texture, header.Texture);
    }

    [Theory]
    [InlineData(1, 256, 256)]
    [InlineData(5, 100, 80)]
    [InlineData(256, 512, 512)]
    [InlineData(16, 2048, 2048)]
    public void TheSheet_HoldsEveryCostume(int count, int width, int height)
    {
        var s = SheetLayout.For(count, width, height)!.Value;
        Assert.True(s.Columns * s.Rows >= count && s.Columns * (s.Rows - 1) < count);
        Assert.True(s.Width <= SheetLayout.MaxSheet && s.Height <= SheetLayout.MaxSheet);
        Assert.Null(SheetLayout.For(17, 2048, 2048));
    }

    // ------------------------------------------------------------------------------------------------ SVG

    [Fact]
    public void Svg_GoesOutAndComesBack()
    {
        var c = Sample().Costumes[0];
        c.Layers[1].Visible = true;
        var svg = SvgWriter.Write(c, 100, 80);
        var read = SvgReader.Read(svg);
        Assert.Empty(read.LeftOut);
        Assert.Equal((100f, 80f), (read.Width, read.Height));
        var group = Assert.IsType<DrawGroupItem>(Assert.Single(read.Items));
        var ellipse = Assert.IsType<DrawPathItem>(group.Items[0]);
        var original = (DrawPathItem)c.Layers[0].Items[0];
        Assert.Equal((original.Fill.Kind, original.Fill.A, original.Fill.B), (ellipse.Fill.Kind, ellipse.Fill.A, ellipse.Fill.B));
        Assert.Equal(original.Stroke, ellipse.Stroke);
        Assert.Equal(0.5f, ellipse.Opacity);
        Assert.Equal(4, ellipse.Contours[0].Nodes.Count);
        Assert.True(ellipse.Contours[0].Closed);
        Assert.Equal("Hi \"you\"\nthere", ((DrawTextItem)((DrawGroupItem)group.Items[1]).Items[0]).Text);
    }

    [Fact]
    public void Svg_ReadsShapesTransformsArcsAndStyles()
    {
        var read = SvgReader.Read("""
            <?xml version="1.0"?><!DOCTYPE svg PUBLIC "-//W3C//DTD SVG 1.1//EN" "http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd">
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 50 50" width="100" height="100">
              <g transform="translate(10 0) scale(2)" style="fill:red;stroke:none"><rect width="5" height="5"/></g>
              <path d="M10,20a10,10 0 1 0 20 0a10 10 0 1 0-20 0z" fill="rgb(0,128,0)" stroke="currentColor" stroke-width=".5"/>
              <path d="M0 0h10v10H0zM2 2l3 0 0 3z" fill="#00f8"/>
              <image href="file:///c:/secret.png"/><rect width="3" height="3" display="none"/>
            </svg>
            """);
        Assert.Equal(3, read.Items.Count);
        Assert.Equal(["embedded pictures"], read.LeftOut);
        var rect = (DrawPathItem)read.Items[0];
        Assert.Equal(new DrawBox(new(20, 0), new(40, 20)), rect.Bounds);
        Assert.Equal((DrawPaint.Solid(Red), false), (rect.Fill, rect.Stroke.Visible));
        var circle = (DrawPathItem)read.Items[1];
        Assert.True(Vector2.Distance(new(20, 20), circle.Bounds!.Value.Min) < 0.2f && Vector2.Distance(new(60, 60), circle.Bounds.Value.Max) < 0.2f, $"{circle.Bounds}");
        Assert.Equal((new Rgba(0, 128, 0), 1f), (circle.Fill.A, circle.Stroke.Width));
        var two = (DrawPathItem)read.Items[2];
        Assert.Equal([4, 3], two.Contours.Select(c => c.Nodes.Count));
        Assert.Equal(new Rgba(0, 0, 255, 136), two.Fill.A);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("<html/>")]
    [InlineData("<svg width='0'/>")]
    public void OtherFiles_AreNotSvg(string text) => Assert.Throws<InvalidDataException>(() => SvgReader.Read(text));

    // ------------------------------------------------------------------------------------------------ in the game

    private static AssetMeta Meta() => new() { Id = "hero", Type = AssetType.Texture, SliceWidth = 10, SliceHeight = 10, Costumes = ["stand", "jump", "Fall 3"] };

    [Fact]
    public void CostumeNames_AreInTheMetaFile_AndOneCostumeIsShown()
    {
        var issues = new IssueList();
        var meta = AssetMeta.Deserialize(Meta().Serialize(), issues)!;
        Assert.Empty(issues.Items);
        Assert.Equal(["stand", "jump", "Fall 3"], meta.Costumes);
        Assert.Equal(3, SpriteSheet.FrameCount(meta, 20, 20)); // the last cell is empty
        Assert.Equal(new PixelRect(0, 0, 10, 10), SpriteSheet.GetFrameRect(meta, 20, 20, -1));
        Assert.Equal(new PixelRect(0, 10, 10, 10), SpriteSheet.GetFrameRect(meta, 20, 20, 2));
        Assert.DoesNotContain("costumes", new AssetMeta { Id = "x" }.Serialize());
    }

    [Fact]
    public void Blocks_SwitchCostumes()
    {
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        var png = project.FullPath("Assets/hero.png");
        File.WriteAllBytes(png, AnimationTestData.Png(20, 20));
        File.WriteAllText(png + ".meta", Meta().Serialize());
        project.Assets.Refresh(new IssueList(), false);

        SpriteRenderer Run(string body, int start = 0)
        {
            var h = new BlockHarness();
            h.Services.Assets = project.Assets;
            var (o, _) = h.Spawn("Hero", BlockHarness.Script(body));
            var s = o.AddComponent(new SpriteRenderer { Sprite = new Core.AssetRef("hero"), Frame = start });
            h.Frames(2);
            return s;
        }
        string Switch(string value) => $$"""[ { "block": "costume.switch", "inputs": { "costume": {{value}} } } ]""";
        Assert.Equal(1, Run(Switch("\"JUMP\"")).Frame);
        Assert.Equal(2, Run(Switch("\"fall 3\"")).Frame);
        Assert.Equal(2, Run(Switch("3")).Frame);
        Assert.Equal(0, Run(Switch("4")).Frame); // goes round, like in Scratch
        Assert.Equal(1, Run(Switch("\"nothing\""), 1).Frame);
        Assert.Equal(0, Run("""[ { "block": "costume.next" } ]""", 2).Frame);
        Assert.Equal(1, Run("""[ { "block": "costume.next" } ]""", -1).Frame);
        Assert.Equal(2, Run("""[ { "block": "costume.previous" } ]""").Frame);
        Assert.Equal(2, Run("""[ { "block": "logic.if", "inputs": { "condition": { "block": "logic.equals", "inputs": { "a": { "block": "costume.current", "inputs": { "what": "name" } }, "b": "jump" } } }, "branches": { "then": [ { "block": "costume.next" } ] } } ]""", 1).Frame);
    }
}
