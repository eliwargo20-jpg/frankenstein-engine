using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Editor.Inspector;
using Tessera.Rendering2D;

namespace Tessera.Editor.Animations;

/// <summary>The right panel of the Animation workspace: the selected frames, the speed of the clip, and how its picture is cut.</summary>
public sealed class AnimationSettingsView : UserControl
{
    private readonly AnimationStore _store;
    private readonly TextBox _fps, _seconds, _events, _columns, _rows, _width, _height, _margin, _spacing;
    private readonly CheckBox _loop = new() { Content = "Repeat", FontSize = 12 };
    private readonly ComboBox _picture = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _length = Note(), _frameTitle = Heading(""), _cutInfo = Note(), _framesNote = Note();
    private readonly Button _even = new() { Content = "Same Time for All", FontSize = 12, Padding = new Thickness(8, 4) };
    private readonly Button _cut = new() { Content = "Cut Picture", FontSize = 12, Padding = new Thickness(8, 4), Classes = { "accent" } };
    private readonly StackPanel _frame, _all, _cutting;
    private string? _id;
    private IReadOnlyCollection<int> _selection = [];
    private Bitmap? _bitmap;
    private bool _updating;
    private string? _cutShown; // the picture and cut that the fields were filled from

    /// <summary>Asks before a picture is cut in another way that other things use. The text names them.</summary>
    public Func<string, Task<bool>>? AskCut { get; set; }
    /// <summary>What else uses a picture, in words, such as "animation 'Run'".</summary>
    public Func<AssetEntry, IReadOnlyList<string>>? UsersOf { get; set; }
    /// <summary>A picture was cut; everything that shows it must load it again.</summary>
    public event Action? PictureCut;
    /// <summary>The numbers for cutting changed; the picture should show the new lines.</summary>
    public event Action? CutEdited;

    public AnimationSettingsView(AnimationStore store)
    {
        _store = store;
        _fps = Field("Frames per second", "How fast it plays. 8 to 12 is common for pixel art, 24 for drawings.");
        _seconds = Field("Seconds of the selected frames", "How long the selected frames are shown. You can also drag the right edge of a frame on the timeline.");
        _events = Field("Events of the selected frames", "A name for this moment, such as step or hit. Blocks can wait for it with \"when animation reaches\". Put commas between several names.");
        _events.Width = double.NaN;
        _columns = Field("Columns", "How many frames are next to each other");
        _rows = Field("Rows", "How many rows of frames there are");
        _width = Field("Frame width", "Width of one frame in pixels");
        _height = Field("Frame height", "Height of one frame in pixels");
        _margin = Field("Margin", "Empty pixels around all frames");
        _spacing = Field("Spacing", "Empty pixels between the frames");
        AutomationProperties.SetName(_picture, "Picture");
        ToolTip.SetTip(_picture, "The picture with all frames of the animation");
        ToolTip.SetTip(_loop, "Starts again after the last frame. Without this, the last frame stays.");
        ToolTip.SetTip(_even, "Shows every frame for the same time again");
        ToolTip.SetTip(_cut, "Cuts the picture along the lines you see. The picture file itself is not changed.");

        InspectorPanel.Commit(_fps, t => { if (Parse(t, out var f) && f > 0) Edit("Speed", c => ClipSteps.SetFps(c, f)); Fill(); });
        InspectorPanel.Commit(_seconds, t => { if (Parse(t, out var f) && f > 0) Edit("Frame time", c => ClipSteps.SetSeconds(c, _selection, f)); Fill(); });
        InspectorPanel.Commit(_events, t => { Edit("Frame events", c => ClipSteps.SetEvents(c, _selection, t)); Fill(); });
        _loop.IsCheckedChanged += (_, _) => { if (!_updating) Edit("Repeat", c => c.Loop = _loop.IsChecked == true); };
        _even.Click += (_, _) => Edit("Same time for all frames", ClipSteps.EvenTimes);
        _picture.SelectionChanged += (_, _) =>
        {
            if (!_updating && _picture.SelectedItem is ComboBoxItem { Tag: string id }) Edit("Change picture", c => c.Texture = id);
        };
        foreach (var box in new[] { _columns, _rows }) OnText(box, CountsEdited);
        foreach (var box in new[] { _width, _height, _margin, _spacing }) OnText(box, SizesEdited);
        _cut.Click += async (_, _) => await CutAsync();

        _frame = new StackPanel { Spacing = 4, Children = { _frameTitle, Row("Seconds", _seconds), Row("Events", _events) } };
        _all = new StackPanel { Spacing = 4, Children = { Heading("Whole animation"), Row("Frames per second", _fps), _loop, _length, _even } };
        var exact = new Expander
        {
            Header = new TextBlock { Text = "Exact sizes", FontSize = 12 }, HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 4, Children = { Row("Frame width", _width), Row("Frame height", _height), Row("Margin", _margin), Row("Spacing", _spacing) } },
        };
        _cutting = new StackPanel { Spacing = 4, Children = { Row("Columns", _columns), Row("Rows", _rows), exact, _cutInfo, _cut } };
        Content = new StackPanel
        {
            Margin = new Thickness(12, 0, 12, 12), Spacing = 4,
            Children = { _framesNote, _frame, _all, Heading("Picture"), _picture, _cutting },
        };
        Show(null, [], null);

