using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor.Hierarchy;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.UI;

namespace Tessera.Editor.UiDesigner;

/// <summary>
/// The UI Designer workspace: the elements to add on the left and the game screen in the middle. Elements are ordinary objects of the
/// scene, so the hierarchy and the Inspector next to it show them too.
/// </summary>
public sealed class UiWorkspace : UserControl
{
    /// <summary>Screens to try the layout on. No shape = the game window from the project settings.</summary>
    public static readonly IReadOnlyList<(string Name, float? Aspect)> Screens =
    [
        ("Game window", null), ("Widescreen 16:9", 16f / 9), ("Ultrawide 21:9", 21f / 9), ("Old monitor 4:3", 4f / 3),
        ("Tablet upright 3:4", 3f / 4), ("Phone sideways", 19.5f / 9), ("Phone upright", 9 / 19.5f),
    ];

    private static readonly string[] AnchorNames = ["Top Left", "Top", "Top Right", "Left", "Middle", "Right", "Bottom Left", "Bottom", "Bottom Right"];

    private readonly Button _anchor, _event;
    private readonly ToggleButton _width, _height;
    private readonly Button[] _anchors = new Button[9];
    private EditorSession? _session;
    private bool _updating;

    public UiCanvas Canvas { get; } = new();

    /// <summary>The user wants to say what happens when this object is used. The text is the block that starts it.</summary>
    public event Action<GameObject, string>? EventRequested;

    public UiWorkspace()
    {
        // ---- what can be added
        var list = new StackPanel { Margin = new Thickness(8, 0, 8, 12), Spacing = 4 };
        foreach (var template in UiTemplates.All)
        {
            var b = new Button { Content = template.Label, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, FontSize = 12, Padding = new Thickness(8, 5) };
            AutomationProperties.SetName(b, $"Add {template.Label}");
            ToolTip.SetTip(b, $"{template.Tip}.\nDrag it onto the screen, or click to add it.");
            ToolTip.SetPlacement(b, PlacementMode.Right);
            b.Click += (_, _) => { Canvas.Add(template); Canvas.Focus(); };
            MakeDraggable(b, template);
            list.Children.Add(b);
        }
        var title = new TextBlock { Text = "ADD TO SCREEN", Classes = { "panelTitle" } };
        DockPanel.SetDock(title, Dock.Top);
        var left = new Border
        {
            Classes = { "panel" }, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new DockPanel { Children = { title, new ScrollViewer { Content = list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } },
        };

        // ---- toolbar
        var screens = new ComboBox { ItemsSource = Screens.Select(s => s.Name).ToList(), SelectedIndex = 0, FontSize = 12, MinWidth = 130 };
        AutomationProperties.SetName(screens, "Screen shape");
        ToolTip.SetTip(screens, "Try the layout on another screen. This doesn't change the game.");
        screens.SelectionChanged += (_, _) => { if (screens.SelectedIndex >= 0) Canvas.PreviewAspect = Screens[screens.SelectedIndex].Aspect; };

        var grid = new UniformGrid { Columns = 3, Rows = 3 };
        for (int i = 0; i < 9; i++)
        {
            var anchor = (UiAnchor)i;
            var b = _anchors[i] = new Button { Content = new TextBlock { Text = "●", FontSize = 9 }, Width = 34, Height = 28, Margin = new Thickness(2), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(b, $"Attach to {AnchorNames[i]}");
            ToolTip.SetTip(b, AnchorNames[i]);
            b.Click += (_, _) => { _anchor!.Flyout?.Hide(); SetAnchor(anchor); };
            grid.Children.Add(b);
        }
        _anchor = Tool("Attach", "The corner, edge or middle that the element keeps its distance to when the screen has another shape");
        AutomationProperties.SetName(_anchor, "Attach to");
        _anchor.Flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 6, Children = { new TextBlock { Text = "Keep its distance to", FontSize = 12, Foreground = Tokens.Muted }, grid } },
        };
        _width = Toggle("Full Width", "Always as wide as the screen, or as the element it is in");
        _height = Toggle("Full Height", "Always as high as the screen, or as the element it is in");
        _width.IsCheckedChanged += (_, _) => SetStretch();
        _height.IsCheckedChanged += (_, _) => SetStretch();
        _event = Tool("When Clicked…", "");
        ToolTip.SetShowOnDisabled(_event, true);
        _event.Click += (_, _) => { if (Single() is { } e && EventOf(e) is { } hat) EventRequested?.Invoke(e.GameObject!, hat.Block); };
        var snap = Toggle("Snap", "Edges and middles stick to those of other elements. Holding Ctrl while dragging does the opposite.");
        snap.IsChecked = true;
        snap.IsCheckedChanged += (_, _) => Canvas.Snap = snap.IsChecked == true;
        var game = Toggle("Show Game", "Show the scene behind the elements");
        game.IsChecked = true;
        game.IsCheckedChanged += (_, _) => Canvas.ShowGame = game.IsChecked == true;
        var fit = Tool("Fit", "Show the whole screen (Home)");
        fit.Click += (_, _) => Canvas.Fit();
        var tools = new WrapPanel { Children = { screens, _anchor, _width, _height, _event, snap, game, fit } };
        foreach (var c in tools.Children) c.Margin = new Thickness(0, 2, 6, 2);
        var bar = new Border { Background = Tokens.Panel, BorderBrush = Tokens.Border, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 3), Child = new ScrollViewer { Content = tools, MaxHeight = 70 } }; // a narrow window must still have room for the screen
        DockPanel.SetDock(bar, Dock.Top);
        var help = new TextBlock
        {
            Text = "Drag to move, drag a square to resize (Shift keeps the shape). Arrow keys move a little. The wheel zooms, Space and drag moves the view.",
            FontSize = 11, Foreground = Tokens.Muted, Margin = new Thickness(10, 5), TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(help, help.Text);
        DockPanel.SetDock(help, Dock.Bottom);

        var center = new DockPanel { Children = { bar, help, Canvas } };
        Grid.SetColumn(center, 1);
        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*"), Children = { left, center } };
        UpdateTools();
    }

