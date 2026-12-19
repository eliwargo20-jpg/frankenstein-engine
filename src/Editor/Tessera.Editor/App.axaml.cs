using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Tessera.Editor;

public partial class App : Application
{
    /// <summary>Project passed on the command line (opened at startup), if any.</summary>
    public static string? StartupProject { get; set; }

    /// <summary>Set by <c>--render-blocks</c>: render the block workspace to a PNG and exit.</summary>
    public static VisualScriptEditor.BlockSnapshot.Options? Snapshot { get; set; }

    public override void Initialize()
    {
        // Before loading the XAML, whose styles refer to these by key.
        foreach (var (key, brush) in Tokens.Resources) Resources[key] = brush;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = Snapshot is { } snap
                ? VisualScriptEditor.BlockSnapshot.CreateWindow(snap, code => desktop.Shutdown(code))
                : new MainWindow.MainWindow(StartupProject);
        base.OnFrameworkInitializationCompleted();
    }
}
