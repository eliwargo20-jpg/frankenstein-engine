using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Tessera.Core;
using Tessera.Editor.SceneEditor;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.SceneManagement;

namespace Tessera.Editor.AssetBrowser;

/// <summary>Some text in a font of the project, drawn the same way as in the Scene view.</summary>
internal sealed class FontSample : Control
{
    private const float Units = 10; // height of the picture in world units
    private readonly GameProject _project;
    private readonly Scene _scene = new("Sample");
    private readonly RenderQueue2D _queue = new();
    private readonly SpritePainter _painter = new();
    private readonly TextRenderer _text;

    public FontSample(GameProject project, string font)
    {
        _project = project;
        Height = 150;
        ClipToBounds = true;
        _text = _scene.CreateObject("Text").AddComponent(new TextRenderer { Text = "Hello! 0123456789\nABCDEFGHIJKLMNOPQRSTUVWXYZ\nabcdefghijklmnopqrstuvwxyz", Font = new AssetRef(font), Size = 1.5f });
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Tokens.Background, new Rect(Bounds.Size));
        if (Bounds.Width < 10) return;
        double scale = Bounds.Height / Units;
        _text.MaxWidth = (float)(Bounds.Width / scale) - 1;
        // Long rows of letters wrap, so the text gets smaller until it fits.
        _queue.Assets = _project.Assets;
        for (_text.Size = 1.5f; _text.Size > 0.5f; _text.Size -= 0.1f)
            if (TextLayout.Create(_text.Text, _text.Size, _text.MaxWidth, font: ProjectFonts.For(_project.Assets, _text.Font)).Size.Y < Units - 0.6f) break;
        _queue.Build(_scene);
        _painter.Draw(context, _queue.Sprites, p => new Point(Bounds.Width / 2 + p.X * scale, Bounds.Height / 2 - p.Y * scale), scale, Bounds.Size, _project);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _painter.Clear();
    }
}
