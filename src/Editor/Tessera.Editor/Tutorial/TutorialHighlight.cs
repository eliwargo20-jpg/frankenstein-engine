using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tessera.Editor.Tutorial;

/// <summary>
/// Draws frames around the things the tutorial talks about, over the whole window. It takes no clicks, so the real buttons
/// and blocks below it work as always. The first frame is what to use; the others (dashed) are where it goes.
/// </summary>
public sealed class TutorialHighlight : Control
{
    private static readonly IPen Gap = new Pen(Tokens.Background, 7);
    private static readonly IPen Frame = new Pen(Tokens.Accent, 2.5);
    private static readonly IPen Target = new Pen(Tokens.Accent, 2.5, new DashStyle([2, 1.5], 0));

    public TutorialHighlight() => IsHitTestVisible = false;

    public IReadOnlyList<Rect> Rects { get; private set; } = [];

    public void Show(IReadOnlyList<Rect> rects)
    {
        if (rects.SequenceEqual(Rects)) return;
        Rects = rects;
        InvalidateVisual();
    }

    public override void Render(DrawingContext ctx)
    {
        for (int i = 0; i < Rects.Count; i++)
        {
            // Stays inside the window, also for buttons at its edge.
            var r = Rects[i].Inflate(4).Intersect(new Rect(Bounds.Size).Deflate(2));
            if (r.Width <= 0 || r.Height <= 0) continue;
            ctx.DrawRectangle(null, Gap, r, 5, 5);
            ctx.DrawRectangle(null, i == 0 ? Frame : Target, r, 5, 5);
        }
    }
}
