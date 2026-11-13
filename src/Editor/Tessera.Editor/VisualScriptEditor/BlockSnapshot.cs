using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tessera.Editor.CodeEditor;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Validation;

namespace Tessera.Editor.VisualScriptEditor;

/// <summary>
/// Renders an editor workspace to a PNG and exits, so people and AI agents can check how scripts look without driving the UI:
/// <list type="bullet">
/// <item><c>TesseraEditor --render-blocks &lt;project&gt; --out file.png [--script id]</c>: the Visual Scripts workspace.</item>
/// <item><c>TesseraEditor --render-code &lt;project&gt; --out file.png [--file Scripts/X.cs]</c>: the Code workspace with
/// compiler errors (nothing is run).</item>
/// </list>
/// Exit code 0 on success, 1 when the project, script or file cannot be found.
/// </summary>
public static class BlockSnapshot
{
    public sealed record Options(string Workspace, string Project, string Output, string? Item);

    public static Options? Parse(string[] args)
    {
        string? Value(string name) => Array.IndexOf(args, name) is var k && k >= 0 && k + 1 < args.Length ? args[k + 1] : null;
        if (Value("--render-blocks") is { } blocks) return new Options("blocks", blocks, Value("--out") ?? "blocks.png", Value("--script"));
        if (Value("--render-code") is { } code) return new Options("code", code, Value("--out") ?? "code.png", Value("--file"));
        return null;
    }

    public static Window CreateWindow(Options options, Action<int> exit)
    {
        var window = new Window { Width = 1500, Height = 900, Title = "Tessera snapshot" };
        void Fail(string message)
        {
            Console.Error.WriteLine(message);
            Dispatcher.UIThread.Post(() => exit(1));
        }
        var (project, issues) = ProjectLoader.Open(options.Project, createMissingMeta: false);
        if (project is null) { Fail(string.Join("\n", issues.Items.Select(i => i.ToString()))); return window; }
        var scene = project.Scenes.FirstOrDefault() is { } info ? project.LoadScene(info.Id, new IssueList()) : null;
        var session = new EditorSession(project, scene ?? new Scene("Main"));

        Control content;
        Func<string> status;
        if (options.Workspace == "code")
        {
            var code = new CodeWorkspace();
            code.Attach(session);
            if (options.Item is { } file && !code.OpenFileByPath(file)) { Fail($"No script '{file}'. Scripts: {string.Join(", ", code.FileNames)}"); return window; }
            content = code;
            status = () => code.StatusText;
        }
        else
        {
            var blocks = new BlockWorkspace();
            blocks.Attach(session);
            if (options.Item is { } id && !blocks.OpenScriptById(id)) { Fail($"No block script with id '{id}'. Scripts: {string.Join(", ", blocks.ScriptIds)}"); return window; }
            content = blocks;
            status = () => blocks.StatusText;
        }
        window.Content = content;
        window.Opened += async (_, _) =>
        {
            await Task.Delay(options.Workspace == "code" ? 2500 : 400); // the code view compiles in the background first
            var size = new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height);
            using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
            bmp.Render(content);
            bmp.Save(options.Output);
            Console.WriteLine($"Wrote {Path.GetFullPath(options.Output)} ({status()})");
            exit(0);
        };
        return window;
    }
}