        // Not TextChanged: that comes later, when _updating is over.
        static void OnText(TextBox box, Action edited) => box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) edited(); };
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 10, 0, 2) };
    private static TextBlock Note() => new() { FontSize = 11, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
    private static bool Parse(string text, out float f) => float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f) && float.IsFinite(f);
    private static string Num(double v) => Math.Round(v, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static TextBox Field(string name, string tip)
    {
        var t = new TextBox { Classes = { "field" }, Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(t, name);
        ToolTip.SetTip(t, tip);
        return t;
    }

    private static Control Row(string label, Control editor)
    {
        var text = new TextBlock { Text = label, FontSize = 12, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(editor, 1);
        if (editor is TextBox { Width: double.NaN }) editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        return new Grid { ColumnDefinitions = new ColumnDefinitions("125,*"), Children = { text, editor } };
    }

    private void Edit(string description, Action<AnimationClip> edit)
    {
        if (_id is not null) _store.Edit(_id, description, edit);
    }

    // ------------------------------------------------------------------------------------------------ showing

    public void Show(string? id, IReadOnlyCollection<int> selection, Bitmap? bitmap)
    {
        (_id, _selection, _bitmap) = (id, selection, bitmap);
        Fill();
    }

    private void Fill()
    {
        var clip = _store.Get(_id);
        IsVisible = clip is not null;
        if (clip is null) return;
        _updating = true;
        try
        {
            var chosen = _selection.Where(i => i < clip.FrameCount).ToList();
            _frame.IsVisible = chosen.Count > 0;
            _framesNote.IsVisible = chosen.Count == 0;
            _framesNote.Text = "Click a frame on the timeline to change its time and events.";
            if (chosen.Count > 0)
            {
                _frameTitle.Text = chosen.Count == 1 ? $"Frame {chosen[0] + 1}" : $"{chosen.Count} frames";
                var seconds = chosen.Select(clip.GetStepDuration).Distinct().ToList();
                _seconds.Text = seconds.Count == 1 ? Num(seconds[0]) : "";
                _seconds.Watermark = seconds.Count == 1 ? "" : "different";
                var events = chosen.Select(i => string.Join(", ", clip.Events.Where(e => e.Frame == i).Select(e => e.Name))).Distinct().ToList();
                _events.Text = events.Count == 1 ? events[0] : "";
                _events.Watermark = events.Count == 1 ? "such as step" : "different";
            }
            _fps.Text = Num(clip.Fps);
            _loop.IsChecked = clip.Loop;
            _length.Text = $"{clip.FrameCount} frame{(clip.FrameCount == 1 ? "" : "s")}, {Math.Round(clip.Duration, 2).ToString("0.##", CultureInfo.InvariantCulture)} seconds long{(clip.Durations is null ? "" : ". Some frames have their own time.")}";
            _even.IsVisible = clip.Durations is not null;
            FillPictures(clip);
        }
        finally { _updating = false; }
    }

    private void FillPictures(AnimationClip clip)
    {
        var pictures = _store.Pictures;
        if (!_picture.Items.OfType<ComboBoxItem>().Select(i => (string)i.Tag!).SequenceEqual(pictures.Select(p => p.Id)))
        {
            _picture.Items.Clear();
            foreach (var p in pictures) _picture.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(p.FileName), Tag = p.Id });
        }
        _picture.SelectedItem = _picture.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag! == clip.Texture);
        _cutting.IsVisible = _bitmap is not null;
        if (_store.Picture(clip.Texture) is not { } picture || _bitmap is null) { _cutShown = null; return; }
        var m = picture.Meta;
        var key = $"{picture.Id}|{_bitmap.PixelSize}|{m.SliceWidth}|{m.SliceHeight}|{m.SliceMargin}|{m.SliceSpacing}";
        if (key == _cutShown) { ShowCutInfo(); return; } // numbers that are being typed stay
        _cutShown = key;
        int w = _bitmap.PixelSize.Width, h = _bitmap.PixelSize.Height;
        if (m.IsSpriteSheet) FillSizes(m.SliceWidth, m.SliceHeight, m.SliceMargin, m.SliceSpacing);
        // A first guess for a picture that is not cut: a strip of squares, or one frame.
        else if (w > h && w % h == 0) FillSizes(h, h, 0, 0);
        else if (h > w && h % w == 0) FillSizes(w, w, 0, 0);
        else FillSizes(w, h, 0, 0);
        var (columns, rows) = Candidate is { } c ? SpriteSheet.GridSize(c, w, h) : (0, 0);
        (_columns.Text, _rows.Text) = (Num(columns), Num(rows));
        ShowCutInfo();
        void FillSizes(int width, int height, int margin, int spacing) => (_width.Text, _height.Text, _margin.Text, _spacing.Text) = (Num(width), Num(height), Num(margin), Num(spacing));
    }

    // ------------------------------------------------------------------------------------------------ cutting

    private static bool Whole(TextBox box, int min, out int value) =>
        int.TryParse((box.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= 16384;

    /// <summary>How the numbers in the fields would cut the picture. Null when a number is wrong.</summary>
    public AssetMeta? Candidate => _store.Picture(_store.Get(_id)?.Texture) is { } p && Whole(_width, 1, out var w) && Whole(_height, 1, out var h) && Whole(_margin, 0, out var m) && Whole(_spacing, 0, out var s)
        ? new AssetMeta { Id = p.Id, Type = p.Type, Filter = p.Meta.Filter, PixelsPerUnit = p.Meta.PixelsPerUnit, SliceWidth = w, SliceHeight = h, SliceMargin = m, SliceSpacing = s }
        : null;

    /// <summary>The numbers in the fields are not those the picture is cut by.</summary>
    public bool CutChanged => _store.Picture(_store.Get(_id)?.Texture) is { } p && Candidate is { } c &&
        (c.SliceWidth, c.SliceHeight, c.SliceMargin, c.SliceSpacing) != (p.Meta.SliceWidth, p.Meta.SliceHeight, p.Meta.SliceMargin, p.Meta.SliceSpacing);

    private void CountsEdited()
    {
        if (_updating || _bitmap is null || !Whole(_columns, 1, out var columns) || !Whole(_rows, 1, out var rows)) return;
        Whole(_margin, 0, out var m);
        Whole(_spacing, 0, out var s);
        _updating = true;
        _width.Text = Num(Math.Max(1, (_bitmap.PixelSize.Width - 2 * m - (columns - 1) * s) / columns));
        _height.Text = Num(Math.Max(1, (_bitmap.PixelSize.Height - 2 * m - (rows - 1) * s) / rows));
        _updating = false;
        ShowCutInfo();
        CutEdited?.Invoke();
    }

    private void SizesEdited()
    {
        if (_updating || _bitmap is null) return;
        if (Candidate is { } c)
        {
            var (columns, rows) = SpriteSheet.GridSize(c, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height);
            _updating = true;
            (_columns.Text, _rows.Text) = (Num(columns), Num(rows));
            _updating = false;
        }
        ShowCutInfo();
        CutEdited?.Invoke();
    }

    private void ShowCutInfo()
    {
        if (_bitmap is null) return;
        int w = _bitmap.PixelSize.Width, h = _bitmap.PixelSize.Height, count = Candidate is { } c ? SpriteSheet.FrameCount(c, w, h) : 0;
        bool isCut = _store.Picture(_store.Get(_id)?.Texture)?.Meta.IsSpriteSheet == true;
        _cut.IsVisible = CutChanged && count > 0;
        _cutInfo.Text = Candidate is null ? "Use whole numbers from 1."
            : count == 0 ? $"Frames of this size don't fit into the picture ({w} x {h} pixels)."
            : CutChanged ? $"{(isCut ? "" : "This picture is not cut into frames yet. ")}These lines make {count} frame{(count == 1 ? "" : "s")} of {_width.Text} x {_height.Text} pixels. Press Cut Picture to use them."
            : $"{count} frame{(count == 1 ? "" : "s")} of {_width.Text} x {_height.Text} pixels.";
    }

    private async Task CutAsync()
    {
        if (_store.Picture(_store.Get(_id)?.Texture) is not { } picture || Candidate is not { } cut) return;
        var users = picture.Meta.IsSpriteSheet && UsersOf is not null ? UsersOf(picture) : [];
        if (users.Count > 0 && AskCut is not null &&
            !await AskCut($"This picture is also used by {string.Join(", ", users.Take(8))}{(users.Count > 8 ? " and others" : "")}. Cutting it in another way changes which frames they show.")) return;
        if (_store.Cut(picture, cut) is { } problem) { _cutInfo.Text = problem; return; }
        PictureCut?.Invoke();
    }
}
