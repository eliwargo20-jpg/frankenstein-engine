using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// <c>TesseraEditor --render-blocks &lt;project&gt; --out file.png [--script id]</c>: opens the Visual Scripts workspace for a
/// project in a window, renders it to a PNG and exits. Lets people and AI agents check how a block script looks without
/// driving the UI. Exit code 0 on success, 1 when the project or script cannot be loaded.
/// </summary>
public static class BlockSnapshot
{
    public sealed record Options(string Project, string Output, string? Script);

    public static Options? Parse(string[] args)
    {
        int i = Array.IndexOf(args, "--render-blocks");
        if (i < 0 || i + 1 >= args.Length) return null;
        string? Value(string name) => Array.IndexOf(args, name) is var k && k >= 0 && k + 1 < args.Length ? args[k + 1] : null;
        return new Options(args[i + 1], Value("--out") ?? "blocks.png", Value("--script"));
    }

    public static Window CreateWindow(Options options, Action<int> exit)
    {
        var workspace = new BlockWorkspace();
        var window = new Window { Width = 1500, Height = 900, Content = workspace, Title = "Tessera block snapshot" };
        var (project, issues) = ProjectLoader.Open(options.Project, createMissingMeta: false);
        if (project is null)
        {
            Console.Error.WriteLine(string.Join("\n", issues.Items.Select(i => i.ToString())));
            Dispatcher.UIThread.Post(() => exit(1));
            return window;
        }
        var scene = project.Scenes.FirstOrDefault() is { } info ? project.LoadScene(info.Id, new IssueList()) : null;
        var session = new EditorSession(project, scene ?? new Scene("Main"));
        workspace.Attach(session);
        if (options.Script is { } id && !workspace.OpenScriptById(id))
        {
            Console.Error.WriteLine($"No block script with id '{id}'. Scripts: {string.Join(", ", workspace.ScriptIds)}");
            Dispatcher.UIThread.Post(() => exit(1));
            return window;
        }
        window.Opened += async (_, _) =>
        {
            await Task.Delay(400);
            var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
            using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
            bmp.Render(workspace);
            bmp.Save(options.Output);
            Console.WriteLine($"Wrote {Path.GetFullPath(options.Output)} ({workspace.StatusText})");
            exit(0);
        };
        return window;
    }
}
