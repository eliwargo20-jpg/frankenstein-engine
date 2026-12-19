using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Animation;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.Rendering2D;
using Tessera.Validation;
using Color = Avalonia.Media.Color;

namespace Tessera.Editor.Debugger;

/// <summary>
/// Bottom panel: Console (engine + game output), Problems (validation), Assets (browser, import, texture import
/// settings, animation clips) and Build Output.
/// </summary>
public sealed class BottomPanel : UserControl
{
    private const int MaxLines = 3000;
    private const int ThumbnailSize = 24;
    /// <summary>Images larger than this are listed without a thumbnail (decoding them would stall the list).</summary>
    private const long MaxThumbnailFileBytes = 32L * 1024 * 1024;

    private readonly TabControl _tabs = new();
    private readonly ListBox _console = new() { FontFamily = Tokens.Mono, FontSize = 12 };
    private readonly ListBox _problems = new() { FontSize = 12 };
    private readonly ListBox _assets = new() { FontSize = 12 };
    private readonly StackPanel _assetDetails = new() { Margin = new Thickness(10, 6), Spacing = 4 };
    private readonly TextBox _build = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = Tokens.Mono, FontSize = 12, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly TabItem _problemsTab;
    private readonly CheckBox _errorsOnly = new() { Content = "Errors only", FontSize = 12 };
    private readonly List<(string Text, LogLevel Level)> _lines = [];
    private readonly Dictionary<string, Bitmap?> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Image>> _thumbnailWaiters = new(StringComparer.OrdinalIgnoreCase);
    private EditorSession? _session;
    private bool _fillingAssets;

    private static readonly IBrush InfoBrush = Tokens.Text;
    private static readonly IBrush WarnBrush = Tokens.Warning;
    private static readonly IBrush ErrorBrush = Tokens.Error;
    private static readonly IBrush DebugBrush = Tokens.Muted;
    private static readonly IBrush ThumbBack = Tokens.Background;

