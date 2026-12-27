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
using Tessera.Audio;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Editor.MainWindow;
using Tessera.Editor.Materials;
using Tessera.Editor.ProjectManager;
using Tessera.Editor.Sounds;
using Tessera.Prefabs;
using Tessera.Rendering2D;
using Tessera.Rendering3D;
using Tessera.Validation;

namespace Tessera.Editor.AssetBrowser;

/// <summary>
/// The project's assets: search and filter, thumbnails and a preview, texture import settings, prefabs (place or drag
/// into the scene), and file actions that keep references working (rename, duplicate, move to trash, show in folder)
/// with a list of where an asset is used.
/// </summary>
public sealed class AssetBrowserView : UserControl
{
    /// <summary>Drag-and-drop format of a prefab id dragged from this list (the Scene view accepts it).</summary>
    public const string PrefabDragFormat = "tessera/prefab";

    private const int ThumbnailSize = 24;
    private const int PreviewSize = 160;
    /// <summary>Images larger than this are listed without a thumbnail (decoding them would stall the list).</summary>
    private const long MaxThumbnailFileBytes = 32L * 1024 * 1024;

    private readonly ListBox _list = new() { FontSize = 12 };
    private readonly StackPanel _details = new() { Margin = new Thickness(10, 6), Spacing = 4 };
    private readonly TextBox _search = new() { Watermark = "Search assets", Classes = { "field" }, Width = 200, FontSize = 12 };
    private readonly ComboBox _filter = new() { FontSize = 12, MinWidth = 130 };
    private readonly TextBlock _count = new() { Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, Bitmap?> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Image>> _thumbnailWaiters = new(StringComparer.OrdinalIgnoreCase);
    private EditorSession? _session;
    private bool _filling;
    private CancellationTokenSource? _usages;
    private (string Id, Point At)? _dragStart;

    private static readonly IBrush ThumbBack = Tokens.Background;
    private static readonly IBrush ErrorBrush = Tokens.Error;
    private static readonly IBrush DebugBrush = Tokens.Muted;

    /// <summary>Filter choices: label and the asset types they show (null = all).</summary>
    private static readonly (string Label, AssetType[]? Types)[] Filters =
    [
        ("All types", null), ("Images", [AssetType.Texture]), ("Drawings", [AssetType.Drawing]), ("Sounds", [AssetType.Audio]), ("Prefabs", [AssetType.Prefab]),
        ("Effects", [AssetType.ParticleEffect]), ("Animations", [AssetType.AnimationClip]), ("Block scripts", [AssetType.VisualScript]),
        ("Fonts", [AssetType.Font]), ("3D models", [AssetType.Model]), ("Materials", [AssetType.Material]), ("Other files", [AssetType.Other, AssetType.Any]),
    ];

    public AssetBrowserView()
    {
        var import = new Button { Content = "Import Asset…", FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(import, "Copy pictures, sounds, fonts or models into the project's Assets folder.");
        import.Click += async (_, _) => await ImportAsync();
        var material = new Button { Content = "New Material…", FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(material, "Makes a surface for 3D shapes: its color, its picture and how much it shines.");
        material.Click += (_, _) => NewMaterialRequested?.Invoke();
        var refresh = new Button { Content = "Refresh", FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(refresh, "Look at the project folders again (after adding or changing files outside the editor).");
        refresh.Click += (_, _) => { Refresh(rescan: true); _session?.ReloadPrefabs(); };
        foreach (var (label, _) in Filters) _filter.Items.Add(label);
        _filter.SelectedIndex = 0;
        ToolTip.SetTip(_filter, "Show only one kind of asset.");
        _filter.SelectionChanged += (_, _) => Refresh(rescan: false);
        ToolTip.SetTip(_search, "Find assets by name, folder or id.");
        _search.TextChanged += (_, _) => Refresh(rescan: false);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 4), Children = { import, material, refresh, _search, _filter, _count } };

        _list.SelectionChanged += (_, _) => { if (!_filling) ShowDetails(); };
        _list.DoubleTapped += (_, _) =>
        {
            if (Selected is { Type: AssetType.Prefab } p) PlacePrefab(p.Id);
            else if (Selected is { Type: AssetType.Drawing } d) EditDrawingRequested?.Invoke(d.Id);
            else if (Selected is { Type: AssetType.Material } m) EditMaterialRequested?.Invoke(m.Id);
            else if (Selected is { Type: AssetType.Audio } s && _session is { } session) _ = EditSoundAsync(s, session);
        };
        _list.AddHandler(PointerPressedEvent, OnListPointerPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerMovedEvent, OnListPointerMoved, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,360") };
        split.Children.Add(_list);
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 1);
        split.Children.Add(splitter);
        var detailsScroll = new ScrollViewer { Content = _details, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(detailsScroll, 2);
        split.Children.Add(detailsScroll);
        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(split);
        Content = dock;
    }

    /// <summary>Raised after assets were imported, renamed, removed or re-configured (views reload textures and effects).</summary>
    public event Action? AssetsChanged;
    /// <summary>Asks the window to add a copy of this prefab where the Scene view looks.</summary>
    public event Action<Prefab>? PlacePrefabRequested;
    /// <summary>The user wants a 3D model in the scene.</summary>
    public event Action<AssetEntry, Tessera.Rendering3D.Mesh, bool>? PlaceModelRequested;
    /// <summary>The user wants to open a clip in the Animation workspace.</summary>
    public event Action<string>? EditAnimationRequested;
    /// <summary>The user wants to change a material.</summary>
    public event Action<string>? EditMaterialRequested;
    /// <summary>The user wants a new material.</summary>
    public event Action? NewMaterialRequested;
    /// <summary>The user wants to open a drawing on the Draw page.</summary>
    public event Action<string>? EditDrawingRequested;
    /// <summary>The user wants to draw on a picture.</summary>
    public event Action<AssetEntry>? EditPictureRequested;
    /// <summary>A copy of a drawing needs a picture of its own, which only the Draw page can make.</summary>
    public event Action<string>? DuplicateDrawingRequested;

    public void Attach(EditorSession? session)
    {
        _session = session;
        ClearThumbnails();
        Refresh(rescan: false);
    }

    private AssetEntry? Selected => (_list.SelectedItem as Control)?.Tag as AssetEntry;

    private Window? Owner => TopLevel.GetTopLevel(this) as Window;

    /// <summary>Selects an asset by id (clearing the search and filter if they hide it).</summary>
    public void Show(string id)
    {
        if (_session?.Project.Assets.Get(id) is null) return;
        if (Find(id) is null)
        {
            _filling = true;
            _search.Text = "";
            _filter.SelectedIndex = 0;
            _filling = false;
            Refresh(rescan: false);
        }
        if (Find(id) is { } row) { _list.SelectedItem = row; _list.ScrollIntoView(row); }
    }

    private Control? Find(string id) => _list.Items.OfType<Control>().FirstOrDefault(r => r.Tag is AssetEntry e && e.Id == id);

    // ------------------------------------------------------------------------------------------------- list

    private static string Kind(AssetType type) => type switch
    {
        AssetType.Texture => "Image", AssetType.Audio => "Sound", AssetType.Font => "Font", AssetType.Model => "3D model",
        AssetType.Prefab => "Prefab", AssetType.ParticleEffect => "Effect", AssetType.AnimationClip => "Animation",
        AssetType.VisualScript => "Blocks", AssetType.Material => "Material", AssetType.Drawing => "Drawing", _ => "File",
    };

    private static string Glyph(AssetType type) => type switch
    {
        AssetType.Audio => "♪", AssetType.Font => "Aa", AssetType.Model => "▲", AssetType.Prefab => "◆", AssetType.ParticleEffect => "✦",
        AssetType.AnimationClip => "▶", AssetType.VisualScript => "⧉", AssetType.Material => "●", AssetType.Drawing => "✎", _ => "·",
    };

    private static int Order(AssetType type) => type switch
    {
        AssetType.Prefab => 0, AssetType.Texture or AssetType.Drawing => 1, AssetType.AnimationClip => 2, AssetType.ParticleEffect => 3, AssetType.Audio => 4,
        AssetType.VisualScript => 5, AssetType.Font => 6, AssetType.Model => 7, AssetType.Material => 8, _ => 9,
    };

    /// <summary>Rebuilds the list. With <paramref name="rescan"/>, reads the project folders again first.</summary>
    public void Refresh(bool rescan)
    {
        if (_filling) return;
        var selectedId = Selected?.Id;
        _filling = true;
        try
        {
            _list.Items.Clear();
            if (_session is null) { _count.Text = ""; return; }
            if (rescan)
            {
                var issues = new IssueList();
                _session.Project.Assets.Refresh(issues, createMissingMeta: true);
                foreach (var i in issues.Items) Log.Warn("assets", i.ToString());
                ClearThumbnails();
                AssetsChanged?.Invoke();
            }

            var all = _session.Project.Assets.Assets.ToList();
            var types = Filters[Math.Clamp(_filter.SelectedIndex, 0, Filters.Length - 1)].Types;
            var query = (_search.Text ?? "").Trim();
            var shown = all.Where(a => types is null || types.Contains(a.Type))
                .Where(a => query.Length == 0 || a.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase) || a.Id.Equals(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => Order(a.Type)).ThenBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var a in shown) _list.Items.Add(MakeRow(a));
            _count.Text = shown.Count == all.Count ? $"{all.Count} assets" : $"{shown.Count} of {all.Count} assets";
            if (all.Count == 0)
                _list.Items.Add(new TextBlock { Text = "No assets yet. Import pictures to use them as sprites, or make a prefab from an object in the Hierarchy.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap });
            else if (shown.Count == 0)
                _list.Items.Add(new TextBlock { Text = "Nothing matches the search.", Classes = { "muted" } });

            if (selectedId is not null && Find(selectedId) is { } row) _list.SelectedItem = row;
        }
        finally
        {
            _filling = false;
            ShowDetails();
        }
    }

    private Control MakeRow(AssetEntry a)
    {
        var (name, _) = AssetFiles.SplitName(a.FileName);
        var folder = Path.GetDirectoryName(a.RelativePath)?.Replace('\\', '/') ?? "";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Tag = a, Background = Brushes.Transparent };
        row.Children.Add(MakeThumbnail(a, ThumbnailSize));
        row.Children.Add(new TextBlock { Text = Kind(a.Type), Width = 72, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = folder, Classes = { "muted" }, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        ToolTip.SetTip(row, a.Type == AssetType.Prefab
            ? $"{a.RelativePath}\nDrag into the Scene view (or double-click) to add a copy. Copies change when the prefab changes."
            : $"{a.RelativePath}\nid {a.Id}: components refer to this id, so renaming or moving the file keeps them working.");
        return row;
    }

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragStart = null;
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || e.Source is not Visual v) return;
        for (Visual? p = v; p is not null && p != _list; p = Avalonia.VisualTree.VisualExtensions.GetVisualParent(p))
            if (p is Control { Tag: AssetEntry { Type: AssetType.Prefab } entry }) { _dragStart = (entry.Id, e.GetPosition(_list)); return; }
    }

    private async void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if (Point.Distance(start.At, e.GetPosition(_list)) < 6) return;
        _dragStart = null;
        var data = new DataObject();
        data.Set(PrefabDragFormat, start.Id);
        await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
    }

    // ------------------------------------------------------------------------------------------------- thumbnails

    private Control MakeThumbnail(AssetEntry asset, int size)
    {
        var image = new Image { Width = size, Height = size, Stretch = Stretch.Uniform };
        if (asset.Meta.Filter == TextureFilter.Point) RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        var frame = new Border { Width = size, Height = size, Background = ThumbBack, Child = image };
        if (asset.Type is not (AssetType.Texture or AssetType.Material))
        {
            frame.Child = new TextBlock { Text = Glyph(asset.Type), FontSize = size * 0.5, Foreground = asset.Type == AssetType.Prefab ? Tokens.Accent : Tokens.Muted,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return frame;
        }

        string key;
        try
        {
            var info = new FileInfo(asset.FullPath);
            if (!info.Exists || info.Length > MaxThumbnailFileBytes) return frame;
            key = $"{asset.FullPath}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{size}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return frame; }

        if (_thumbnails.TryGetValue(key, out var cached)) { image.Source = cached; return frame; }
        if (_thumbnailWaiters.TryGetValue(key, out var waiting)) { waiting.Add(image); return frame; }
        _thumbnailWaiters[key] = [image];
        var path = asset.FullPath;
        var assets = _session!.Project.Assets;
        // Decode off the UI thread, scaled down while decoding so a big image costs little memory.
        Task.Run(() =>
        {
            Bitmap? bitmap = null;
            try
            {
                using var stream = SafeFile.OpenShared(path);
                if (asset.Type == AssetType.Material)
                {
                    using var reader = new StreamReader(stream);
                    if (Material.Deserialize(reader.ReadToEnd(), new IssueList()) is { } m) bitmap = MaterialPreview.Thumbnail(m, size * 2, assets);
                }
                else bitmap = Bitmap.DecodeToWidth(stream, size * 2, BitmapInterpolationMode.LowQuality);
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

    private void ShowDetails()
    {
        _usages?.Cancel();
        _usages = null;
        SoundOutput.Stop();
        _details.Children.Clear();
        if (_session is not { } session) return;
        if (Selected is not { } asset)
        {
            AddLine("Select an asset to see it, change its settings, rename it or see where it is used.", muted: true);
            return;
        }
        var (name, _) = AssetFiles.SplitName(asset.FileName);
        _details.Children.Add(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        _details.Children.Add(new TextBlock { Text = $"{Kind(asset.Type)}  ·  {asset.RelativePath}{SizeText(asset.FullPath)}", Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap });
        _details.Children.Add(new SelectableTextBlock { Text = "id: " + asset.Id, FontSize = 11, Foreground = DebugBrush });
        if (asset.Type is AssetType.Texture or AssetType.Prefab or AssetType.Material)
            _details.Children.Add(new Border { Margin = new Thickness(0, 4), HorizontalAlignment = HorizontalAlignment.Left, Child = MakeThumbnail(asset, asset.Type == AssetType.Prefab ? 48 : PreviewSize) });

        switch (asset.Type)
        {
            case AssetType.Texture: BuildTextureSettings(asset, session); break;
            case AssetType.Prefab: BuildPrefabDetails(asset, session); break;
            case AssetType.ParticleEffect: AddLine("A particle effect. Open the Effects workspace to change it.", muted: true); break;
            case AssetType.VisualScript: AddLine("A block script. Open the Logic workspace to change it.", muted: true); break;
            case AssetType.AnimationClip: BuildClipDetails(asset, session); break;
            case AssetType.Drawing:
                AddLine("A drawing you can change. The game shows the picture that is made from it when you save.", muted: true);
                AddOpen("Open in Draw", "Shows it on the Draw page, where you can change it", () => EditDrawingRequested?.Invoke(asset.Id));
                break;
            case AssetType.Audio: BuildSoundDetails(asset, session); break;
            case AssetType.Material:
                AddLine("A surface for 3D shapes. Choose it under Material in a MeshRenderer.", muted: true);
                AddOpen("Edit Material…", "Changes its color, its picture and how much it shines", () => EditMaterialRequested?.Invoke(asset.Id));
                break;
            case AssetType.Font: BuildFontDetails(asset, session); break;
            case AssetType.Model: BuildModelDetails(asset, session); break;
            default: AddLine("This kind of asset has no settings.", muted: true); break;
        }
        BuildFileActions(asset, session);
        BuildUsages(asset, session);
    }

    private static string SizeText(string path)
    {
        try
        {
            var bytes = new FileInfo(path).Length;
            return bytes < 1024 ? $"  ·  {bytes} B" : bytes < 1024 * 1024 ? $"  ·  {bytes / 1024.0:0.#} KB" : $"  ·  {bytes / 1024.0 / 1024.0:0.#} MB";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    private void AddHeading(string text) =>
        _details.Children.Add(new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) });

    private void AddLine(string text, bool muted = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        if (muted) block.Classes.Add("muted");
        _details.Children.Add(block);
    }

    private void BuildModelDetails(AssetEntry asset, EditorSession session)
    {
        if (Tessera.Rendering3D.MeshLibrary.Shared(session.Project.Assets).Get(session.Project.Assets, asset.Id) is not { } mesh)
        {
            AddLine("This model can't be used. The Console tab says why.", muted: true);
            return;
        }
        var size = mesh.Bounds.Size;
        AddLine($"A 3D model with {mesh.TriangleCount} triangles. It is {Num(size.X)} wide, {Num(size.Y)} high and {Num(size.Z)} deep.", muted: true);
        if (mesh.Rig is { } rig) AddLine($"Animations: {string.Join(", ", rig.Animations.Take(40).Select(a => $"{a.Name} ({Num(a.Seconds)} s)"))}{(rig.Animations.Count > 40 ? ", …" : "")}");
        else AddLine("It has no animations.", muted: true);
        if (mesh.PartNames.Count > 1) AddLine($"Parts that can be hidden: {string.Join(", ", mesh.PartNames.Take(40))}{(mesh.PartNames.Count > 40 ? ", …" : "")}", muted: true);
        AddOpen("Place in Scene", mesh.Rig is null ? "Adds an object with this model" : "Adds an object that shows this model and plays its animations", () => PlaceModelRequested?.Invoke(asset, mesh, false));
        if (mesh.Rig is null)
            AddOpen("Place as Level", "Adds an object with this model that is solid just as it looks: one can walk through its doors, into its caves and over its hills", () => PlaceModelRequested?.Invoke(asset, mesh, true));
    }

    /// <summary>Shows the font as the game draws it.</summary>
    private void BuildFontDetails(AssetEntry asset, EditorSession session)
    {
        var font = ProjectFonts.For(session.Project.Assets, new AssetRef(asset.Id)) as FileFont;
        if (font is null) { AddLine("This font can't be used, so texts show the built-in one. The Console tab says why.", muted: true); return; }
        AddLine($"A font with {font.CharacterCount} characters. Choose it under Font in a TextRenderer or a text of the UI Designer.", muted: true);
        _details.Children.Add(new Border { BorderBrush = Tokens.Border, BorderThickness = new Thickness(1), Margin = new Thickness(0, 6, 0, 0), Child = new FontSample(session.Project, asset.Id) });
        if (font.EmbeddingForbidden) AddLine("The maker of this font set that it may not be put into other files. Ask them before you share a game that uses it.");
    }

    private void BuildSoundDetails(AssetEntry asset, EditorSession session)
    {
        AddLine("A sound. The blocks of the Sound category play it.", muted: true);
        var player = new SoundStrip(SoundOutput) { Margin = new Thickness(0, 6, 0, 0) };
        _details.Children.Add(player);
        AddOpen("Edit Sound…", "Cut it, make it louder or quieter, and fade it in or out", () => _ = EditSoundAsync(asset, session));
        var edit = _details.Children[^1];
        edit.IsEnabled = false;
        var path = asset.FullPath;
        // Decoding a song takes a moment, so it is done beside the interface.
        Task.Run(() =>
        {
            AudioClipData? clip = null;
            string? problem = null;
            try { clip = SoundFiles.Read(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { problem = ex.Message; }
            Dispatcher.UIThread.Post(() => { player.Show(clip, problem); edit.IsEnabled = clip is not null; });
        });
    }

    /// <summary>Plays sounds in the editor.</summary>
    internal ISoundOutput SoundOutput { get; set; } = new OpenAlOutput();
    /// <summary>Shows the sound window. Tests replace it, because they can't wait for a window that blocks.</summary>
    internal Func<Window, SoundWindow, Task> ShowSoundWindow { get; set; } = (owner, w) => w.ShowDialog(owner);

    private async Task EditSoundAsync(AssetEntry asset, EditorSession session)
    {
        if (Owner is not { } owner) return;
        AudioClipData clip;
        try { clip = await Task.Run(() => SoundFiles.Read(asset.FullPath)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            await Dialogs.Ask(owner, "Cannot open this sound", ex.Message, "OK");
            return;
        }
        SoundOutput.Stop();
        var window = new SoundWindow(session.Project, asset, clip, SoundOutput);
        await ShowSoundWindow(owner, window);
        if (window.Saved is not { } saved) return;
        session.Project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        AfterFileChange(asset, session, session.Project.Assets.GetByPath(saved)?.Id);
    }

    private void BuildPrefabDetails(AssetEntry asset, EditorSession session)
    {
        if (session.Prefabs.Get(asset.Id) is not { } prefab)
        {
            AddLine("This prefab file could not be read. See the Problems tab (Validate Project).", muted: true);
            return;
        }
        var objects = prefab.Content.Objects;
        var components = objects.SelectMany(o => o.Components).Select(c => c.TypeName).Where(t => t != "Transform").Distinct().ToList();
        AddLine($"{objects.Count} object{(objects.Count == 1 ? "" : "s")}: {string.Join(", ", objects.Take(8).Select(o => o.Name))}{(objects.Count > 8 ? ", …" : "")}");
        if (components.Count > 0) AddLine("Components: " + string.Join(", ", components), muted: true);
        var copies = PrefabSync.InstanceRoots(session.Scene, session.Prefabs).Where(r => r.Prefab!.PrefabId == prefab.Id).ToList();
        AddLine(copies.Count == 0 ? "No copies in this scene yet." : $"{copies.Count} cop{(copies.Count == 1 ? "y" : "ies")} in this scene.", muted: true);

        var place = new Button { Content = "Place in Scene", Classes = { "accent" }, FontSize = 12, Padding = new Thickness(12, 3) };
        ToolTip.SetTip(place, "Adds a copy where the Scene view looks. You can also drag the prefab into the Scene view.");
        place.Click += (_, _) => PlacePrefab(prefab.Id);
        var select = new Button { Content = "Select Copies", FontSize = 12, Padding = new Thickness(12, 3), IsEnabled = copies.Count > 0 };
        ToolTip.SetTip(select, "Selects every copy of this prefab in the open scene.");
        select.Click += (_, _) => session.Select(copies);
        _details.Children.Add(new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Children = { place, Spaced(select) } });
        AddLine("To change the prefab: change any copy, then right-click it and choose Apply Changes to Prefab (or use the bar at the top of the Inspector).", muted: true);
    }

    private static Control Spaced(Control c) { c.Margin = new Thickness(8, 0, 0, 0); return c; }

    private void PlacePrefab(string id)
    {
        if (_session?.Prefabs.Get(id) is { } prefab) PlacePrefabRequested?.Invoke(prefab);
    }

    private void BuildClipDetails(AssetEntry asset, EditorSession session)
    {
        var clip = AnimationLibrary.Load(session.Project.RootPath, new IssueList()).Get(asset.Id);
        if (clip is null) { AddLine("This clip could not be read. See the Problems tab.", muted: true); return; }
        AddLine($"Name: {clip.Name}");
        var sheet = session.Project.Assets.Get(clip.Texture);
        AddLine($"Texture: {(clip.Texture is null ? "(none: uses the SpriteRenderer's sprite)" : sheet?.RelativePath ?? $"missing asset '{clip.Texture}'")}");
        AddLine($"Frames ({clip.FrameCount}): {string.Join(", ", clip.Frames.Take(64))}{(clip.FrameCount > 64 ? ", …" : "")}");
        AddLine($"{Num(clip.Fps)} fps  ·  {Num((float)clip.Duration)} s  ·  {(clip.Loop ? "loops" : "plays once")}{(clip.Durations is null ? "" : "  ·  per-frame durations")}");
        if (clip.Events.Count > 0) AddLine($"Events: {string.Join(", ", clip.Events.Select(e => $"{e.Name} (frame {e.Frame + 1})"))}");
        AddOpen("Open in Animation", "Shows it in the Animation workspace, where you can change it", () => EditAnimationRequested?.Invoke(asset.Id));
    }

    private void AddOpen(string text, string tip, Action open)
    {
        var b = new Button { Content = text, Classes = { "accent" }, FontSize = 12, Padding = new Thickness(12, 3), Margin = new Thickness(0, 6, 0, 0) };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => open();
        _details.Children.Add(b);
    }

    // ------------------------------------------------------------------------------------------------- file actions

    private void BuildFileActions(AssetEntry asset, EditorSession session)
    {
        AddHeading("File");
        Button Make(string label, string tip, Func<Task> action)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 8, 6) };
            ToolTip.SetTip(b, tip);
            b.Click += async (_, _) => await action();
            return b;
        }
        _details.Children.Add(new WrapPanel
        {
            Children =
            {
                Make("Rename…", "Gives the file a new name. The id stays, so nothing that uses it breaks.", () => RenameAsync(asset, session)),
                Make("Duplicate", "Makes a copy with its own id, next to this one.", () => { Duplicate(asset, session); return Task.CompletedTask; }),
                Make("Delete…", "Moves the file to the project's trash folder (.tessera/trash). File > Restore a Backup brings it back.", () => DeleteAsync(asset, session)),
                Make("Show in Folder", "Opens the folder that holds this file.", () => { ShowInFolder(asset.FullPath); return Task.CompletedTask; }),
            },
        });
    }

    /// <summary>Block scripts and effects are open in their workspaces, so their files must have all changes before they move.</summary>
    private async Task<bool> SettledAsync(AssetEntry asset) =>
        asset.Type is not (AssetType.VisualScript or AssetType.ParticleEffect) || BeforeBlocksChange is not { } before || await before();

    /// <summary>Asks to save open changes before files with blocks change. False = the user doesn't want to go on.</summary>
    public Func<Task<bool>>? BeforeBlocksChange;
    /// <summary>Files with blocks were changed, so open ones have to be read again.</summary>
    public event Action? BlocksChanged;

    private async Task RenameAsync(AssetEntry asset, EditorSession session)
    {
        if (Owner is not { } owner) return;
        var (name, ext) = AssetFiles.SplitName(asset.FileName);
        var answer = await Dialogs.Prompt(owner, "Rename asset", $"New name (it stays a {ext} file, and everything that uses it keeps working):", name);
        if (answer is null || answer.Trim() == name) return;
        if (!await SettledAsync(asset)) return;
        // Renaming a sound changes the blocks that name it, so those can't have unsaved changes.
        bool inBlocks = asset.Type == AssetType.Audio && Tessera.Audio.Sounds.UsedByName(session.Project, asset.Id);
        if (inBlocks && BeforeBlocksChange is { } before && !await before()) return;
        try
        {
            var rel = AssetFiles.Rename(session.Project, asset, answer);
            Log.Info("assets", $"Renamed {asset.RelativePath} to {rel}.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Ask(owner, "Cannot rename", ex.Message, "OK");
            return;
        }
        finally { if (inBlocks) BlocksChanged?.Invoke(); }
        AfterFileChange(asset, session, asset.Id);
    }

    private void Duplicate(AssetEntry asset, EditorSession session)
    {
        if (asset.Type == AssetType.Drawing) { DuplicateDrawingRequested?.Invoke(asset.Id); return; }
        string rel;
        try { rel = AssetFiles.Duplicate(session.Project, asset); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("assets", $"Could not duplicate {asset.RelativePath}: {ex.Message}");
            return;
        }
        Log.Info("assets", $"Made {rel}.");
        session.Project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        AfterFileChange(asset, session, session.Project.Assets.GetByPath(rel)?.Id);
    }

    private async Task DeleteAsync(AssetEntry asset, EditorSession session)
    {
        if (Owner is not { } owner) return;
        var uses = AssetFiles.FindUsages(session.Project, asset.Id);
        var message = $"Move '{asset.FileName}' to the project's trash folder (.tessera/trash)? File > Restore a Backup brings it back.";
        if (uses.Count > 0)
            message += $"\n\nIt is still used by {uses.Count} file{(uses.Count == 1 ? "" : "s")}:\n" +
                       string.Join("\n", uses.Take(8).Select(u => "• " + u.File + (u.Objects.Count > 0 ? $" ({string.Join(", ", u.Objects.Take(4))}{(u.Objects.Count > 4 ? ", …" : "")})" : ""))) +
                       (uses.Count > 8 ? "\n• …" : "") + "\n\nThose will show a missing asset until you pick another one.";
        if (asset.Type == AssetType.Prefab) message += "\n\nCopies of this prefab stay in your scenes as they are, but no longer change with it.";
        if (await Dialogs.Ask(owner, "Delete asset", message, "Move to Trash", "Cancel") != "Move to Trash" || !await SettledAsync(asset)) return;
        try
        {
            var trash = AssetFiles.MoveToTrash(session.Project, asset);
            Log.Info("assets", $"Moved {asset.RelativePath} to {trash}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.Ask(owner, "Cannot delete", $"Could not move {asset.RelativePath}: {ex.Message}", "OK");
            return;
        }
        AfterFileChange(asset, session, null);
    }

    /// <summary>Re-reads the project after a file action, tells the other views and selects <paramref name="selectId"/>.</summary>
    private void AfterFileChange(AssetEntry asset, EditorSession session, string? selectId)
    {
        Refresh(rescan: true);
        if (asset.Type == AssetType.Prefab) session.ReloadPrefabs();
        if (selectId is not null) Show(selectId);
    }

    private static void ShowInFolder(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(path)!) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Warn("assets", $"Could not open the folder: {ex.Message}");
        }
    }

    private void BuildUsages(AssetEntry asset, EditorSession session)
    {
        AddHeading("Used by");
        var list = new StackPanel { Spacing = 2 };
        list.Children.Add(new TextBlock { Text = "Looking…", Classes = { "muted" }, FontSize = 12 });
        _details.Children.Add(list);
        var cancel = new CancellationTokenSource();
        _usages = cancel;
        var project = session.Project;
        var soundNames = Tessera.Audio.Sounds.NamesOf(project.Assets, asset.Id);
        Task.Run(() =>
        {
            List<AssetUsage>? found = null;
            try { found = AssetFiles.FindUsages(project, asset.Id, cancel.Token, soundNames); }
            catch (OperationCanceledException) { return; }
            Dispatcher.UIThread.Post(() =>
            {
                if (cancel.IsCancellationRequested) return;
                list.Children.Clear();
                if (found.Count == 0)
                    list.Children.Add(new TextBlock
                    {
                        Text = "Nothing in the project uses it (C# scripts that load assets by name are not checked).",
                        Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    });
                foreach (var u in found)
                    list.Children.Add(new TextBlock
                    {
                        Text = u.File + (u.Objects.Count > 0 ? $"  —  {string.Join(", ", u.Objects.Take(6))}{(u.Objects.Count > 6 ? $" and {u.Objects.Count - 6} more" : "")}" : ""),
                        FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    });
            });
        });
    }

    // ------------------------------------------------------------------------------------------------- texture settings

    /// <summary>Editable import settings of a texture. "Apply" writes the .meta atomically and reloads textures.</summary>
    private void BuildTextureSettings(AssetEntry asset, EditorSession session)
    {
        var meta = asset.Meta;
        bool drawn = meta.Costumes.Count > 0;
        AddOpen("Edit in Draw", drawn ? "Opens the drawing this picture is made from" : "Draw on this picture", () => EditPictureRequested?.Invoke(asset));
        if (drawn) AddLine($"Made in Draw. Costumes: {string.Join(", ", meta.Costumes.Take(12))}{(meta.Costumes.Count > 12 ? ", …" : "")}", muted: true);
        AddHeading("Import settings");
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
        _details.Children.Add(grid);
        _details.Children.Add(frames);
        _details.Children.Add(error);
        _details.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { apply, revert } });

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
                SliceWidth = w, SliceHeight = h, SliceMargin = m, SliceSpacing = s, Costumes = meta.Costumes,
            }.Replacing(meta);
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
        revert.Click += (_, _) => ShowDetails();
        foreach (var box in new[] { sliceW, sliceH, margin, spacing }) box.IsEnabled = !drawn; // every costume is a frame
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
        if (_session is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import assets",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Supported assets") { Patterns = AssetDatabase.Importers.SelectMany(i => i.Type == AssetType.Audio ? Tessera.Audio.Sounds.PlayableExtensions : i.Extensions).Select(e => "*" + e).ToList() }, FilePickerFileTypes.All],
        });
        string? last = null;
        foreach (var f in files)
        {
            if (f.TryGetLocalPath() is not { } path) continue;
            try
            {
                var entry = _session.Project.Assets.Import(path);
                last = entry.Id;
                Log.Info("assets", $"Imported {entry.RelativePath} ({entry.Type}, id {entry.Id})");
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Error("assets", $"Import failed for {path}: {ex.Message}");
            }
        }
        Refresh(rescan: false);
        if (last is not null) Show(last);
        AssetsChanged?.Invoke();
    }
}
