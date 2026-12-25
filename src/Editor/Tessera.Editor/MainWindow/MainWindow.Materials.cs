using Tessera.AssetManagement;
using Tessera.Debugging;
using Tessera.Editor.Materials;
using Tessera.Rendering3D;
using Tessera.Validation;

namespace Tessera.Editor.MainWindow;

/// <summary>Makes and opens materials, from the Assets tab and from the Inspector.</summary>
public partial class MainWindow
{
    /// <summary>Shows the material window. Tests replace it, because they can't wait for a window that blocks.</summary>
    internal Func<MaterialWindow, Task> ShowMaterialWindow { get; set; } = null!;
    /// <summary>Asks for the name of a new material.</summary>
    internal Func<string, Task<string?>> AskMaterialName { get; set; } = null!;

    private void SetupMaterials()
    {
        ShowMaterialWindow = w => w.ShowDialog(this);
        AskMaterialName = name => Dialogs.Prompt(this, "New material", "Name", name);
        Bottom.Assets.EditMaterialRequested += id => _ = EditMaterialAsync(id);
        Bottom.Assets.NewMaterialRequested += () => _ = NewMaterialAsync("Material", null);
        Inspector.EditMaterialRequested += id => _ = EditMaterialAsync(id);
        Inspector.NewMaterialRequested += (name, use) => _ = NewMaterialAsync(name, use);
    }

    internal async Task EditMaterialAsync(string id)
    {
        if (_session is not { } session) return;
        if (MaterialLibrary.Load(session.Project.RootPath, new IssueList()).Get(id) is not { } material)
        {
            await Dialogs.Ask(this, "Cannot open this material", "The file could not be read. Validate Project says what is wrong with it.", "OK");
            return;
        }
        var window = new MaterialWindow(session.Project, material);
        await ShowMaterialWindow(window);
        if (window.WasSaved && _session == session) Bottom.Assets.Refresh(rescan: true); // tells every view that shows it
    }

    /// <summary>Makes a material and opens it. <paramref name="use"/> puts it on something first.</summary>
    internal async Task NewMaterialAsync(string suggested, Action<string>? use)
    {
        if (_session is not { } session) return;
        var name = suggested;
        for (int i = 2; File.Exists(session.Project.FullPath($"{Material.Folder}/{name}{Material.FileExtension}")); i++) name = $"{suggested} {i}";
        if (await AskMaterialName(name) is not { } answer || _session != session) return;
        Material material;
        try { material = MaterialLibrary.Create(session.Project, answer); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Ask(this, "Cannot make this material", ex.Message, "OK");
            return;
        }
        Log.Info("assets", $"Made {material.RelativePath}.");
        session.Project.Assets.Refresh(new IssueList(), createMissingMeta: true);
        use?.Invoke(material.Id);
        Bottom.Assets.Refresh(rescan: true);
        Bottom.Assets.Show(material.Id);
        await EditMaterialAsync(material.Id);
    }
}