    private static Button Tool(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static ToggleButton Toggle(string label, string tip)
    {
        var b = new ToggleButton { Content = label, FontSize = 12, Padding = new Thickness(8, 4), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Starts a drag once the mouse has moved; until then it is an ordinary click.</summary>
    private static void MakeDraggable(Button b, ObjectTemplate template)
    {
        Point? press = null;
        b.AddHandler(PointerPressedEvent, (_, e) => press = e.GetCurrentPoint(b).Properties.IsLeftButtonPressed ? e.GetPosition(b) : null, RoutingStrategies.Tunnel);
        b.AddHandler(PointerReleasedEvent, (_, _) => press = null, RoutingStrategies.Tunnel);
        b.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (press is not { } from || e.GetPosition(b) is var at && Math.Abs(at.X - from.X) + Math.Abs(at.Y - from.Y) < 6) return;
            press = null;
            e.Pointer.Capture(null); // the button must not count this as a click
            var data = new DataObject();
            data.Set(UiCanvas.DragFormat, template);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
        }, RoutingStrategies.Tunnel);
    }

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.ObjectChanged -= OnChanged;
            _session.SelectionChanged -= OnSelection;
            _session.SceneStructureChanged -= UpdateTools;
        }
        _session = session;
        Canvas.Attach(session);
        if (session is not null)
        {
            session.ObjectChanged += OnChanged;
            session.SelectionChanged += OnSelection;
            session.SceneStructureChanged += UpdateTools;
        }
        UpdateTools();
    }

    private void OnChanged(GameObject? _, ChangeSource __) => UpdateTools();
    private void OnSelection(GameObject? _) => UpdateTools();

    private UiElement? Single() => _session?.Selection.Count == 1 ? _session.Selected?.GetComponent<UiElement>() : null;

    /// <summary>The event that belongs to a kind of element, or null when the player can't do anything with it.</summary>
    public static (string Block, string Label)? EventOf(UiElement e) => e switch
    {
        UiSlider => ("ui.whenChanged", "When Changed…"),
        UiTextBox => ("ui.whenEntered", "When Entered…"),
        UiButton or UiImage or UiPanel or UiGrid => ("ui.whenClicked", "When Clicked…"),
        _ => null,
    };

    private void UpdateTools()
    {
        var elements = Canvas.SelectedElements;
        bool any = elements.Count > 0;
        _updating = true;
        _anchor.IsEnabled = _width.IsEnabled = _height.IsEnabled = any;
        _anchor.Content = any && elements.All(e => e.Anchor == elements[0].Anchor) ? $"Attached: {AnchorNames[(int)elements[0].Anchor]}" : "Attach";
        for (int i = 0; i < 9; i++) _anchors[i].BorderBrush = any && elements.All(e => (int)e.Anchor == i) ? Tokens.Accent : Tokens.Border;
        _width.IsChecked = any && elements.All(UiEdits.StretchesX);
        _height.IsChecked = any && elements.All(UiEdits.StretchesY);
        _updating = false;
        var hat = Single() is { } one ? EventOf(one) : null;
        _event.IsEnabled = hat is not null;
        _event.Content = hat?.Label ?? "When Clicked…";
        ToolTip.SetTip(_event, hat is not null ? "Say with blocks what happens then"
            : Single() is not null ? "The player can't use this element. Blocks in the category \"User Interface\" change what it shows." : "Select one button, slider or other element first");
    }

    private void SetAnchor(UiAnchor anchor) => Change("Attach", (e, placed, container) => UiEdits.SetAnchor(e, placed, container, anchor));

    private void SetStretch()
    {
        if (_updating) return;
        bool width = _width.IsChecked == true, height = _height.IsChecked == true;
        Change("Stretch", (e, placed, container) => UiEdits.SetStretch(e, placed, container, width, height));
    }

    private void Change(string what, Action<UiElement, UiPlaced, UiRect> edit)
    {
        if (_session is null || Canvas.Layout is not { } layout || Canvas.SelectedElements is not { Count: > 0 } elements) return;
        _session.Execute($"{what} {(elements.Count == 1 ? elements[0].GameObject!.Name : $"{elements.Count} elements")}", () =>
        {
            foreach (var e in elements)
                if (layout.Find(e) is { } placed) edit(e, placed, UiEdits.Container(layout, placed));
        });
    }
}
