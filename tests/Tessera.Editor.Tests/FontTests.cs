using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Core;
using Tessera.Editor.AssetBrowser;
using Tessera.Editor.ProjectManager;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Validation;

namespace Tessera.Editor.Tests;

/// <summary>A font file in Assets: a sample of it, drawn like in the game.</summary>
public sealed class FontTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-font-" + Guid.NewGuid().ToString("N"));
    private readonly GameProject _project;

    public FontTests() { Directory.CreateDirectory(_dir); _project = ProjectCreator.Create(_dir, "Game", "blank"); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string YardFont()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "examples"))) at = at.Parent;
        return Path.Combine(at!.FullName, "examples", "CrystalYard", "Assets", "CrystalYard.ttf");
    }

    private string Import(byte[] data, string name)
    {
        Directory.CreateDirectory(_project.FullPath("Assets"));
        File.WriteAllBytes(_project.FullPath("Assets/" + name), data);
        _project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        return _project.Assets.GetByPath("Assets/" + name)!.Id;
    }

    /// <summary>Which pixels of the sample are light.</summary>
    private static bool[] Lit(Window w)
    {
        for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
        using var shot = w.CaptureRenderedFrame()!;
        using var b = shot.Lock();
        var lit = new bool[b.Size.Width * b.Size.Height];
        for (int i = 0; i < lit.Length; i++) lit[i] = System.Runtime.InteropServices.Marshal.ReadByte(b.Address, i / b.Size.Width * b.RowBytes + i % b.Size.Width * 4 + 1) > 128;
        return lit;
    }

    [AvaloniaFact]
    public void TheSample_IsDrawnInTheFont()
    {
        string own = Import(File.ReadAllBytes(YardFont()), "Yard.ttf"), broken = Import([1, 2, 3], "Broken.otf");
        bool[] Sample(string id)
        {
            var w = new Window { Width = 420, Height = 150, Content = new FontSample(_project, id) };
            w.Show();
            var lit = Lit(w);
            w.Close();
            return lit;
        }
        bool[] a = Sample(own), b = Sample(broken);
        Assert.InRange(a.Count(l => l), 1500, 30_000);
        Assert.InRange(b.Count(l => l), 1500, 30_000); // the built-in font instead
        Assert.True(a.Zip(b).Count(p => p.First != p.Second) > 1000);
        Assert.IsType<FileFont>(ProjectFonts.For(_project.Assets, new AssetRef(own)));
    }

    [AvaloniaFact]
    public void AssetDetails_ShowAFont_AndSayWhenItCannotBeUsed()
    {
        Import(File.ReadAllBytes(YardFont()), "Yard.ttf");
        Import([1, 2, 3], "Broken.otf");
        var session = new EditorSession(_project, _project.LoadScene(_project.Settings.StartupScene!, new IssueList())!);
        var view = new AssetBrowserView();
        var host = new Window { Width = 900, Height = 500, Content = view };
        host.Show();
        view.Attach(session);
        string Text(string file)
        {
            view.Show(_project.Assets.GetByPath("Assets/" + file)!.Id);
            for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
            return string.Join("\n", view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        }
        Assert.Contains("A font with 74 characters", Text("Yard.ttf"));
        Assert.Single(view.GetVisualDescendants().OfType<FontSample>());
        Assert.Contains("can't be used", Text("Broken.otf"));
        Assert.Empty(view.GetVisualDescendants().OfType<FontSample>());
        host.Close();
    }
}
