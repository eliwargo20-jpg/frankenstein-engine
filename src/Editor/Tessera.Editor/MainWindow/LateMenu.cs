using Avalonia.Controls;

namespace Tessera.Editor.MainWindow;

/// <summary>A menu that is filled each time it opens, so it is always up to date.</summary>
internal static class LateMenu
{
    public static MenuFlyout Create(Action<ItemCollection> fill)
    {
        // A menu that has no items when it is first shown stays empty on screen, whatever is added while it opens. So it starts with one.
        var menu = new MenuFlyout { Items = { new MenuItem { Header = "…" } } };
        menu.Opening += (_, _) => { menu.Items.Clear(); fill(menu.Items); };
        return menu;
    }
}