    public BottomPanel()
    {
        var clear = new Button { Content = "Clear", FontSize = 12, Padding = new Thickness(8, 2) };
        clear.Click += (_, _) => { _lines.Clear(); _console.Items.Clear(); };
        _errorsOnly.IsCheckedChanged += (_, _) => RefreshConsole();
        var consoleBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 4), Children = { clear, _errorsOnly } };
        var consoleDock = new DockPanel();
        DockPanel.SetDock(consoleBar, Dock.Top);
        consoleDock.Children.Add(consoleBar);
        consoleDock.Children.Add(_console);

        var validate = new Button { Content = "Validate Project", FontSize = 12, Padding = new Thickness(8, 2) };
        validate.Click += (_, _) => ValidateRequested?.Invoke();
        var problemsDock = new DockPanel();
        var problemsBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4), Children = { validate } };
        DockPanel.SetDock(problemsBar, Dock.Top);
        problemsDock.Children.Add(problemsBar);
        problemsDock.Children.Add(_problems);

        var import = new Button { Content = "Import Asset…", FontSize = 12, Padding = new Thickness(8, 2) };
        import.Click += async (_, _) => await ImportAsync();
        var refresh = new Button { Content = "Refresh", FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(refresh, "Re-scan Assets/ and Animations/ on disk.");
        refresh.Click += (_, _) => RefreshAssets(rescan: true);
        var assetsBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 4), Children = { import, refresh } };
        _assets.SelectionChanged += (_, _) => { if (!_fillingAssets) ShowAssetDetails(); };
        var assetsSplit = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,340") };
        assetsSplit.Children.Add(_assets);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        assetsSplit.Children.Add(splitter);
        var detailsScroll = new ScrollViewer { Content = _assetDetails, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(detailsScroll, 2);
        assetsSplit.Children.Add(detailsScroll);
        var assetsDock = new DockPanel();
        DockPanel.SetDock(assetsBar, Dock.Top);
        assetsDock.Children.Add(assetsBar);
        assetsDock.Children.Add(assetsSplit);

        _problemsTab = new TabItem { Header = "Problems", Content = problemsDock };
        _tabs.Items.Add(new TabItem { Header = "Console", Content = consoleDock });
        _tabs.Items.Add(_problemsTab);
        _tabs.Items.Add(new TabItem { Header = "Assets", Content = assetsDock });
        _tabs.Items.Add(new TabItem { Header = "Build Output", Content = new ScrollViewer { Content = _build } });
        foreach (var t in _tabs.Items.OfType<TabItem>()) { t.FontSize = 12; t.MinHeight = 28; t.Padding = new Thickness(10, 0); }
        Content = _tabs;

        Log.Logged += e => Dispatcher.UIThread.Post(() => Append(e.ToString(), e.Level));
    }

    public event Action? ValidateRequested;
    /// <summary>Raised after assets were imported, rescanned or re-configured (the viewport reloads textures).</summary>
    public event Action? AssetsChanged;

    public void Attach(EditorSession? session)
    {
        _session = session;
        ClearThumbnails();
        RefreshAssets(rescan: false);
        _problems.Items.Clear();
    }

    /// <summary>Appends a line (any thread → posts to UI thread).</summary>
    public void AppendFromAnyThread(string text, bool error) =>
        Dispatcher.UIThread.Post(() => Append(text, error ? LogLevel.Error : text.Contains("[warning]") ? LogLevel.Warning : LogLevel.Info));

    private void Append(string text, LogLevel level)
    {
        _lines.Add((text, level));
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        if (_errorsOnly.IsChecked == true && level < LogLevel.Warning) return;
        _console.Items.Add(Line(text, level));
        while (_console.Items.Count > MaxLines) _console.Items.RemoveAt(0);
        _console.ScrollIntoView(_console.Items.Count - 1);
    }

    private void RefreshConsole()
    {
        _console.Items.Clear();
        foreach (var (t, l) in _lines)
            if (_errorsOnly.IsChecked != true || l >= LogLevel.Warning) _console.Items.Add(Line(t, l));
    }

    private static TextBlock Line(string text, LogLevel level) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = level switch { LogLevel.Error => ErrorBrush, LogLevel.Warning => WarnBrush, LogLevel.Debug => DebugBrush, _ => InfoBrush },
    };

    public void ShowConsole() => _tabs.SelectedIndex = 0;
    public void ShowAssets() => _tabs.SelectedIndex = 2;

    /// <summary>Shows validation results in the Problems tab.</summary>
    public void ShowProblems(IReadOnlyList<ValidationIssue> issues, bool focus)
    {
        _problems.Items.Clear();
        foreach (var i in issues.OrderByDescending(i => i.Severity))
        {
            var brush = i.Severity == IssueSeverity.Error ? ErrorBrush : i.Severity == IssueSeverity.Warning ? WarnBrush : InfoBrush;
            var where = string.Join(" ", new[] { i.File, i.JsonPath }.Where(x => !string.IsNullOrEmpty(x)));
            var panel = new StackPanel { Margin = new Thickness(2, 2) };
            panel.Children.Add(new TextBlock { Text = $"{i.Severity.ToString().ToUpperInvariant()} {i.Code}  {i.Message}", Foreground = brush, TextWrapping = TextWrapping.Wrap });
            if (where.Length > 0 || i.Hint is not null)
                panel.Children.Add(new TextBlock { Text = $"{where}{(i.Hint is null ? "" : "  →  " + i.Hint)}", Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            _problems.Items.Add(panel);
        }
        if (issues.Count == 0) _problems.Items.Add(new TextBlock { Text = "No problems found.", Classes = { "muted" } });
        var errors = issues.Count(i => i.Severity == IssueSeverity.Error);
        _problemsTab.Header = errors > 0 ? $"Problems ({errors})" : "Problems";
        if (focus) _tabs.SelectedItem = _problemsTab;
    }

    public void SetBuildOutput(string text, bool focus)
    {
        _build.Text = text;
        if (focus) _tabs.SelectedIndex = 3;
    }

    // ------------------------------------------------------------------------------------------------- assets list

    /// <summary>Rebuilds the asset list (textures and other files with a .meta, then animation clips).</summary>
    public void RefreshAssets(bool rescan)
    {
        // Remember the selection by id so a refresh does not lose it.
        var selectedId = (_assets.SelectedItem as Control)?.Tag switch
        {
            AssetEntry e => "asset:" + e.Id,
            AnimationClip c => "clip:" + c.Id,
            _ => null,
        };
        _fillingAssets = true;
        try
        {
            _assets.Items.Clear();
            if (_session is null) return;
            if (rescan)
            {
                var issues = new IssueList();
                _session.Project.Assets.Refresh(issues, createMissingMeta: true);
                foreach (var i in issues.Items) Log.Warn("assets", i.ToString());
                ClearThumbnails();
                AssetsChanged?.Invoke();
            }

            var files = _session.Project.Assets.Assets.Where(a => a.Type != AssetType.AnimationClip).OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var a in files)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Tag = a };
                row.Children.Add(MakeThumbnail(a));
                row.Children.Add(new TextBlock { Text = a.Type.ToString(), Width = 60, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = a.RelativePath, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = a.Id, Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                ToolTip.SetTip(row, $"Asset id {a.Id}: reference this id from components (e.g. SpriteRenderer.sprite). Select a texture to edit its import settings.");
                _assets.Items.Add(row);
            }
            if (files.Count == 0)
                _assets.Items.Add(new TextBlock { Text = "No assets yet. Import images to use them as sprites.", Classes = { "muted" } });

            // Animation clips live in Animations/*.anim.json (no .meta); list them from the same loader the runtime uses.
            var clipIssues = new IssueList();
            var clips = AnimationLibrary.Load(_session.Project.RootPath, clipIssues).All.OrderBy(c => c.RelativePath ?? c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (rescan) foreach (var i in clipIssues.Items.Where(i => i.Severity == IssueSeverity.Error)) Log.Warn("assets", i.ToString());
            _assets.Items.Add(new TextBlock
            {
                Text = clips.Count == 0 ? "ANIMATION CLIPS: none (add Animations/<name>.anim.json; see docs/ai/ANIMATION.md)" : $"ANIMATION CLIPS ({clips.Count})",
                Classes = { "muted" }, FontSize = 11, Margin = new Thickness(0, 6, 0, 0), IsHitTestVisible = false,
            });
            foreach (var c in clips)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Tag = c };
                row.Children.Add(new Border { Width = ThumbnailSize, Height = ThumbnailSize, Background = ThumbBack, Child = new TextBlock { Text = "▶", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } } });
                row.Children.Add(new TextBlock { Text = "Clip", Width = 60, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = c.RelativePath ?? c.Name, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = $"{c.Name}  ·  {c.FrameCount} frames  ·  {Num(c.Fps)} fps{(c.Loop ? "  ·  loops" : "")}", Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = c.Id, Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                ToolTip.SetTip(row, $"Animation clip id {c.Id}: reference it from SpriteAnimator.clip or a controller's clip properties.");
                _assets.Items.Add(row);
            }

            if (selectedId is not null)
                _assets.SelectedItem = _assets.Items.OfType<Control>().FirstOrDefault(r => r.Tag switch
                {
                    AssetEntry e => "asset:" + e.Id == selectedId,
                    AnimationClip c => "clip:" + c.Id == selectedId,
                    _ => false,
                });
        }
        finally
        {
            _fillingAssets = false;
            ShowAssetDetails();
        }
    }

    // ------------------------------------------------------------------------------------------------- thumbnails

    private Control MakeThumbnail(AssetEntry asset)
    {
        var image = new Image { Width = ThumbnailSize, Height = ThumbnailSize, Stretch = Stretch.Uniform };
        if (asset.Meta.Filter == TextureFilter.Point) RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        var frame = new Border { Width = ThumbnailSize, Height = ThumbnailSize, Background = ThumbBack, Child = image };
        if (asset.Type != AssetType.Texture) return frame;

        string key;
        try
        {
            var info = new FileInfo(asset.FullPath);
            if (!info.Exists || info.Length > MaxThumbnailFileBytes) return frame;
            key = $"{asset.FullPath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return frame; }

        if (_thumbnails.TryGetValue(key, out var cached)) { image.Source = cached; return frame; }
        if (_thumbnailWaiters.TryGetValue(key, out var waiting)) { waiting.Add(image); return frame; }
        _thumbnailWaiters[key] = [image];
        var path = asset.FullPath;
        // Decode off the UI thread, scaled down while decoding so a big image costs little memory.
        Task.Run(() =>
        {
            Bitmap? bitmap = null;
            try
            {
                using var stream = File.OpenRead(path);
                bitmap = Bitmap.DecodeToWidth(stream, ThumbnailSize * 2, BitmapInterpolationMode.LowQuality);
            }
            catch (Exception) { /* unreadable or not an image Avalonia can decode: keep the empty frame */ }
            Dispatcher.UIThread.Post(() =>
            {
                if (!_thumbnailWaiters.Remove(key, out var images)) { bitmap?.Dispose(); return; } // cache was cleared meanwhile
                _thumbnails[key] = bitmap;
                foreach (var i in images) i.Source = bitmap;
            });
        });
        return frame;
    }

    private void ClearThumbnails()
    {
        // Rows still showing these bitmaps are rebuilt by the caller; dispose once they have left the visual tree.
        var old = _thumbnails.Values.Where(b => b is not null).ToList();
        _thumbnails.Clear();
        _thumbnailWaiters.Clear();
        if (old.Count > 0) Dispatcher.UIThread.Post(() => { foreach (var b in old) b!.Dispose(); }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------------------------------------- details

    private void ShowAssetDetails()
    {
        _assetDetails.Children.Clear();
        switch ((_assets.SelectedItem as Control)?.Tag)
        {
            case AssetEntry { Type: AssetType.Texture } texture when _session is not null:
                BuildTextureSettings(texture, _session);
                break;
            case AssetEntry { Type: AssetType.ParticleEffect } effect:
                AddDetailTitle(effect.RelativePath, effect.Id);
                AddDetailLine("A particle effect. Open the Effects workspace to change it.", muted: true);
                break;
            case AssetEntry other:
                AddDetailTitle(other.RelativePath, other.Id);
                AddDetailLine($"Type: {other.Type}");
                AddDetailLine("This asset type has no import settings yet.", muted: true);
                break;
            case AnimationClip clip:
                AddDetailTitle(clip.RelativePath ?? clip.Name, clip.Id);
                AddDetailLine($"Name: {clip.Name}");
                var sheet = _session?.Project.Assets.Get(clip.Texture);
                AddDetailLine($"Texture: {(clip.Texture is null ? "(none: uses the SpriteRenderer's sprite)" : sheet?.RelativePath ?? $"missing asset '{clip.Texture}'")}");
                AddDetailLine($"Frames ({clip.FrameCount}): {string.Join(", ", clip.Frames.Take(64))}{(clip.FrameCount > 64 ? ", …" : "")}");
                AddDetailLine($"{Num(clip.Fps)} fps  ·  {Num((float)clip.Duration)} s  ·  {(clip.Loop ? "loops" : "plays once")}{(clip.Durations is null ? "" : "  ·  per-frame durations")}");
                AddDetailLine("Clips are edited as JSON for now (the Animation workspace is planned).", muted: true);
                break;
            default:
                AddDetailLine("Select a texture to edit its import settings (filter, pixels per unit, sprite-sheet slicing).", muted: true);
                break;
        }
    }

    private void AddDetailTitle(string title, string id)
    {
        _assetDetails.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        _assetDetails.Children.Add(new SelectableTextBlock { Text = "id: " + id, FontSize = 11, Foreground = DebugBrush });
    }

    private void AddDetailLine(string text, bool muted = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        if (muted) block.Classes.Add("muted");
        _assetDetails.Children.Add(block);
    }

    /// <summary>Editable import settings of a texture. "Apply" writes the .meta atomically and reloads textures.</summary>
    private void BuildTextureSettings(AssetEntry asset, EditorSession session)
    {
        var meta = asset.Meta;
        AddDetailTitle(asset.RelativePath, asset.Id);
        var hasSize = ImageInfo.TryGetSize(asset.FullPath, out var imageW, out var imageH);

        var filter = new ComboBox { ItemsSource = Enum.GetNames<TextureFilter>(), SelectedItem = meta.Filter.ToString(), HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        ToolTip.SetTip(filter, "Linear smooths the image when scaled; Point keeps hard pixels (pixel art).");
        var ppu = Field(Num(meta.PixelsPerUnit), "How many pixels make one world unit.");
        var sliceW = Field(meta.SliceWidth.ToString(CultureInfo.InvariantCulture), "Sprite-sheet cell width in pixels. 0 with height 0 = not a sprite sheet.");
        var sliceH = Field(meta.SliceHeight.ToString(CultureInfo.InvariantCulture), "Sprite-sheet cell height in pixels. 0 with width 0 = not a sprite sheet.");
        var margin = Field(meta.SliceMargin.ToString(CultureInfo.InvariantCulture), "Pixels around the whole sheet before the first cell.");
        var spacing = Field(meta.SliceSpacing.ToString(CultureInfo.InvariantCulture), "Pixels between cells.");
        var frames = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = ErrorBrush, IsVisible = false };
        var apply = new Button { Content = "Apply", Classes = { "accent" }, FontSize = 12, Padding = new Thickness(12, 3) };
        var revert = new Button { Content = "Revert", FontSize = 12, Padding = new Thickness(12, 3) };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
        void Row(string label, Control editor)
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } };
            Grid.SetRow(l, r);
            Grid.SetRow(editor, r);
            Grid.SetColumn(editor, 1);
            editor.Margin = new Thickness(0, 2);
            grid.Children.Add(l);
            grid.Children.Add(editor);
        }
        Row("Filter", filter);
        Row("Pixels per unit", ppu);
        Row("Slice width", sliceW);
        Row("Slice height", sliceH);
        Row("Slice margin", margin);
        Row("Slice spacing", spacing);
        _assetDetails.Children.Add(grid);
        _assetDetails.Children.Add(frames);
        _assetDetails.Children.Add(error);
        _assetDetails.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { apply, revert } });

        // Reads the fields into a candidate meta; returns null (and a message) when a value is invalid.
        AssetMeta? Read(out string? problem)
        {
            problem = null;
            if (!float.TryParse(ppu.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) || !(p > 0) || !float.IsFinite(p))
            { problem = "Pixels per unit must be a positive number, e.g. 16 or 100."; return null; }
            bool Int(TextBox box, string name, out int value, ref string? msg)
            {
                if (int.TryParse((box.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 16384) return true;
                msg = $"{name} must be a whole number from 0 to 16384.";
                return false;
            }
            if (!Int(sliceW, "Slice width", out var w, ref problem) || !Int(sliceH, "Slice height", out var h, ref problem)
                || !Int(margin, "Slice margin", out var m, ref problem) || !Int(spacing, "Slice spacing", out var s, ref problem)) return null;
            if ((w == 0) != (h == 0)) { problem = "Set both slice width and slice height (cell size in pixels), or set both to 0 for a single image."; return null; }
            if (w == 0 && (m != 0 || s != 0)) { problem = "Margin and spacing only apply to a sliced texture: set the slice width and height first, or set them to 0."; return null; }
            return new AssetMeta
            {
                Id = meta.Id, Type = meta.Type, PixelsPerUnit = p,
                Filter = Enum.TryParse<TextureFilter>(filter.SelectedItem as string, out var f) ? f : meta.Filter,
                SliceWidth = w, SliceHeight = h, SliceMargin = m, SliceSpacing = s,
            };
        }

        void Preview()
        {
            var candidate = Read(out var problem);
            error.Text = problem;
            error.IsVisible = problem is not null;
            apply.IsEnabled = candidate is not null;
            if (candidate is null) { frames.Text = ""; return; }
            var size = hasSize ? $"{imageW} x {imageH} px" : "image size unknown (the file could not be read)";
            if (!candidate.IsSpriteSheet) frames.Text = $"{size}  ·  not sliced: 1 frame (the whole image)";
            else if (!hasSize) frames.Text = size;
            else
            {
                var (cols, rows) = SpriteSheet.GridSize(candidate, imageW, imageH);
                frames.Text = $"{size}  ·  {cols * rows} frames ({cols} columns x {rows} rows)";
                if (cols * rows == 0) { error.Text = "These slice settings give 0 frames: the cell (plus margin) is larger than the image."; error.IsVisible = true; }
            }
            var changed = candidate.Serialize() != meta.Serialize();
            apply.Content = changed ? "Apply *" : "Apply";
        }

        void Apply()
        {
            var candidate = Read(out _);
            if (candidate is null) { Preview(); return; }
            var metaPath = asset.FullPath + EngineInfo.MetaExtension;
            try
            {
                // Atomic write with a backup of the previous .meta. WriteAllText returns false when the file already holds
                // exactly this content; the in-memory meta is still synced below (the file may have been edited outside).
                SafeFile.WriteAllText(metaPath, candidate.Serialize(), session.Project.BackupPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error.Text = $"Could not save {asset.RelativePath}{EngineInfo.MetaExtension}: {ex.Message}";
                error.IsVisible = true;
                Log.Error("assets", error.Text);
                return;
            }
            meta.Filter = candidate.Filter;
            meta.PixelsPerUnit = candidate.PixelsPerUnit;
            meta.SliceWidth = candidate.SliceWidth;
            meta.SliceHeight = candidate.SliceHeight;
            meta.SliceMargin = candidate.SliceMargin;
            meta.SliceSpacing = candidate.SliceSpacing;
            Log.Info("assets", $"Saved import settings of {asset.RelativePath} ({frames.Text}).");
            Preview();
            AssetsChanged?.Invoke();
        }

        filter.SelectionChanged += (_, _) => Preview();
        foreach (var box in new[] { ppu, sliceW, sliceH, margin, spacing })
        {
            box.TextChanged += (_, _) => Preview();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        }
        apply.Click += (_, _) => Apply();
        revert.Click += (_, _) => ShowAssetDetails();
        Preview();
    }

    private static TextBox Field(string text, string tip)
    {
        var box = new TextBox { Text = text, Classes = { "field" } };
        ToolTip.SetTip(box, tip);
        return box;
    }

    private static string Num(float value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------------- import

    /// <summary>Shows a file picker and imports the chosen files into Assets/.</summary>
    public async Task ImportAsync()
    {
        _tabs.SelectedIndex = 2;
        if (_session is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import assets",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Supported assets") { Patterns = AssetDatabase.Importers.SelectMany(i => i.Extensions).Select(e => "*" + e).ToList() }, FilePickerFileTypes.All],
        });
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is not { } path) continue;
            try
            {
                var entry = _session.Project.Assets.Import(path);
                Log.Info("assets", $"Imported {entry.RelativePath} ({entry.Type}, id {entry.Id})");
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Error("assets", $"Import failed for {path}: {ex.Message}");
            }
        }
        RefreshAssets(rescan: false);
        AssetsChanged?.Invoke();
    }
}
