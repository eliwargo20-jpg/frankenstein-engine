using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tessera.Editor.Tutorial;

/// <summary>
/// Says what to do next in the tutorial. It is a bar under the toolbar, not a window over the editor, so it never covers what
/// it talks about. It only shows a <see cref="TutorialProgress"/>; the main window decides what its buttons do.
/// </summary>
public sealed class TutorialBar : Border
{
    private readonly TextBlock _part = new() { FontSize = 11, Foreground = Tokens.Muted };
    private readonly TextBlock _finished = new() { FontSize = 11, Foreground = Tokens.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = FirstGameTutorial.StepCount, Height = 4, MinWidth = 0, Margin = new Thickness(0, 5, 0, 5) };
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button _open, _folder, _leave;

    public event Action? OpenRequested;
    public event Action? FolderRequested;
    public event Action? LeaveRequested;

    public TutorialBar()
    {
        IsVisible = false;
        Background = Tokens.Elevated;
        BorderBrush = Tokens.Accent;
        BorderThickness = new Thickness(0, 0, 0, 1);
        Padding = new Thickness(14, 10);
        _open = Make("Open My Game", "Opens the project you started in the tutorial", () => OpenRequested?.Invoke());
        _open.Classes.Add("accent");
        _folder = Make("Show My Game", "Opens the folder with the finished game", () => FolderRequested?.Invoke());
        _folder.Classes.Add("accent");
        _leave = Make("Leave Tutorial", "Hides this guide. Your game stays, and you can go on from the home screen or the Help menu.", () => LeaveRequested?.Invoke());
        AutomationProperties.SetLiveSetting(_text, AutomationLiveSetting.Polite); // screen readers read each new step
        AutomationProperties.SetName(_bar, "Tutorial progress");

        var where = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _part, _bar, _finished } };
        var what = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0), Children = { _title, _text } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _open, _folder, _leave } };
        Grid.SetColumn(what, 1);
        Grid.SetColumn(buttons, 2);
        MinHeight = 76; // two lines of text, so the editor below doesn't move with most steps
        Child = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*,Auto"), Children = { where, what, buttons } };
    }

    private static Button Make(string text, string tip, Action run)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 6), FontSize = 12 };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => run();
        return b;
    }

    public string Title => _title.Text ?? "";
    public string Text => _text.Text ?? "";

    /// <param name="canOpen">The tutorial's project exists but isn't open.</param>
    public void Show(TutorialProgress p, bool canOpen)
    {
        _part.Text = p.Hint is null ? p.Part : $"{p.Part.Split(':')[0]}  ·  step {p.Step + 1} of {FirstGameTutorial.StepCount}";
        ToolTip.SetTip(_part, p.Part);
        _bar.Value = p.Step;
        _finished.Text = p.Finished is null ? "Take your time" : $"✓ {p.Finished}";
        _title.Text = p.Title;
        _text.Text = p.Hint?.Text ?? "The arrow keys, the coins and the score are all your own blocks. Change anything you like, or share the folder of your game with a friend.";
        _open.IsVisible = canOpen;
        _folder.IsVisible = p.Hint is null;
        _leave.Content = p.Hint is null ? "Done" : "Leave Tutorial";
        IsVisible = true;
    }
}
