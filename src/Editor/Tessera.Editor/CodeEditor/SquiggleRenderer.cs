using Avalonia;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Tessera.Editor.CodeEditor;

/// <summary>A problem to underline. Lines and columns count from 1; a length of 0 means the word that starts there.</summary>
public readonly record struct Squiggle(int Line, int Column, int Length, bool IsError);

/// <summary>Underlines in a text editor: wavy for errors, dotted for warnings.</summary>
internal sealed class SquiggleRenderer(TextEditor editor, Func<IEnumerable<Squiggle>> problems) : IBackgroundRenderer
{
    private static readonly IPen ErrorPen = new Pen(Tokens.Error, 1.6);
    private static readonly IPen WarningPen = new Pen(Tokens.Warning, 1.6, new DashStyle([1, 1.5], 0));

    public KnownLayer Layer => KnownLayer.Selection;

    public void Refresh() => editor.TextArea.TextView.InvalidateLayer(Layer);

    public void Draw(TextView textView, DrawingContext ctx)
    {
        if (!textView.VisualLinesValid) return;
        foreach (var p in problems())
            if (SegmentOf(editor.Document, p) is { } segment)
                foreach (var r in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                    {
                    if (p.IsError) DrawWave(ctx, ErrorPen, r.BottomLeft, r.Right);
                    else ctx.DrawLine(WarningPen, r.BottomLeft - new Point(0, 1), new Point(Math.Max(r.Right, r.X + 4), r.Bottom - 1));
                }
    }

    /// <summary>The text a problem covers (at least one character), or null when its line no longer exists.</summary>
    internal static TextSegment? SegmentOf(TextDocument doc, Squiggle p)
    {
        if (p.Line <= 0 || p.Line > doc.LineCount) return null;
        var line = doc.GetLineByNumber(p.Line);
        int start = Math.Min(line.Offset + Math.Max(p.Column - 1, 0), line.EndOffset);
        int end = Math.Min(start + p.Length, line.EndOffset);
        if (p.Length == 0)
            while (end < line.EndOffset && (char.IsLetterOrDigit(doc.GetCharAt(end)) || doc.GetCharAt(end) == '_')) end++;
        if (end == start) end = Math.Min(start + 1, line.EndOffset);
        if (end == start && start > line.Offset) start--;
        return new TextSegment { StartOffset = start, EndOffset = Math.Max(end, start + 1) };
    }

    private static void DrawWave(DrawingContext ctx, IPen pen, Point start, double right)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(start.X, start.Y - 1), false);
            bool up = true;
            for (double x = start.X + 2; x <= Math.Max(right, start.X + 4); x += 2, up = !up)
                c.LineTo(new Point(x, start.Y + (up ? -3 : -1)));
            c.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }
}
