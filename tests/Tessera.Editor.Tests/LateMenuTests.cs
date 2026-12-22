using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor.Effects;
using Tessera.Particles;
using Tessera.Projects;

namespace Tessera.Editor.Tests;

/// <summary>Menus that are filled when they open really show their items, also the first time.</summary>
public sealed class LateMenuTests
{
    private static int ItemsOnScreen(Button button)
    {
        var menu = (MenuFlyout)button.Flyout!;
        menu.ShowAt(button);
        for (int i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); ((Control)button.GetVisualRoot()!).UpdateLayout(); }
        var popup = (Popup)typeof(PopupFlyoutBase).GetProperty("Popup", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(menu)!;
        int shown = ((MenuFlyoutPresenter)popup.Child!).GetRealizedContainers().Count(c => c.Bounds.Height > 0);
        menu.Hide();
        Dispatcher.UIThread.RunJobs();
        return shown;
    }

    [AvaloniaFact]
    public void ItsItemsAreShown_AsTheyAreEachTime()
    {
        int opened = 0;
        var button = new Button { Flyout = MainWindow.LateMenu.Create(items => { opened++; for (int i = 0; i <= opened; i++) items.Add(new MenuItem { Header = $"{i}" }); }) };
        var window = new Window { Width = 400, Height = 300, Content = button };
        window.Show();
        Assert.Equal(2, ItemsOnScreen(button));
        Assert.Equal(3, ItemsOnScreen(button));
        window.Close();
    }

    [AvaloniaFact]
    public void TheAddButtonsOfEffects_ShowTheirChoices()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fe-late-" + Guid.NewGuid().ToString("N"));
        var store = new EffectStore();
        store.Attach(ProjectCreator.Create(dir, "Game", "blank"));
        var id = store.Add(ParticlePresets.All.First(p => p.Id == "fire").Build())!.Id;
        var settings = new EffectModulesView(store);
        var connect = new EffectConnectView(store);
        settings.Show(id);
        connect.Show(id, "");
        var window = new Window { Width = 1400, Height = 1000, Content = new Grid { ColumnDefinitions = new ColumnDefinitions("500,*"), Children = { settings, connect } } };
        Grid.SetColumn(connect, 1);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        foreach (var name in new[] { "Add Control", "Add Layer", "Add Piece" })
            Assert.True(ItemsOnScreen(window.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == name)) > 1, $"'{name}' opens an empty menu.");
        window.Close();
        Directory.Delete(dir, true);
    }
}
