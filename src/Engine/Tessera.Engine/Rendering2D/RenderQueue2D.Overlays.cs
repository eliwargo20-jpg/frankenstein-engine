using System.Numerics;
using Tessera.Core;

namespace Tessera.Rendering2D;

// Boxes the block system puts on the screen: variables shown while the game runs, and the "ask" box.
public sealed partial class RenderQueue2D
{
    private const int OverlayLayer = int.MaxValue;
    private const float MonitorText = 0.32f, MonitorPad = 0.12f, MonitorGap = 0.08f, ScreenEdge = 0.15f;
    private static readonly Color BoxColor = Color.FromBytes(0x12, 0x12, 0x12, 0xE0), InsetColor = Color.FromBytes(0x30, 0x30, 0x30),
        LabelColor = Color.FromBytes(0xC8, 0xC8, 0xC8), PaperColor = Color.FromBytes(0xF5, 0xF5, 0xF5), InkColor = Color.FromBytes(0x12, 0x12, 0x12),
        HintColor = Color.FromBytes(0x70, 0x70, 0x70);

    private float _monitorX = ScreenEdge, _monitorY = ScreenEdge, _monitorWidth;
    private bool _overlaysDone;

    private void ResetOverlays()
    {
        (_monitorX, _monitorY, _monitorWidth) = (ScreenEdge, ScreenEdge, 0);
        _overlaysDone = false;
    }

    /// <summary>True the first time it is called for a frame: things that belong to the whole game are added once, not by every script.</summary>
    internal bool BeginOverlays() => !_overlaysDone && (_overlaysDone = true);

    internal static string OneLine(string text, int max)
    {
        text = text.ReplaceLineEndings(" ");
        if (text.Length <= max) return text;
        return text[..(max - 1 - (char.IsHighSurrogate(text[max - 2]) ? 1 : 0))] + "…";
    }

    /// <summary>Adds a box "label  value" below the previous one, from the top-left corner of the screen.</summary>
    internal void AddMonitor(string label, string value)
    {
        var name = TextLayout.Create(OneLine(label, 40), MonitorText);
        var text = TextLayout.Create(value, MonitorText);
        var inset = new Vector2(Math.Max(text.Size.X, 0.25f) + 2 * MonitorPad, name.Size.Y + 0.06f);
        var size = new Vector2(name.Size.X + inset.X + 3 * MonitorPad, inset.Y + 0.14f);
        if (PlaceMonitor(size) is not { } at) return;
        float middle = -size.Y / 2;
        AddPanel(at, new Vector2(0, -size.Y), size, 0.1f, BoxColor, OverlayLayer, 0, null, screen: true);
        AddPanel(at, new Vector2(size.X - inset.X - 0.07f, middle - inset.Y / 2), inset, 0.08f, InsetColor, OverlayLayer, 1, null, screen: true);
        AddText(name, Move(at, MonitorPad, middle), new Vector2(0, 0.5f), LabelColor, OverlayLayer, 2, null, screen: true);
        AddText(text, Move(at, size.X - 0.07f - inset.X / 2, middle), new Vector2(0.5f, 0.5f), Color.White, OverlayLayer, 2, null, screen: true);
    }

    /// <summary>Adds a box with a title and lines (a list or dictionary). <paramref name="count"/> is how many there are in total.</summary>
    internal void AddMonitor(string label, IEnumerable<string> lines, int count, int max)
    {
        var rows = lines.ToList();
        if (count == 0) rows.Add("(empty)");
        else if (count > max) rows.Add($"… and {count - max} more");
        var name = TextLayout.Create($"{OneLine(label, 40)}  ({count})", MonitorText);
        var text = TextLayout.Create(string.Join('\n', rows), MonitorText);
        var size = new Vector2(Math.Max(name.Size.X, text.Size.X + 2 * MonitorPad) + 2 * MonitorPad, name.Size.Y + text.Size.Y + 4 * MonitorPad);
        if (PlaceMonitor(size) is not { } at) return;
        AddPanel(at, new Vector2(0, -size.Y), size, 0.1f, BoxColor, OverlayLayer, 0, null, screen: true);
        AddPanel(at, new Vector2(0.07f, 0.07f - size.Y), new Vector2(size.X - 0.14f, text.Size.Y + 2 * MonitorPad), 0.08f, InsetColor, OverlayLayer, 1, null, screen: true);
        AddText(name, Move(at, MonitorPad, -MonitorPad), new Vector2(0, 1), LabelColor, OverlayLayer, 2, null, screen: true);
        AddText(text, Move(at, 0.07f + MonitorPad, 0.07f + MonitorPad - size.Y), Vector2.Zero, Color.White, OverlayLayer, 2, null, screen: true);
    }

