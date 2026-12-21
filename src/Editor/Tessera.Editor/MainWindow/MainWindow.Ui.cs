using Tessera.AssetManagement;
using Tessera.EntityComponentSystem;
using Tessera.UI;

namespace Tessera.Editor.MainWindow;

/// <summary>Connects the UI Designer to the scene and the blocks.</summary>
public partial class MainWindow
{
    private readonly UiDesigner.UiWorkspace _uiWorkspace = new();

    private void SetupUiDesigner()
    {
        TabUi.Content = _uiWorkspace;
        _uiWorkspace.EventRequested += (obj, hat) =>
        {
            _blocks.ShowEventOf(obj, hat);
            Navigate(Destination.Logic);
        };
    }

    /// <summary>Names of the screen elements in the open scene, for block fields.</summary>
    private List<(string, string)> ElementNames() =>
        _session?.Scene.Objects.Where(o => o.GetComponent<UiElement>() is not null).Select(o => o.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).Select(n => (n, n)).ToList() ?? [];

    /// <summary>Names of the project's pictures, for block fields. Pictures that share a name are told apart by their id.</summary>
    private List<(string, string)> PictureNames() =>
        _session?.Project.Assets.Assets.Where(a => a.Type == AssetType.Texture).GroupBy(a => Path.GetFileNameWithoutExtension(a.FileName), StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Select(a => g.Count() == 1 ? (g.Key, g.Key) : (a.RelativePath, a.Id))).OrderBy(p => p.Item1, StringComparer.OrdinalIgnoreCase).ToList() ?? [];
}
