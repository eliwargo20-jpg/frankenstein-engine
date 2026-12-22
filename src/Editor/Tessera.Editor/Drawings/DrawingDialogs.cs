using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Drawings;
using Tessera.Editor.MainWindow;
using Drawing = Tessera.Drawings.Drawing;

namespace Tessera.Editor.Drawings;

/// <summary>The questions the Draw page asks in small windows.</summary>
internal static class DrawingDialogs
{
    private static Window Make(string title) => new()
    {
        Title = title, Width = 400, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Tokens.Panel, ShowInTaskbar = false,
    };

    private static Control Buttons(Window w, string ok, Action accept)
    {
        var yes = new Button { Content = ok, Classes = { "accent" }, MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        var no = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        yes.Click += (_, _) => accept();
        no.Click += (_, _) => w.Close();
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { yes, no } };
    }

    private static DockPanel Row(string label, Control value)
    {
        var l = new TextBlock { Text = label, Classes = { "muted" }, Width = 130, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(l, Dock.Left);
        AutomationProperties.SetName(value, label);
        return new DockPanel { Children = { l, value } };
    }

    /// <summary>Asks for whole numbers. Returns null when it was cancelled.</summary>
    public static async Task<int[]?> Numbers(Window owner, string title, string text, string ok, params (string Label, int Value, int Min, int Max)[] fields)
    {
        var w = Make(title);
        int[]? result = null;
        var boxes = fields.Select(f => new TextBox { Text = f.Value.ToString(CultureInfo.InvariantCulture), Classes = { "field" } }).ToList();
        var error = new TextBlock { Foreground = Tokens.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 8, Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } } };
        for (int i = 0; i < fields.Length; i++) panel.Children.Add(Row(fields[i].Label, boxes[i]));
        panel.Children.Add(error);
        panel.Children.Add(Buttons(w, ok, () =>
        {
            var made = new int[fields.Length];
            for (int i = 0; i < fields.Length; i++)
                if (!int.TryParse((boxes[i].Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out made[i]) || made[i] < fields[i].Min || made[i] > fields[i].Max)
                {
                    error.Text = $"{fields[i].Label} must be a whole number from {fields[i].Min} to {fields[i].Max}.";
                    error.IsVisible = true;
                    return;
                }
            result = made;
            w.Close();
        }));
        w.Content = panel;
        w.Opened += (_, _) => { boxes[0].Focus(); boxes[0].SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>Asks how to export. Returns null when it was cancelled.</summary>
    public static async Task<ExportOptions?> Export(Window owner, Drawing d, Costume c, bool hasSelection)
    {
        var w = Make("Export");
        ExportOptions? result = null;
        var what = new List<(string Text, ExportWhat What)> { ($"This costume ({c.Name})", ExportWhat.ThisCostume) };
        if (hasSelection) what.Add(("Only what is selected", ExportWhat.Selection));
        if (d.Costumes.Count > 1) { what.Add(("All costumes in one picture (sprite sheet)", ExportWhat.OneSheet)); what.Add(("All costumes, each in a file of its own", ExportWhat.EachCostume)); }
        float[] scales = [0.5f, 1, 2, 4, 8];
        Rgba[] backs = [default, Rgba.White, Rgba.Black];
        ComboBox Choice(IEnumerable<string> items, int at) => new() { ItemsSource = items.ToList(), SelectedIndex = at, HorizontalAlignment = HorizontalAlignment.Stretch };
        var whatBox = Choice(what.Select(x => x.Text), 0);
        var format = Choice(["PNG (best for games)", "JPEG (photos, small files)", "WebP (small files)", "SVG (shapes, sharp in every size)"], 0);
        var scale = Choice(scales.Select(s => $"{(int)(d.Width * s)} x {(int)(d.Height * s)}  ({s * 100:0}%)"), 1);
        var back = Choice(["See-through", "White", "Black"], 0);
        var gap = Choice(["None", "1 pixel", "2 pixels", "4 pixels", "8 pixels"], 0);
        var quality = Choice(["Small file", "Good", "Best"], 1);
        var note = new TextBlock { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Control scaleRow = Row("Size", scale), backRow = Row("Background", back), gapRow = Row("Space between", gap), qualityRow = Row("Quality", quality);

        ExportOptions Options() => new(what[Math.Max(0, whatBox.SelectedIndex)].What, (ExportFormat)Math.Max(0, format.SelectedIndex), scales[Math.Max(0, scale.SelectedIndex)],
            backs[Math.Max(0, back.SelectedIndex)], new[] { 0, 1, 2, 4, 8 }[Math.Max(0, gap.SelectedIndex)], new[] { 60, 90, 100 }[Math.Max(0, quality.SelectedIndex)]);
        void Show()
        {
            var o = Options();
            bool svg = o.Format == ExportFormat.Svg;
            scaleRow.IsVisible = backRow.IsVisible = !svg;
            gapRow.IsVisible = o.What == ExportWhat.OneSheet && !svg;
            qualityRow.IsVisible = o.Format is ExportFormat.Jpeg or ExportFormat.Webp;
            note.Text = o.Format == ExportFormat.Jpeg && o.Background.A == 0 ? "JPEG files can't be see-through. The background will be white."
                : svg && c.Kind == CostumeKind.Bitmap && o.What != ExportWhat.EachCostume ? "This costume is made of pixels. Only costumes made of shapes can be SVG files." : "";
            note.IsVisible = note.Text.Length > 0;
        }
        foreach (var b in new[] { whatBox, format, back }) b.SelectionChanged += (_, _) => Show();
        Show();
        w.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 8,
            Children = { Row("What", whatBox), Row("Format", format), scaleRow, backRow, gapRow, qualityRow, note, Buttons(w, "Export…", () => { result = Options(); w.Close(); }) },
        };
        await w.ShowDialog(owner);
        return result;
    }
}
