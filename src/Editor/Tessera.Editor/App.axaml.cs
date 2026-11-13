using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Tessera.Editor;

public partial class App : Application
{
    /// <summary>Project passed on the command line (opened at startup), if any.</summary>
    public static string? StartupProject { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow.MainWindow(StartupProject);
        base.OnFrameworkInitializationCompleted();
    }
}
