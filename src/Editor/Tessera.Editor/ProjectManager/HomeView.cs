using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Core;
using Tessera.Projects;

namespace Tessera.Editor.ProjectManager;

/// <summary>
/// The home screen: start, open or import a project, pick up a recent one, or begin from a template or sample. It only raises
/// events; the main window does the work. Showing it never closes the open project.
/// </summary>
public sealed class HomeView : UserControl
{
    private readonly StackPanel _recent = new() { Spacing = 4, MaxWidth = 770, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _back = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 9) };

    private readonly Button _tutorial;
    private readonly Button _new;

    /// <summary>New project, with the id of the chosen template (null: let the dialog suggest one).</summary>
    public event Action<string?>? NewRequested;
    public event Action? OpenRequested;
    public event Action? ImportRequested;
    public event Action? BackRequested;
    public event Action? TutorialRequested;
    public event Action<string>? ProjectRequested;
    public event Action<string>? SampleRequested;

    public HomeView(IReadOnlyList<string> samples)
    {
        Button Action(string text, string tip, bool accent, Action run)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(14, 9) };
            if (accent) b.Classes.Add("accent");
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => run();
            return b;
        }

        _back.Click += (_, _) => BackRequested?.Invoke();
        _tutorial = Action("Make Your First Game", "A guide that shows you every step, from an empty project to a finished game", false, () => TutorialRequested?.Invoke());
        _new = Action("New Project", "Start a new game (Ctrl+Shift+N)", true, () => NewRequested?.Invoke(null));
        var side = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(28, 32),
            Children =
            {
                new Border { Child = Logo.Make(120), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-20, -12, 0, 4) },
                new TextBlock { Text = "FRANKENSTEIN", FontSize = 22, FontWeight = FontWeight.SemiBold, LetterSpacing = 1.5 },
                new TextBlock { Text = "ENGINE", FontSize = 12, FontWeight = FontWeight.SemiBold, LetterSpacing = 6, Foreground = Tokens.Accent, Margin = new Thickness(1, -8, 0, 0) },
                new TextBlock { Text = EngineInfo.Tagline, Foreground = Tokens.Muted, Margin = new Thickness(0, 0, 0, 18) },
                _back,
                _new,
                _tutorial,
                Action("Open Project…", "Open a project that is already on this computer (Ctrl+O)", false, () => OpenRequested?.Invoke()),
                Action("Import Project…", $"Unpack a {ProjectPackage.Extension} file that someone sent you", false, () => ImportRequested?.Invoke()),
                new TextBlock { Text = $"Version {EngineInfo.Version}", FontFamily = Tokens.Mono, FontSize = 11, Foreground = Tokens.Muted, Margin = new Thickness(0, 18, 0, 0) },
                new TextBlock { Text = EngineInfo.Notice, FontSize = 11, Foreground = Tokens.Muted },
            },
        };

        var templates = new WrapPanel();
        foreach (var t in ProjectTemplates.All)
            templates.Children.Add(Tile(t.Name, t.Description, t.HowToPlay, () => NewRequested?.Invoke(t.Id)));

        var main = new StackPanel { Margin = new Thickness(32, 28), Spacing = 10, Children = { Heading("Recent projects"), _recent, Heading("Start from a template"), templates } };
        if (samples.Count > 0)
        {
            var list = new WrapPanel();
            foreach (var s in samples)
                list.Children.Add(Tile(Path.GetFileName(s), "Opens as your own copy, so you can change anything.", s, () => SampleRequested?.Invoke(s)));
            main.Children.Add(Heading("Sample projects"));
            main.Children.Add(list);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), Background = Tokens.Background };
        grid.Children.Add(new Border { Background = Tokens.BackgroundAlt, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 1, 0), Child = side });
        var scroll = new ScrollViewer { Content = main, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
    }

    /// <summary>The New Project button.</summary>
    public Control NewButton => _new;

    /// <summary>Updates the recent list and the "back to project" button.</summary>
    public void Refresh(IReadOnlyList<string> recent, string? openProject, bool tutorialStarted = false, bool tutorialShown = false)
    {
        _tutorial.Content = tutorialStarted ? "Continue Your First Game" : "Make Your First Game";
        // Someone new is better off with the guide, so it stands out until there is a project.
        var guide = recent.Count == 0 && !tutorialShown;
        _tutorial.Classes.Set("accent", guide);
        _new.Classes.Set("accent", !guide);
        _back.IsVisible = openProject is not null;
        _back.Content = $"← Back to {openProject}";
        _recent.Children.Clear();
        foreach (var path in recent)
        {
            var exists = File.Exists(path);
            var b = new Button
            {
                Classes = { "tile" }, IsEnabled = exists, Width = 770,
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = Path.GetFileNameWithoutExtension(path), FontWeight = FontWeight.Medium },
                        new TextBlock { Text = exists ? Path.GetDirectoryName(path) : path + " (missing)", Foreground = Tokens.Muted, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            Avalonia.Automation.AutomationProperties.SetName(b, Path.GetFileNameWithoutExtension(path));
            b.Click += (_, _) => ProjectRequested?.Invoke(path);
            _recent.Children.Add(b);
        }
        if (recent.Count == 0) _recent.Children.Add(new TextBlock { Text = "Projects you open appear here. New here? Press Make Your First Game.", Foreground = Tokens.Muted });
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) };

    private static Button Tile(string title, string text, string tip, Action run)
    {
        var b = new Button
        {
            Classes = { "tile" }, Width = 250, Height = 92, Margin = new Thickness(0, 0, 10, 10),
            Content = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = text, Foreground = Tokens.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => run();
        return b;
    }
}
