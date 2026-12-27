using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Tessera.Input;
using Tessera.Projects;
using Tessera.Validation;

namespace Tessera.Editor.MainWindow;

/// <summary>Small modal dialogs used by the editor.</summary>
public static class Dialogs
{
    private static Window MakeWindow(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
    };

    /// <summary>Shows a message with buttons; returns the clicked button's label (or null if closed).</summary>
    public static Task<string?> Ask(Window owner, string title, string message, params string[] buttons) => Ask(owner, title, message, null, buttons);

    /// <summary>A message with the program's logo next to it.</summary>
    public static Task About(Window owner, string title, string message) => Ask(owner, title, message, Logo.Make(110), ["OK"]);

    private static async Task<string?> Ask(Window owner, string title, string message, Control? picture, string[] buttons)
    {
        var w = MakeWindow(title, 460);
        string? result = null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        for (int i = 0; i < buttons.Length; i++)
        {
            var label = buttons[i];
            var b = new Button { Content = label, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => { result = label; w.Close(); };
            row.Children.Add(b);
        }
        var body = new DockPanel();
        if (picture is not null)
        {
            picture.Margin = new Thickness(0, 0, 18, 0);
            picture.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(picture, Dock.Left);
            body.Children.Add(picture);
        }
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        w.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 18,
            Children = { body, row },
        };
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>Asks for a line of text. Returns null if cancelled.</summary>
    public static async Task<string?> Prompt(Window owner, string title, string label, string initial)
    {
        var w = MakeWindow(title, 420);
        string? result = null;
        var box = new TextBox { Text = initial, Classes = { "field" } };
        AutomationProperties.SetName(box, label);
        var ok = new Button { Content = "OK", Classes = { "accent" }, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => { result = box.Text; w.Close(); };
        cancel.Click += (_, _) => w.Close();
        box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { result = box.Text; w.Close(); } };
        w.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 8,
            Children =
            {
                new TextBlock { Text = label, Classes = { "muted" } }, box,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { ok, cancel } },
            },
        };
        box.AttachedToVisualTree += (_, _) => { box.Focus(); box.SelectAll(); };
        await w.ShowDialog(owner);
        return result;
    }

    /// <summary>New project dialog. Returns the created project, or null if cancelled.</summary>
    public static async Task<GameProject?> NewProject(Window owner, string defaultLocation, string? templateId = null, string suggestedName = "MyGame")
    {
        var w = MakeWindow("New Project", 560);
        GameProject? created = null;
        var name = new TextBox { Text = suggestedName, Classes = { "field" } };
        var template = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = ProjectTemplates.All.Select(t => t.Name).ToList() };
        var about = new TextBlock { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
        template.SelectionChanged += (_, _) =>
        {
            var t = ProjectTemplates.All[Math.Max(0, template.SelectedIndex)];
            about.Text = $"{t.Description}\n{t.HowToPlay}";
        };
        template.SelectedIndex = ProjectTemplates.All.ToList().FindIndex(t => t.Id == (templateId ?? "platformer"));
        var width = new NumericUpDown { Value = 1280, Minimum = 64, Maximum = 16384, Increment = 1, FormatString = "0", Width = 130 };
        var height = new NumericUpDown { Value = 720, Minimum = 64, Maximum = 16384, Increment = 1, FormatString = "0", Width = 130 };
        var location = new TextBox { Text = defaultLocation, Classes = { "field" } };
        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        foreach (var (field, what) in new (Control, string)[] { (name, "Project name"), (location, "Location"), (template, "Start from"), (width, "Game width in pixels"), (height, "Game height in pixels") })
            AutomationProperties.SetName(field, what);
        var error = new TextBlock { Foreground = Tokens.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var preview = new TextBlock { Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        void UpdatePreview() => preview.Text = $"Creates {System.IO.Path.Combine(location.Text ?? "", name.Text ?? "")}";
        name.TextChanged += (_, _) => UpdatePreview();
        location.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        browse.Click += async (_, _) =>
        {
            var folders = await w.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a location for the project", AllowMultiple = false });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } p) location.Text = p;
        };

        var create = new Button { Content = "Create", Classes = { "accent" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => w.Close();
        create.Click += (_, _) =>
        {
            try
            {
                var n = (name.Text ?? "").Trim();
                if (!ProjectCreator.IsValidName(n)) throw new ArgumentException("Use a name that starts with a letter and contains only letters, digits, spaces, '_' or '-'.");
                if (string.IsNullOrWhiteSpace(location.Text)) throw new ArgumentException("Choose a location.");
                created = ProjectCreator.Create(location.Text!, n, ProjectTemplates.All[template.SelectedIndex].Id, (int)(width.Value ?? 1280), (int)(height.Value ?? 720));
                w.Close();
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                error.Text = ex.Message;
                error.IsVisible = true;
            }
        };

        var locRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        locRow.Children.Add(browse);
        locRow.Children.Add(location);

        w.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Create a new game project", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Project name", Classes = { "muted" }, Margin = new Thickness(0, 8, 0, 0) },
                name,
                new TextBlock { Text = "Location", Classes = { "muted" } },
                locRow,
                preview,
                new TextBlock { Text = "Start from", Classes = { "muted" } },
                template,
                about,
                new TextBlock { Text = "Game size in pixels (width × height)", Classes = { "muted" } },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { width, height } },
                error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { create, cancel } },
            },
        };
        name.AttachedToVisualTree += (_, _) => { name.Focus(); name.SelectAll(); };
        await w.ShowDialog(owner);
        return created;
    }

    /// <summary>Project settings dialog (name, window, 2D physics gravity and fixed timestep). Returns true when saved.</summary>
    public static async Task<bool> ProjectSettings(Window owner, GameProject project)
    {
        var w = MakeWindow("Project Settings", 460);
        var saved = false;
        var s = project.Settings;
        var name = new TextBox { Text = s.Name, Classes = { "field" } };
        var desc = new TextBox { Text = s.Description, Classes = { "field" }, AcceptsReturn = true, Height = 60, TextWrapping = TextWrapping.Wrap };
        var title = new TextBox { Text = s.Window.Title, Classes = { "field" } };
        var width = new NumericUpDown { Value = s.Window.Width, Minimum = 64, Maximum = 16384, Increment = 1, FormatString = "0" };
        var height = new NumericUpDown { Value = s.Window.Height, Minimum = 64, Maximum = 16384, Increment = 1, FormatString = "0" };
        var vsync = new CheckBox { Content = "VSync", IsChecked = s.Window.VSync };
        var resizable = new CheckBox { Content = "Resizable window", IsChecked = s.Window.Resizable };
        var fastLoops = new CheckBox { Content = "Loops that only calculate run at once", IsChecked = s.FastLoops };
        ToolTip.SetTip(fastLoops, "On: a repeat with only calculations finishes within one frame. Loops that move, draw or wait still take a frame per turn.\nOff: every loop takes a frame per turn, as in projects made before version 0.15.");
        var realistic3D = new CheckBox { Content = "3D objects collide the way they are turned, and can tip over and roll", IsChecked = s.Physics.Realistic3D };
        ToolTip.SetTip(realistic3D, "On: ramps, stairs and turned walls work. Boxes and balls with \"Can rotate\" tip over and roll.\nOff: everything collides as an upright box or ball, as in projects made before version 0.17. Try your game after changing this: things can move differently.");
        var startup = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = project.Scenes.Select(x => $"{x.Name}  ({x.RelativePath})").ToList() };
        startup.SelectedIndex = project.Scenes.ToList().FindIndex(x => x.Id == s.StartupScene);
        static string Num(float v) => Math.Round(v, 6).ToString("0.######", CultureInfo.InvariantCulture);
        var gravityX = new TextBox { Text = Num(s.Physics.Gravity.X), Classes = { "field" }, Width = 90 };
        var gravityY = new TextBox { Text = Num(s.Physics.Gravity.Y), Classes = { "field" }, Width = 90 };
        var timestep = new TextBox { Text = Num(s.Physics.FixedTimestep), Classes = { "field" }, Width = 90 };
        var timestepHz = new TextBlock { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        ToolTip.SetTip(gravityX, "World gravity X in units/s² (usually 0).");
        ToolTip.SetTip(gravityY, "World gravity Y in units/s². Negative pulls down, e.g. -20. Use 0 for top-down games.");
        ToolTip.SetTip(timestep, "Fixed physics step in seconds, 0.001 to 0.1. 0.016667 = 60 steps per second.");
        var error = new TextBlock { Foreground = Tokens.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        static bool Parse(TextBox box, out float value) =>
            float.TryParse((box.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        void UpdateHz() => timestepHz.Text = Parse(timestep, out var t) && t > 0 ? $"seconds  =  {1 / t:0.#} steps per second" : "seconds";
        timestep.TextChanged += (_, _) => UpdateHz();
        UpdateHz();

        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => w.Close();
        save.Click += (_, _) =>
        {
            // Validate the physics numbers first so a bad value never reaches the project file.
            string? problem = null;
            if (!Parse(gravityX, out var gx) || !Parse(gravityY, out var gy)) { gx = gy = 0; problem = "Gravity X and Y must be numbers, e.g. 0 and -20."; }
            if (!Parse(timestep, out var step) || step < 0.001f || step > 0.1f)
                problem ??= "Fixed timestep must be a number between 0.001 and 0.1 seconds (0.016667 = 60 Hz).";
            if (problem is not null) { error.Text = problem; error.IsVisible = true; return; }
            var previous = (s.Name, s.Description, s.Window.Title, s.Window.Width, s.Window.Height, s.Window.VSync, s.Window.Resizable, s.StartupScene, s.Physics.Gravity, s.Physics.FixedTimestep, s.FastLoops, s.Physics.Realistic3D);
            s.Physics.Gravity = new System.Numerics.Vector2(gx, gy);
            s.Physics.FixedTimestep = step;
            s.Name = string.IsNullOrWhiteSpace(name.Text) ? s.Name : name.Text.Trim();
            s.Description = desc.Text ?? "";
            s.Window.Title = title.Text ?? s.Name;
            s.Window.Width = (int)(width.Value ?? 1280);
            s.Window.Height = (int)(height.Value ?? 720);
            s.Window.VSync = vsync.IsChecked == true;
            s.Window.Resizable = resizable.IsChecked == true;
            s.FastLoops = fastLoops.IsChecked == true;
            s.Physics.Realistic3D = realistic3D.IsChecked == true;
            if (startup.SelectedIndex >= 0) s.StartupScene = project.Scenes[startup.SelectedIndex].Id;
            try { project.SaveSettings(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep memory and disk in agreement: undo the in-memory change when the file could not be written.
                (s.Name, s.Description, s.Window.Title, s.Window.Width, s.Window.Height, s.Window.VSync, s.Window.Resizable, s.StartupScene) =
                    (previous.Name, previous.Description, previous.Title, previous.Width, previous.Height, previous.VSync, previous.Resizable, previous.StartupScene);
                s.Physics.Gravity = previous.Gravity;
                s.Physics.FixedTimestep = previous.FixedTimestep;
                s.FastLoops = previous.FastLoops;
                s.Physics.Realistic3D = previous.Realistic3D;
                error.Text = $"Could not save the project file: {ex.Message}";
                error.IsVisible = true;
                return;
            }
            saved = true;
            w.Close();
        };

        Control Label(string t) => new TextBlock { Text = t, Classes = { "muted" }, Margin = new Thickness(0, 6, 0, 0) };
        var size = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { width, new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }, height } };
        w.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 4,
            Children =
            {
                Label("Project name"), name, Label("Description"), desc, Label("Startup scene"), startup,
                Label("Window title"), title, Label("Window size"), size, vsync, resizable,
                Label("2D physics gravity (units/s²)"),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new TextBlock { Text = "X", VerticalAlignment = VerticalAlignment.Center }, gravityX, new TextBlock { Text = "Y", VerticalAlignment = VerticalAlignment.Center }, gravityY },
                },
                Label("Physics fixed timestep"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { timestep, timestepHz } },
                Label("3D physics"), realistic3D,
                Label("Blocks"), fastLoops,
                error,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { save, cancel } },
            },
        };
        await w.ShowDialog(owner);
        return saved;
    }

    // ------------------------------------------------------------------------------------------------- input map

    private static readonly char[] NameSeparators = [',', ';', ' ', '\t', '\r', '\n'];

    /// <summary>
    /// Input map editor for Settings/input.json: actions (keys, mouse buttons, gamepad buttons) and axes (negative and
    /// positive keys, gamepad axis, dead zone, invert). Bindings are typed as names ("Space, Z"); everything is validated
    /// by <see cref="InputMap.Deserialize"/>, the same code the runtime and the project validator use, and its messages
    /// (with "did you mean" hints) are shown in the dialog. Saved with <see cref="InputMap.SaveForProject"/> (atomic,
    /// with a backup). Returns true when the file was saved.
    /// </summary>
    public static async Task<bool> InputMapEditor(Window owner, GameProject project)
    {
        var saved = false;
        var loadIssues = new IssueList { CurrentFile = InputMap.FileRelativePath };
        var fileExists = File.Exists(Path.Combine(project.RootPath, InputMap.FileRelativePath));
        var map = InputMap.LoadForProject(project.RootPath, loadIssues, out var unreadable);
        if (unreadable)
        {
            if (loadIssues.Items.Any(i => i.Code == IssueCodes.NewerFormat))
            {
                await Ask(owner, "Input Map", $"The controls of this game were saved by a newer version of {Core.EngineInfo.ProductName}. Update it to change them. Nothing was changed.", "OK");
                return false;
            }
            const string startOver = "Start over with the default controls";
            if (await Ask(owner, "Input Map", $"The controls of this game can't be read, so the default controls are used.\n\n{loadIssues.Items.FirstOrDefault()?.Message}\n\n"
                    + $"You can repair {InputMap.FileRelativePath}, or start over. The old file is replaced only when you save, and a copy of it goes to .tessera/backups.", "Cancel", startOver) != startOver) return false;
        }
        var w = MakeWindow("Input Map", 860);

        var actionRows = new List<(TextBox Name, TextBox Keys, TextBox Mouse, TextBox Pad, Control Root)>();
        var axisRows = new List<(TextBox Name, TextBox Negative, TextBox Positive, TextBox PadAxis, TextBox DeadZone, CheckBox Invert, Control Root)>();
        var actionsPanel = new StackPanel { Spacing = 3 };
        var axesPanel = new StackPanel { Spacing = 3 };
        var messages = new StackPanel { Spacing = 3 };
        var save = new Button { Content = "Save", Classes = { "accent" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var errorBrush = Tokens.Error;
        var warnBrush = Tokens.Warning;
        const string actionColumns = "150,*,120,170,Auto";
        const string axisColumns = "150,*,*,110,70,60,Auto";

        static string Join<T>(IEnumerable<T> values) => string.Join(", ", values);
        static JsonArray Names(string? text)
        {
            var array = new JsonArray();
            foreach (var part in (text ?? "").Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries)) array.Add(part);
            return array;
        }
        TextBox Box(string text, string? watermark = null)
        {
            var box = new TextBox { Text = text, Classes = { "field" }, Watermark = watermark, Margin = new Thickness(0, 0, 4, 0) };
            box.TextChanged += (_, _) => Validate();
            return box;
        }
        Button RemoveButton(Action remove)
        {
            var b = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Close, 11), Padding = new Thickness(4) };
            ToolTip.SetTip(b, "Remove");
            b.Click += (_, _) => { remove(); Validate(); };
            return b;
        }
        static Grid Header(string columns, params (string Text, string Tip)[] labels)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Margin = new Thickness(0, 6, 0, 2) };
            for (int i = 0; i < labels.Length; i++)
            {
                var label = new TextBlock { Text = labels[i].Text, Classes = { "muted" }, FontSize = 11 };
                ToolTip.SetTip(label, labels[i].Tip);
                Grid.SetColumn(label, i);
                grid.Children.Add(label);
            }
            return grid;
        }
        static Grid RowGrid(string columns, params Control[] cells)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
            for (int i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); grid.Children.Add(cells[i]); }
            return grid;
        }

        void AddAction(string name, string keys, string mouse, string pad)
        {
            var n = Box(name, "ActionName"); var k = Box(keys, "e.g. Space, Z"); var m = Box(mouse, "e.g. Left"); var p = Box(pad, "e.g. A");
            Grid? root = null;
            var remove = RemoveButton(() => { actionsPanel.Children.Remove(root!); actionRows.RemoveAll(r => ReferenceEquals(r.Root, root)); });
            root = RowGrid(actionColumns, n, k, m, p, remove);
            n.Tag = name; // where parts of the file that can't be shown belong, also after a new name was typed
            actionRows.Add((n, k, m, p, root));
            actionsPanel.Children.Add(root);
        }
        void AddAxis(string name, string negative, string positive, string padAxis, string deadZone, bool invert)
        {
            var n = Box(name, "AxisName"); var neg = Box(negative, "e.g. A, Left"); var pos = Box(positive, "e.g. D, Right");
            var pa = Box(padAxis, "(none)"); var dz = Box(deadZone);
            var inv = new CheckBox { IsChecked = invert, HorizontalAlignment = HorizontalAlignment.Center };
            inv.IsCheckedChanged += (_, _) => Validate();
            Grid? root = null;
            var remove = RemoveButton(() => { axesPanel.Children.Remove(root!); axisRows.RemoveAll(r => ReferenceEquals(r.Root, root)); });
            root = RowGrid(axisColumns, n, neg, pos, pa, dz, inv, remove);
            n.Tag = name;
            axisRows.Add((n, neg, pos, pa, dz, inv, root));
            axesPanel.Children.Add(root);
        }

        // Builds input.json from the rows and runs it through the engine's own parser, which reports every problem.
        InputMap? Build(IssueList issues)
        {
            issues.CurrentFile = InputMap.FileRelativePath;
            var actions = new JsonObject();
            var seenActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in actionRows)
            {
                var name = (row.Name.Text ?? "").Trim();
                if (name.Length == 0) { issues.Error(InputIssueCodes.InvalidName, "An action has no name.", "actions", "Type a name such as \"Jump\", or remove the row."); continue; }
                if (!seenActions.Add(name)) { issues.Error(InputIssueCodes.DuplicateName, $"The action '{name}' is listed twice (names are case-insensitive).", "actions." + name, "Rename or remove one of the two rows."); continue; }
                actions[name] = new JsonObject { ["keys"] = Names(row.Keys.Text), ["mouseButtons"] = Names(row.Mouse.Text), ["gamepadButtons"] = Names(row.Pad.Text) };
            }
            var axes = new JsonObject();
            var seenAxes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in axisRows)
            {
                var name = (row.Name.Text ?? "").Trim();
                if (name.Length == 0) { issues.Error(InputIssueCodes.InvalidName, "An axis has no name.", "axes", "Type a name such as \"MoveX\", or remove the row."); continue; }
                if (!seenAxes.Add(name)) { issues.Error(InputIssueCodes.DuplicateName, $"The axis '{name}' is listed twice (names are case-insensitive).", "axes." + name, "Rename or remove one of the two rows."); continue; }
                var axis = new JsonObject { ["negativeKeys"] = Names(row.Negative.Text), ["positiveKeys"] = Names(row.Positive.Text), ["invert"] = row.Invert.IsChecked == true };
                var padAxis = (row.PadAxis.Text ?? "").Trim();
                axis["gamepadAxis"] = padAxis.Length == 0 ? null : padAxis;
                var deadZone = (row.DeadZone.Text ?? "").Trim();
                if (double.TryParse(deadZone, NumberStyles.Float, CultureInfo.InvariantCulture, out var dz) && double.IsFinite(dz)) axis["deadZone"] = dz;
                else axis["deadZone"] = deadZone; // not a number: the parser reports it with the JSON path
                axes[name] = axis;
            }
            var root = new JsonObject { ["formatVersion"] = InputMap.FormatVersion, ["actions"] = actions, ["axes"] = axes };
            var was = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var box in actionRows.Select(r => r.Name)) was["a:" + (box.Text ?? "").Trim()] = box.Tag as string;
            foreach (var box in axisRows.Select(r => r.Name)) was["x:" + (box.Text ?? "").Trim()] = box.Tag as string;
            return InputMap.Deserialize(root.ToJsonString(), issues)?.Replacing(map, n => was.GetValueOrDefault("a:" + n), n => was.GetValueOrDefault("x:" + n));
        }

        void Validate()
        {
            var issues = new IssueList();
            var built = Build(issues);
            messages.Children.Clear();
            foreach (var issue in issues.Items.OrderByDescending(i => i.Severity).Take(12))
            {
                var isError = issue.Severity == IssueSeverity.Error;
                messages.Children.Add(new TextBlock
                {
                    Text = $"{(isError ? "Error" : "Warning")} {issue.Code}  {issue.JsonPath}: {issue.Message}{(issue.Hint is null ? "" : "  \u2192  " + issue.Hint)}",
                    Foreground = isError ? errorBrush : warnBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                });
            }
            if (issues.Items.Count > 12) messages.Children.Add(new TextBlock { Text = $"\u2026 and {issues.Items.Count - 12} more.", Classes = { "muted" }, FontSize = 12 });
            if (issues.Items.Count == 0) messages.Children.Add(new TextBlock { Text = "All names are valid.", Classes = { "muted" }, FontSize = 12 });
            save.IsEnabled = built is not null && !issues.HasErrors;
        }

        foreach (var a in map.Actions.OrderBy(a => a.Name, StringComparer.Ordinal))
            AddAction(a.Name, Join(a.Keys), Join(a.MouseButtons), Join(a.GamepadButtons));
        foreach (var x in map.Axes.OrderBy(x => x.Name, StringComparer.Ordinal))
            AddAxis(x.Name, Join(x.NegativeKeys), Join(x.PositiveKeys), x.GamepadAxis?.ToString() ?? "", x.DeadZone.ToString("0.###", CultureInfo.InvariantCulture), x.Invert);

        var addAction = new Button { Content = "Add Action", FontSize = 12, Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Left };
        addAction.Click += (_, _) => { AddAction("", "", "", ""); Validate(); };
        var addAxis = new Button { Content = "Add Axis", FontSize = 12, Padding = new Thickness(8, 2), HorizontalAlignment = HorizontalAlignment.Left };
        addAxis.Click += (_, _) => { AddAxis("", "", "", "", InputMap.DefaultDeadZone.ToString("0.###", CultureInfo.InvariantCulture), false); Validate(); };

        cancel.Click += (_, _) => w.Close();
        save.Click += (_, _) =>
        {
            var issues = new IssueList();
            var built = Build(issues);
            if (built is null || issues.HasErrors) { Validate(); return; }
            try
            {
                built.SaveForProject(project.RootPath, project.BackupPath);
                saved = true;
                w.Close();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                messages.Children.Clear();
                messages.Children.Add(new TextBlock { Text = $"Could not save {InputMap.FileRelativePath}: {ex.Message}", Foreground = errorBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            }
        };

        var keyTip = "Key names, separated by commas: " + string.Join(", ", InputNames.KeyNames);
        var mouseTip = "Mouse buttons: " + string.Join(", ", InputNames.MouseButtonNames);
        var padTip = "Gamepad buttons: " + string.Join(", ", InputNames.GamepadButtonNames);
        var padAxisTip = "One gamepad axis, or empty: " + string.Join(", ", InputNames.GamepadAxisNames);
        var body = new StackPanel { Spacing = 2 };
        body.Children.Add(new TextBlock { Text = "ACTIONS  (buttons: pressed or not)", Classes = { "muted" }, FontSize = 11, FontWeight = FontWeight.SemiBold });
        body.Children.Add(Header(actionColumns, ("Name", "Used by scripts and components, e.g. PlatformerController2D.jumpAction."), ("Keys", keyTip), ("Mouse buttons", mouseTip), ("Gamepad buttons", padTip)));
        body.Children.Add(actionsPanel);
        body.Children.Add(addAction);
        body.Children.Add(new TextBlock { Text = "AXES  (a value from -1 to 1)", Classes = { "muted" }, FontSize = 11, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 0) });
        body.Children.Add(Header(axisColumns, ("Name", "Used by scripts and components, e.g. PlatformerController2D.moveAxis."), ("Negative keys (-1)", keyTip), ("Positive keys (+1)", keyTip),
            ("Gamepad axis", padAxisTip), ("Dead zone", $"Stick values below this are 0. From 0 to {InputMap.MaxDeadZone}."), ("Invert", "Flip the sign of the axis.")));
        body.Children.Add(axesPanel);
        body.Children.Add(addAxis);

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, FontSize = 12,
            Text = (fileExists ? $"Editing {InputMap.FileRelativePath}." : $"This project has no {InputMap.FileRelativePath} yet, so the engine defaults are shown. Save creates the file.")
                   + " Type binding names separated by commas (hover a column title for the full list; see docs/ai/INPUT.md). The game reads the file when it starts.",
        };
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 8 };
        content.Children.Add(intro);
        if (loadIssues.Items.Count > 0)
            content.Children.Add(new TextBlock
            {
                Foreground = warnBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Text = "The file on disk has problems; what could not be read is not shown here. Saving keeps it in the file as it is:\n"
                       + string.Join("\n", loadIssues.Items.Take(6).Select(i => "  " + i)),
            });
        content.Children.Add(new ScrollViewer { Content = body, MaxHeight = 420, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        content.Children.Add(new ScrollViewer { Content = messages, MaxHeight = 110, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), Children = { save, cancel } });
        w.Content = content;
        Validate();
        await w.ShowDialog(owner);
        return saved;
    }
}