    /// <summary>Darkens the whole screen, above everything else, while the game goes from one scene to another.</summary>
    internal void AddFade(float cover) =>
        AddQuad(ScreenPlacement(new Vector2(0.5f, 0.5f)), new Vector2(ScreenHeight * Aspect, ScreenHeight) * 1.02f, new Vector2(0.5f, 0.5f), null, -1,
            new Color(0, 0, 0, cover), OverlayLayer, int.MaxValue, null, screen: true);

    private static Matrix4x4 Move(Matrix4x4 at, float x, float y) => Matrix4x4.CreateTranslation(x, y, 0) * at;

    /// <summary>The top-left corner of the next box, starting another column when this one is full. Null = the screen is full.</summary>
    private Matrix4x4? PlaceMonitor(Vector2 size)
    {
        if (_monitorY > ScreenEdge && _monitorY + size.Y > ScreenHeight - ScreenEdge)
            (_monitorX, _monitorY, _monitorWidth) = (_monitorX + _monitorWidth + MonitorGap, ScreenEdge, 0);
        if (_monitorX >= ScreenHeight * Aspect) return null;
        var at = Move(ScreenPlacement(new Vector2(0, 1)), _monitorX, -_monitorY);
        _monitorY += size.Y + MonitorGap;
        _monitorWidth = Math.Max(_monitorWidth, size.X);
        return at;
    }

    /// <summary>Adds the question and the text box for its answer at the bottom of the screen.</summary>
    internal void AddAskBox(string question, string typed, bool cursor)
    {
        const float size = 0.42f, pad = 0.22f, box = 0.7f, hintRoom = 1.7f;
        float width = Math.Min(12, Math.Max(2, ScreenHeight * Aspect - 0.6f)), inner = width - 2 * pad;
        var title = TextLayout.Create(question.Length > 300 ? question[..300] + "…" : question, size, inner);
        var line = TextLayout.Create(typed, size);
        // The end of a long answer stays visible: that is where the player types.
        for (int skip = 1; line.Size.X > inner - 2 * pad - hintRoom && skip < typed.Length; skip++)
            line = TextLayout.Create("…" + typed[skip..], size);
        float titleHeight = question.Length == 0 ? 0 : title.Size.Y + pad;
        var at = Move(ScreenPlacement(new Vector2(0.5f, 0)), -width / 2, 0.3f);
        AddPanel(at, Vector2.Zero, new Vector2(width, box + 2 * pad + titleHeight), 0.18f, BoxColor, OverlayLayer, 3, null, screen: true);
        if (question.Length > 0) AddText(title, Move(at, pad, 2 * pad + box), Vector2.Zero, Color.White, OverlayLayer, 5, null, screen: true);
        AddPanel(at, new Vector2(pad, pad), new Vector2(inner, box), 0.12f, PaperColor, OverlayLayer, 4, null, screen: true);
        AddText(line, Move(at, 2 * pad, pad + box / 2), new Vector2(0, 0.5f), InkColor, OverlayLayer, 5, null, screen: true);
        if (cursor) AddPanel(at, new Vector2(2 * pad + line.Size.X + 0.04f, pad + 0.13f), new Vector2(0.04f, box - 0.26f), 0.01f, InkColor, OverlayLayer, 5, null, screen: true);
        AddText(TextLayout.Create("press Enter", 0.26f), Move(at, width - 2 * pad, pad + box / 2), new Vector2(1, 0.5f), HintColor, OverlayLayer, 5, null, screen: true);
    }
}
