using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Editor.Effects;
using Tessera.Editor.MainWindow;
using Tessera.Editor.ProjectManager;
using Tessera.EntityComponentSystem;
using Tessera.Gameplay;
using Tessera.Particles;
using Tessera.Physics2D;
using AvColor = Avalonia.Media.Color;
using TsColor = Tessera.Core.Color;

namespace Tessera.Editor.Inspector;

/// <summary>
/// Shows and edits the selected object: name, active flag, tag, parent, and every component's properties. Editors are
/// generated from <see cref="ComponentRegistry"/> metadata, so custom components get an inspector automatically.
/// With several objects selected it shows what they have in common; a change applies to all of them, and fields whose values
/// differ stay empty until something is entered.
/// </summary>
public sealed partial class InspectorPanel : UserControl
{
    private readonly StackPanel _content = new() { Spacing = 0 };
    private EditorSession? _session;
    private TextBox? _nameBox;

    public InspectorPanel()
    {
        var title = new TextBlock { Text = "INSPECTOR", Classes = { "panelTitle" } };
        var scroll = new ScrollViewer { Content = _content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var dock = new DockPanel();
        DockPanel.SetDock(title, Dock.Top);
        dock.Children.Add(title);
        dock.Children.Add(scroll);
        Content = dock;
        Rebuild();
    }

    /// <summary>The project's effects, for particle systems.</summary>
    public EffectStore? Effects
    {
        get => _effects;
        set
        {
            _effects = value;
            _effectModules = value is null ? null : new EffectModulesView(value);
            if (_effectModules is not null) _effectModules.OpenRequested += id => EditEffectRequested?.Invoke(id);
        }
    }

    private EffectStore? _effects;
    private EffectModulesView? _effectModules;
    /// <summary>The user wants to open an effect in the Effects workspace.</summary>
    public event Action<string>? EditEffectRequested;

    /// <summary>The user wants to open the Animation workspace, with this clip if there is one.</summary>
    public event Action<string?>? EditAnimationRequested;

    /// <summary>The user wants to change this material.</summary>
    public event Action<string>? EditMaterialRequested;

    /// <summary>The user wants a new material: a name to suggest, and what puts it on the selected objects.</summary>
    public event Action<string, Action<string>>? NewMaterialRequested;

    /// <summary>The choice of a material with a button that opens it, or makes one when there is none yet.</summary>
    private Control WithMaterialButton(ComboBox choice, string? id, string objectName, Action<string> use)
    {
        var button = new Button { Content = id is null ? "New…" : "Edit…", FontSize = 12, Padding = new Thickness(8, 2), Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(button, id is null ? "Makes a material for this: its color, its picture and how much it shines" : "Changes this material, everywhere it is used");
        button.Click += (_, _) => { if (id is null) NewMaterialRequested?.Invoke(objectName, use); else EditMaterialRequested?.Invoke(id); };
        DockPanel.SetDock(button, Dock.Right);
        return new DockPanel { Children = { button, choice } };
    }

    private void AddAnimationTools(StackPanel stack, Tessera.Animation.SpriteAnimator animator)
    {
        bool has = _session!.Project.Assets.Get(animator.Clip.Id) is not null;
        var open = new Button { Content = has ? "Open in Animation" : "Make an Animation", FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
        ToolTip.SetTip(open, has ? "Shows this animation in the Animation workspace, where you can change it" : "Opens the Animation workspace. Make an animation there, then press Use on Object.");
        open.Click += (_, _) => EditAnimationRequested?.Invoke(has ? animator.Clip.Id : null);
        stack.Children.Add(open);
    }

    private string _previewPart = "";

    /// <summary>Plays animations of models in the scene view.</summary>
    public SceneEditor.AnimationPreview? Preview { get; set; }

    /// <summary>The model on an object, or null when it has none or its file can't be read.</summary>
    private Tessera.Rendering3D.Mesh? ModelOf(GameObject? o) =>
        o?.GetComponent<Tessera.Rendering3D.MeshRenderer>() is { Model.IsEmpty: false } r ? Tessera.Rendering3D.MeshLibrary.Shared(_session!.Project.Assets).Get(_session.Project.Assets, r.Model.Id) : null;

    /// <summary>For 3D models that can move: what animations there are, and buttons to see them or to use them.</summary>
    private void AddModelTools(StackPanel stack, GameObject o, Component comp)
    {
        void Say(string text) => stack.Children.Add(new TextBlock { Text = text, Foreground = WarningBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        var rig = ModelOf(o)?.Rig;
        if (comp is Tessera.Rendering3D.MeshRenderer)
        {
            if (rig is null || o.GetComponent<Tessera.Animation.ModelAnimator>() is not null) return;
            var add = new Button { Content = "Play its Animations", FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            ToolTip.SetTip(add, $"Adds a ModelAnimator. This model has: {string.Join(", ", rig.Animations.Select(a => a.Name))}");
            add.Click += (_, _) => _session!.Execute("Add ModelAnimator", () => o.AddComponent(new Tessera.Animation.ModelAnimator()), structural: true);
            stack.Children.Add(add);
            return;
        }
        if (comp is not Tessera.Animation.ModelAnimator animator) return;
        if (o.GetComponent<Tessera.Rendering3D.MeshRenderer>() is not { Model.IsEmpty: false }) { Say("⚠ Needs a 3D model: choose one under Model in a MeshRenderer on this object."); return; }
        if (rig is null) { Say("⚠ This model has no animations. Choose one that has some, such as an animated character in a .glb file."); return; }
        if (Preview is not { } preview) return;
        var names = rig.Animations.Select(a => a.Name).ToList();
        bool playing = preview.Animator == animator;
        var choice = new ComboBox { ItemsSource = names, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        choice.SelectedItem = (playing ? animator.CurrentClipId : rig.Find(animator.Animation)?.Name) ?? names[0];
        AutomationProperties.SetName(choice, "Animation to look at");
        var on = BodyPartChoice(rig, "(the whole body)", _previewPart, name =>
        {
            _previewPart = name;
            if (preview.Animator == animator) Begin();
        });
        if (on.SelectedIndex > rig.BodyParts.Count) { _previewPart = ""; on.SelectedIndex = 0; }
        AutomationProperties.SetName(on, "Body part to look at");
        void Begin() { if (choice.SelectedItem is string n) preview.Play(animator, n, _previewPart); }
        var play = new Button { FontSize = 12, Padding = new Thickness(8, 2), Margin = new Thickness(6, 0, 0, 0) };
        void Show()
        {
            bool runs = preview.Animator == animator;
            play.Content = runs ? "Stop" : "Play";
            ToolTip.SetTip(play, runs ? "Stops the preview" : "Shows this animation in the scene view. Nothing in the scene changes.");
        }
        play.Click += (_, _) => { if (preview.Animator == animator) preview.Stop(); else Begin(); };
        choice.SelectionChanged += (_, _) => { if (preview.Animator == animator) Begin(); };
        play.AttachedToVisualTree += (_, _) => { preview.Changed += Show; Show(); };
        play.DetachedFromVisualTree += (_, _) => preview.Changed -= Show;
        Show();
        DockPanel.SetDock(play, Dock.Right);
        var grid = Grid2();
        AddRow(grid, 0, "Preview", new DockPanel { Children = { play, choice } }, "Shows an animation in the scene view without starting the game");
        AddRow(grid, 1, "Preview on", on, "Plays it on one body part only, while the rest does what it starts with. In a game, the block \"play animation … on …\" does this.");
        stack.Children.Add(grid);
    }

    /// <summary>The body parts of a model. The first entry stands for none.</summary>
    private static ComboBox BodyPartChoice(Tessera.Rendering3D.ModelRig rig, string none, string? current, Action<string> set)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, PlaceholderText = Mixed };
        combo.Items.Add(none);
        foreach (var name in rig.BodyParts) combo.Items.Add(name);
        var known = current is null ? null : rig.BodyParts.FirstOrDefault(n => string.Equals(n, current, StringComparison.OrdinalIgnoreCase));
        combo.SelectedIndex = current is null ? -1 : current.Length == 0 ? 0 : known is not null ? rig.BodyParts.ToList().IndexOf(known) + 1 : combo.Items.Add($"(missing: {current})");
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0 && combo.SelectedIndex <= rig.BodyParts.Count) set(combo.SelectedIndex == 0 ? "" : rig.BodyParts[combo.SelectedIndex - 1]); };
        return combo;
    }

    /// <summary>A box to tick for each part of a model, instead of a text with the names of the hidden ones.</summary>
    private static Control PartChoice(Tessera.Rendering3D.Mesh mesh, IReadOnlyList<Tessera.Rendering3D.MeshRenderer> renderers, Action<string, bool> show)
    {
        var list = new StackPanel();
        foreach (var name in mesh.PartNames.Concat(renderers.SelectMany(r => r.HiddenNames)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool Hidden() => renderers[0].IsPartHidden(name);
            bool exists = mesh.PartNames.Contains(name, StringComparer.OrdinalIgnoreCase);
            var box = new CheckBox { Content = new TextBlock { Text = exists ? name : $"{name} (missing)" }, FontSize = 12, MinHeight = 24, Padding = new Thickness(6, 0), IsChecked = renderers.All(r => r.IsPartHidden(name) == Hidden()) ? !Hidden() : null };
            ToolTip.SetTip(box, exists ? "Off = this part of the model is not drawn" : "The model has no part with this name. Tick it to forget it.");
            box.IsCheckedChanged += (_, _) => { if (box.IsChecked is { } on) show(name, on); };
            list.Children.Add(box);
        }
        return new ScrollViewer { Content = list, MaxHeight = 220 };
    }

    /// <summary>The names of a model's animations instead of a text field.</summary>
    private ComboBox AnimationChoice(Tessera.Rendering3D.ModelRig rig, string? current, Action<string> set)
    {
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, PlaceholderText = Mixed };
        combo.Items.Add($"(the first one: {rig.Animations[0].Name})");
        foreach (var a in rig.Animations) combo.Items.Add(a.Name);
        int at = current is null ? -1 : current.Length == 0 ? 0 : rig.Find(current) is { } found ? rig.Animations.ToList().IndexOf(found) + 1 : combo.Items.Add($"(missing: {current})");
        combo.SelectedIndex = at;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0 && combo.SelectedIndex <= rig.Animations.Count) set(combo.SelectedIndex == 0 ? "" : rig.Animations[combo.SelectedIndex - 1].Name); };
        return combo;
    }

    /// <summary>The controls of the effect with the values of these objects. Only when all of them play the same effect.</summary>
    private void AddEffectControls(StackPanel stack, IReadOnlyList<ParticleSystem2D> systems)
    {
        if (_effects?.Get(systems[0].Effect.Id) is not { Controls.Count: > 0 } effect || systems.Any(x => x.Effect != systems[0].Effect)) return;
        var s = _session!;
        stack.Children.Add(new TextBlock { Text = $"Controls of {effect.Name}", FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
        stack.Children.Add(new TextBlock { Text = systems.Count == 1 ? "Only for this object." : $"For these {systems.Count} objects. Changing one gives it to all of them.", Classes = { "muted" }, FontSize = 11 });
        var grid = Grid2();
        int row = 0;
        foreach (var control in effect.Controls)
        {
            var id = control.Id;
            void Change(string what, Func<EffectValues, EffectValues> to, string? key = null) =>
                s.Execute(what, () => { foreach (var x in systems) x.Controls = to(x.Controls); }, ChangeSource.Inspector, key);
            var reset = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Restart, 11), Padding = new Thickness(4), Margin = new Thickness(4, 0, 0, 0) };
            void ShowReset() => reset.IsEnabled = systems.Any(x => x.Controls.Get(id) is not null);
            var field = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void ShowEditor() => field.Content = EffectControlEditor.Make(control, () => control.Accept(systems[0].Controls.Get(id)) ?? control.Value, v =>
            {
                Change($"Change {control.Name}", c => c.With(id, v), $"{string.Join(",", systems.Select(x => x.Id))}.controls.{id}");
                ShowReset();
            });
            AutomationProperties.SetName(reset, $"Reset {control.Name}");
            ToolTip.SetTip(reset, $"Use the value of the effect again ({control.Value})");
            reset.Click += (_, _) => { Change($"Reset {control.Name}", c => c.Without(id)); ShowEditor(); ShowReset(); };
            DockPanel.SetDock(reset, Dock.Right);
            ShowEditor();
            ShowReset();
            AddRow(grid, row++, control.Name, new DockPanel { Children = { reset, field } }, control.Help);
        }
        stack.Children.Add(grid);
    }

    /// <summary>For particle systems: buttons to make or open an effect, and the modules of the chosen one.</summary>
    private void AddEffectTools(StackPanel stack, GameObject obj, Component comp)
    {
        var s = _session!;
        if (_effects is null || _effectModules is null) return;
        if (comp is ParticleEmitter2D old)
        {
            var convert = new Button { Content = "Change to Particle System", FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            ToolTip.SetTip(convert, "Makes an effect that looks like this emitter. It has many more settings. Blocks and scripts that use this emitter must be changed by hand.");
            convert.Click += (_, _) =>
            {
                if (_effects.Add([ParticleEffect.FromEmitter(old, obj.Name)]) is not { } made) return;
                s.Execute("Change to Particle System", () =>
                {
                    obj.RemoveComponent(old);
                    obj.AddComponent(new ParticleSystem2D { Effect = new AssetRef(made.Id), PlayOnStart = old.PlayOnStart, Layer = old.Layer, Order = old.Order });
                }, structural: true);
            };
            stack.Children.Add(convert);
            return;
        }
        if (comp is not ParticleSystem2D system) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        var menu = new MenuFlyout();
        foreach (var category in ParticlePresets.Categories)
        {
            var group = new MenuItem { Header = category };
            foreach (var preset in ParticlePresets.All.Where(p => p.Category == category))
            {
                var item = new MenuItem { Header = preset.Name };
                ToolTip.SetTip(item, preset.Description);
                item.Click += (_, _) =>
                {
                    if (_effects.Add(preset.Build(), preset.Name) is { } made) s.Execute("New effect", () => system.Effect = new AssetRef(made.Id), structural: true);
                };
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }
        var create = new Button { Content = "New Effect", FontSize = 12, Flyout = menu };
        ToolTip.SetTip(create, "Makes an effect from a preset for this object");
        row.Children.Add(create);
        stack.Children.Add(row);
        if (_effects.Get(system.Effect.Id) is not { } effect) return;
        var open = new Button { Content = "Open in Effects", FontSize = 12 };
        ToolTip.SetTip(open, "Shows this effect alone, with a preview you can pause and slow down");
        open.Click += (_, _) => EditEffectRequested?.Invoke(effect.Id);
        row.Children.Add(open);
        stack.Children.Add(new TextBlock
        {
            Text = $"Settings of the effect '{effect.Name}'. They change every object that uses it, and have their own undo in the Effects workspace.",
            Classes = { "muted" }, FontSize = 11, TextWrapping = TextWrapping.Wrap,
        });
        if (_effectModules.Parent is not null) return; // a second particle system on this object: edit that one in the workspace
        _effectModules.Show(effect.Id);
        _effectModules.Margin = new Thickness(-12, 0);
        stack.Children.Add(_effectModules);
    }

    public void Attach(EditorSession? session)
    {
        if (_session is not null)
        {
            _session.SelectionChanged -= OnSelectionChanged;
            _session.ObjectChanged -= OnObjectChanged;
            _session.SceneStructureChanged -= Rebuild;
        }
        _session = session;
        if (session is not null)
        {
            session.SelectionChanged += OnSelectionChanged;
            session.ObjectChanged += OnObjectChanged;
            session.SceneStructureChanged += Rebuild;
        }
        Rebuild();
    }

    /// <summary>Commits the text box that has the keyboard, if any.</summary>
    private static Action? _pending;

    /// <summary>Applies what is being typed right now. Call before saving or playing, or that text would be left out.</summary>
    public static void CommitPendingEdit() => _pending?.Invoke();

    /// <summary>Focuses and selects the name field (F2 / Rename).</summary>
    public void FocusName()
    {
        _nameBox?.Focus();
        _nameBox?.SelectAll();
    }

    private void OnSelectionChanged(GameObject? _) => Rebuild();

    private void OnObjectChanged(GameObject? obj, ChangeSource source)
    {
        // Don't rebuild while the user types into the inspector itself (it would steal focus).
        // Tile painting sends many small edits; the viewport asks for one refresh when the stroke ends.
        if (source != ChangeSource.Inspector && source != ChangeSource.TilePaint) Rebuild();
    }

    public void Rebuild()
    {
        _content.Children.Clear();
        (_effectModules?.Parent as Panel)?.Children.Remove(_effectModules);
        _effectModules?.Show(null);
        _pending = null;
        _nameBox = null;
        var obj = _session?.Selected;
        if (_session is null || obj is null || obj.Scene is null)
        {
            _content.Children.Add(new TextBlock
            {
                Text = _session is null ? "Open a project to begin." : "Select an object in the Hierarchy or the Scene view to edit it.",
                Classes = { "muted" }, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var all = _session.Selection.Where(o => o.Scene is not null).ToList();
        if (all.Count > 1) { BuildShared(obj, all); return; }

        _content.Children.Add(BuildObjectHeader(obj));
        if (obj.Prefab is not null) _content.Children.Add(BuildPrefabBar(obj));
        foreach (var comp in obj.Components.ToList()) _content.Children.Add(BuildComponentCard([obj], [comp]));
        _content.Children.Add(AddComponentButton([obj]));
    }

    /// <summary>Shows which prefab a copy comes from, how many of its own changes it has, and Apply / Revert / Unlink.</summary>
    private Control BuildPrefabBar(GameObject obj)
    {
        var session = _session!;
        var panel = new StackPanel { Spacing = 6 };
        var card = new Border { Classes = { "card" }, BorderBrush = Tokens.Accent, Child = panel };
        Button Make(string label, string tip, Action action, bool enabled = true)
        {
            var b = new Button { Content = label, FontSize = 12, Padding = new Thickness(10, 2), IsEnabled = enabled };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => action();
            return b;
        }
        if (session.PrefabOf(obj) is not var (prefab, root))
        {
            panel.Children.Add(new TextBlock { Text = "◆ Copy of a missing prefab", FontWeight = FontWeight.SemiBold, Foreground = Tokens.Warning });
            panel.Children.Add(new TextBlock { Text = "Its prefab file was deleted or cannot be read. The objects keep their data.", Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(Make("Unlink", "Make these ordinary objects.", () => session.UnlinkFromPrefab(obj)));
            return card;
        }
        var changes = Tessera.Prefabs.PrefabSync.CountChanges(session.Scene, root);
        panel.Children.Add(new TextBlock
        {
            Text = $"◆ Prefab: {prefab.Name}" + (root == obj ? "" : $"  (part of {root.Name})"),
            FontWeight = FontWeight.SemiBold, Foreground = Tokens.Accent, TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = changes == 0 ? "Same as the prefab. Change the prefab and every copy changes."
                 : $"{changes} change{(changes == 1 ? "" : "s")} of its own (kept when the prefab changes).",
            Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new WrapPanel
        {
            Children =
            {
                Make("Apply to Prefab", "Save this copy's changes into the prefab, so every copy gets them.", () => session.ApplyToPrefab(obj), changes > 0),
                Spaced(Make("Revert", "Throw away this copy's own changes so it matches the prefab.", () => session.RevertToPrefab(obj), changes > 0)),
                Spaced(Make("Unlink", "Make this copy ordinary objects that no longer follow the prefab.", () => session.UnlinkFromPrefab(obj))),
            },
        });
        return card;
    }

    private static Control Spaced(Control c) { c.Margin = new Thickness(6, 0, 0, 0); return c; }

    // ------------------------------------------------------------------------------------------------- several objects

    private const string Mixed = "different values";

    private void BuildShared(GameObject shown, List<GameObject> all)
    {
        _content.Children.Add(BuildSharedHeader(all));
        // A component is shared when every object has one of its type. Of several of a type, the first belong together, and so on.
        var leftOut = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var comp in shown.Components.ToList())
        {
            int number = shown.Components.Where(c => c.GetType() == comp.GetType()).ToList().IndexOf(comp);
            var same = all.Select(o => o.Components.Where(c => c.GetType() == comp.GetType()).ElementAtOrDefault(number)).OfType<Component>().ToList();
            if (same.Count == all.Count && comp is not Scripting.MissingComponent) _content.Children.Add(BuildComponentCard(all, [comp, .. same.Where(c => c != comp)]));
        }
        foreach (var name in all.SelectMany(o => o.Components).Select(c => c.TypeName).Distinct())
            if (all.Any(o => o.Components.All(c => c.TypeName != name))) leftOut.Add(name);
        if (leftOut.Count > 0)
            _content.Children.Add(new TextBlock
            {
                Text = $"Only some of these objects have: {string.Join(", ", leftOut)}.", Classes = { "muted" }, FontSize = 12,
                Margin = new Thickness(12, 8), TextWrapping = TextWrapping.Wrap,
            });
        _content.Children.Add(AddComponentButton(all));
    }

    private Control BuildSharedHeader(List<GameObject> all)
    {
        var s = _session!;
        var grid = Grid2();
        int row = 0;
        var active = new CheckBox { IsChecked = all.All(o => o.Active == all[0].Active) ? all[0].Active : null, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(active, "Active: inactive objects and their children are not updated or drawn.");
        active.IsCheckedChanged += (_, _) => s.Execute($"Toggle {all.Count} objects", () => { foreach (var o in all) o.Active = active.IsChecked == true; }, ChangeSource.Inspector);
        var title = new TextBlock { Text = $"{all.Count} objects selected", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(title, string.Join("\n", all.Take(20).Select(o => o.Name)) + (all.Count > 20 ? "\n…" : ""));
        AddRow(grid, row++, "Active", new StackPanel { Orientation = Orientation.Horizontal, Children = { active, title } }, "Changes here apply to every selected object.");

        var sameTag = all.All(o => o.Tag == all[0].Tag);
        var tag = new TextBox { Text = sameTag ? all[0].Tag : "", Classes = { "field" }, Watermark = sameTag ? "e.g. Player, Enemy" : Mixed };
        Commit(tag, text => s.Execute($"Tag {all.Count} objects", () => { foreach (var o in all) o.Tag = text.Trim(); }, ChangeSource.Inspector, "tag:" + string.Join(",", all.Select(o => o.Id))));
        AddRow(grid, row, "Tag", tag, "Free-form tag used to find groups of objects.");
        return new Border { Classes = { "card" }, Child = grid };
    }

    private Control AddComponentButton(IReadOnlyList<GameObject> objects)
    {
        var s = _session!;
        bool CanAdd(GameObject o, ComponentDescriptor d) => d.AllowMultiple || o.Components.All(c => c.GetType() != d.ClrType);

        var add = new Button { Content = "Add Component", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 8, 8, 16) };
        var menu = new MenuFlyout();
        foreach (var group in ComponentRegistry.Default.All.GroupBy(d => d.Category))
        {
            var cat = new MenuItem { Header = group.Key };
            foreach (var d in group)
            {
                var mi = new MenuItem { Header = d.Name, IsEnabled = objects.Any(o => CanAdd(o, d)) };
                ToolTip.SetTip(mi, d.Description);
                mi.Click += (_, _) => s.Execute($"Add {d.Name}", () =>
                {
                    foreach (var o in objects.Where(o => CanAdd(o, d))) o.AddComponent(d.Create());
                }, structural: true);
                cat.Items.Add(mi);
            }
            menu.Items.Add(cat);
        }
        add.Flyout = menu;
        return add;
    }

    private Control BuildObjectHeader(GameObject obj)
    {
        var s = _session!;
        var grid = Grid2();
        int row = 0;

        var active = new CheckBox { IsChecked = obj.Active, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(active, "Active: inactive objects and their children are not updated or drawn.");
        active.IsCheckedChanged += (_, _) => s.Execute($"Toggle {obj.Name}", () => obj.Active = active.IsChecked == true, ChangeSource.Inspector);
        _nameBox = new TextBox { Text = obj.Name, Classes = { "field" }, FontWeight = FontWeight.SemiBold };
        Commit(_nameBox, text =>
        {
            var name = string.IsNullOrWhiteSpace(text) ? obj.Name : text.Trim();
            s.Execute($"Rename {obj.Name}", () => obj.Name = name, ChangeSource.Inspector);
        });
        var nameRow = new DockPanel();
        DockPanel.SetDock(active, Dock.Left);
        nameRow.Children.Add(active);
        nameRow.Children.Add(_nameBox);
        AddRow(grid, row++, "Name", nameRow, "Object name (shown in the hierarchy).");

        var tag = new TextBox { Text = obj.Tag, Classes = { "field" }, Watermark = "e.g. Player, Enemy" };
        Commit(tag, text => s.Execute($"Tag {obj.Name}", () => obj.Tag = text.Trim(), ChangeSource.Inspector, "tag:" + obj.Id));
        AddRow(grid, row++, "Tag", tag, "Free-form tag used to find groups of objects.");

        // Parent: any object that is not this object or one of its descendants.
        var candidates = s.Scene.Objects.Where(o => !s.Scene.IsSelfOrAncestor(obj.Id, o.Id)).ToList();
        var parent = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
        parent.Items.Add("(none: root object)");
        foreach (var c in candidates) parent.Items.Add(c.Name);
        parent.SelectedIndex = obj.ParentId is null ? 0 : candidates.FindIndex(c => c.Id == obj.ParentId) + 1;
        parent.SelectionChanged += (_, _) =>
        {
            var idx = parent.SelectedIndex;
            var newParent = idx <= 0 ? null : candidates[idx - 1].Id;
            if (newParent != obj.ParentId) s.SetParent(obj, newParent);
        };
        AddRow(grid, row++, "Parent", parent, "Child objects move, rotate and scale with their parent.");

        if (ModelOf(s.Scene.Find(obj.ParentId))?.Rig is { } held)
        {
            var link = obj.GetComponent<Tessera.Rendering3D.AttachToModel>();
            var on = BodyPartChoice(held, "(the whole object)", link?.BodyPart ?? "", name => s.Execute(name.Length == 0 ? $"Let go of {obj.Name}" : $"Attach {obj.Name} to {name}", () =>
            {
                if (name.Length > 0) { Tessera.Rendering3D.AttachToModel.Attach(s.Scene, obj, s.Scene.Find(obj.ParentId)!, name); return; }
                var (parent, at) = (obj.ParentId, s.Scene.GetWorldMatrix(obj).Translation);
                obj.RemoveComponent(obj.GetComponent<Tessera.Rendering3D.AttachToModel>()!);
                Tessera.SceneManagement.Space3D.MoveTo(s.Scene, obj, at);
            }, structural: true));
            AutomationProperties.SetName(on, "Body part it is attached to");
            AddRow(grid, row++, "Attached to", on, "Holds this object on a body part of its parent, such as a sword in a hand. It then moves with the animations.");
        }

        var id = new SelectableTextBlock { Text = obj.Id, FontSize = 11, Foreground = Tokens.Muted, VerticalAlignment = VerticalAlignment.Center };
        AddRow(grid, row, "Id", id, "Stable id used by references in project files. Never changes.");

        return new Border { Classes = { "card" }, Child = grid };
    }

    /// <param name="objects">The selected objects.</param>
    /// <param name="comps">This component of each object. The first one is the one whose values are shown.</param>
    private Control BuildComponentCard(IReadOnlyList<GameObject> objects, IReadOnlyList<Component> comps)
    {
        var comp = comps[0];
        var s = _session!;
        var desc = ComponentRegistry.Default.GetDescriptor(comp.GetType());
        var card = new Border { Classes = { "card" } };
        var stack = new StackPanel { Spacing = 4 };

        var header = new DockPanel();
        var title = new TextBlock { Text = desc?.Name ?? comp.TypeName, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(title, desc?.Description);
        if (desc is { Required: false })
        {
            var remove = new Button { Classes = { "tool" }, Content = Icons.Make(Icons.Close, 12), Padding = new Thickness(4) };
            ToolTip.SetTip(remove, $"Remove {desc.Name}");
            AutomationProperties.SetName(remove, $"Remove {desc.Name}");
            remove.Click += (_, _) => s.Execute($"Remove {desc.Name}", () => RemoveAll(comps), structural: true);
            DockPanel.SetDock(remove, Dock.Right);
            header.Children.Add(remove);
        }
        header.Children.Add(title);
        stack.Children.Add(header);
        if (objects.Count == 1) AddSetupWarnings(stack, objects[0], comp);

        if (comp is Scripting.MissingComponent)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "C# component that is not loaded (the scripts don't compile or the project isn't trusted). Its settings are kept unchanged.",
                TextWrapping = TextWrapping.Wrap, Foreground = WarningBrush, FontSize = 11,
            });
            var removeMissing = new Button { Content = "Remove", FontSize = 11, Padding = new Thickness(6, 2) };
            removeMissing.Click += (_, _) => s.Execute($"Remove {comp.TypeName}", () => RemoveAll(comps), structural: true);
            stack.Children.Add(removeMissing);
        }
        if (comp is ParticleSystem2D) AddEffectControls(stack, comps.Cast<ParticleSystem2D>().ToList());
        if (comp is VisualScripting.VisualScript) AddStartValues(stack, comps.Cast<VisualScripting.VisualScript>().ToList());
        if (desc is not null)
        {
            var grid = Grid2();
            int row = 0;
            foreach (var p in desc.Properties.Where(p => p.Kind is not (PropertyKind.EffectValues or PropertyKind.ScriptValues) && !IsPartless(comps, p))) // shown above, with their names
                AddRow(grid, row++, p.DisplayName, BuildEditor(comps, p), p.Description);
            stack.Children.Add(grid);
        }
        if (objects.Count == 1) AddEffectTools(stack, objects[0], comp);
        if (objects.Count == 1 && comp is Tessera.Animation.SpriteAnimator animator) AddAnimationTools(stack, animator);
        if (objects.Count == 1) AddModelTools(stack, objects[0], comp);
        card.Child = stack;
        return card;
    }

    /// <summary>A shape, or a model in one piece, has no parts to hide.</summary>
    private bool IsPartless(IReadOnlyList<Component> comps, PropertyDescriptor p) =>
        p.Name == "hiddenParts" && comps.OfType<Tessera.Rendering3D.MeshRenderer>().All(r => r.HiddenParts.Length == 0 && ModelOf(r.GameObject) is not { PartNames.Count: > 1 });

    private static void RemoveAll(IReadOnlyList<Component> comps)
    {
        foreach (var c in comps) c.GameObject?.RemoveComponent(c);
    }

    private static readonly IBrush WarningBrush = Tokens.Warning;

    /// <summary>
    /// Warning lines (each with an "Add" button) for components that cannot work alone: a character controller without a
    /// Rigidbody2D or a collider, and a Rigidbody2D without a collider. Mirrors the project validator's warnings.
    /// </summary>
    private void AddSetupWarnings(StackPanel stack, GameObject obj, Component comp)
    {
        var hasBody = obj.GetComponent<Rigidbody2D>() is not null;
        var hasCollider = obj.GetComponent<Collider2D>() is not null;
        switch (comp)
        {
            case PlatformerController2D:
                if (!hasBody) stack.Children.Add(Warning("Needs a Rigidbody2D on this object: without one the character cannot move.", "Add Rigidbody2D",
                    () => obj.AddComponent(new Rigidbody2D())));
                if (!hasCollider) stack.Children.Add(Warning("Needs a collider: without one the character falls through the ground and is never grounded.", "Add BoxCollider2D",
                    () => obj.AddComponent(NewBoxFor(obj))));
                break;
            case TopDownController2D:
                if (!hasBody) stack.Children.Add(Warning("No Rigidbody2D: the character is moved directly and walks through walls.", "Add Rigidbody2D (no gravity)",
                    () => obj.AddComponent(new Rigidbody2D { GravityScale = 0 })));
                if (!hasCollider) stack.Children.Add(Warning("No collider: the character cannot touch walls or triggers.", "Add BoxCollider2D",
                    () => obj.AddComponent(NewBoxFor(obj))));
                break;
            case Rigidbody2D:
                if (!hasCollider) stack.Children.Add(Warning("No collider on this object: the body moves but passes through everything.", "Add BoxCollider2D",
                    () => obj.AddComponent(NewBoxFor(obj))));
                break;
        }
    }

    /// <summary>A box collider sized like the object's sprite (1 x 1 without a sprite).</summary>
    private static BoxCollider2D NewBoxFor(GameObject obj)
    {
        var box = new BoxCollider2D();
        if (obj.GetComponent<SpriteRenderer>() is { } sprite && sprite.Size.X > 0 && sprite.Size.Y > 0
            && float.IsFinite(sprite.Size.X) && float.IsFinite(sprite.Size.Y))
        {
            box.Size = sprite.Size;
            box.Offset = new Vector2((0.5f - sprite.Pivot.X) * sprite.Size.X, (0.5f - sprite.Pivot.Y) * sprite.Size.Y);
            if (!float.IsFinite(box.Offset.X) || !float.IsFinite(box.Offset.Y)) box.Offset = Vector2.Zero;
        }
        return box;
    }

    private Control Warning(string text, string buttonLabel, Action add)
    {
        var s = _session!;
        var button = new Button { Content = "Add", FontSize = 11, Padding = new Thickness(8, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        ToolTip.SetTip(button, buttonLabel);
        button.Click += (_, _) => s.Execute(buttonLabel, add, structural: true);
        var label = new TextBlock { Text = "⚠ " + text, Foreground = WarningBrush, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(label);
        return row;
    }

    // ------------------------------------------------------------------------------------------------- editors

    private Control BuildEditor(IReadOnlyList<Component> comps, PropertyDescriptor p)
    {
        var s = _session!;
        var comp = comps[0];
        var key = $"{string.Join(",", comps.Select(c => c.Id))}.{p.Name}";
        void SetEach(Func<Component, object?> value) => s.Execute($"Change {p.DisplayName}", () => { foreach (var c in comps) p.SetValue(c, value(c)); }, ChangeSource.Inspector, key);
        void Set(object? value) => SetEach(_ => value is int[] list ? list.Clone() : value); // a list belongs to one component
        // Whether (a part of) the value is the same for all. Checked again after every edit, which can make it so.
        bool Same(Func<object?, object?> part)
        {
            var first = part(p.GetValue(comp));
            return comps.Skip(1).All(c => Equals(part(p.GetValue(c)), first));
        }
        static object? Whole(object? v) => v is int[] list ? string.Join(",", list) : v;
        string? Hint() => Same(Whole) ? null : Mixed;
        var value = p.GetValue(comp);
        var mixed = !Same(Whole);

        switch (p.Kind)
        {
            case PropertyKind.Float:
            case PropertyKind.Int:
            {
                string Shown() => Same(Whole) ? FormatNumber(p.GetValue(comp)) : "";
                var tb = new TextBox { Text = Shown(), Classes = { "field" }, Watermark = Hint() };
                Commit(tb, text =>
                {
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d)) { tb.Text = Shown(); return; }
                    if (p.Min is { } min) d = Math.Max(d, min);
                    if (p.Max is { } max) d = Math.Min(d, max);
                    Set(p.Kind == PropertyKind.Int ? (int)Math.Round(d) : p.ClrType == typeof(double) ? d : (float)d);
                    tb.Text = Shown();
                });
                return tb;
            }
            case PropertyKind.Bool:
            {
                var cb = new CheckBox { IsChecked = mixed ? null : (bool)value! };
                cb.IsCheckedChanged += (_, _) => Set(cb.IsChecked == true);
                return cb;
            }
            case PropertyKind.String when comp is Tessera.Animation.ModelAnimator && p.DisplayName == nameof(Tessera.Animation.ModelAnimator.Animation) && ModelOf(comp.GameObject)?.Rig is { } rig:
                return AnimationChoice(rig, mixed ? null : (string?)value ?? "", name => Set(name));
            case PropertyKind.String when comp is Tessera.Rendering3D.AttachToModel && p.Name == "bodyPart" && ModelOf(_session!.Scene.Find(comp.GameObject?.ParentId))?.Rig is { } rig:
                return BodyPartChoice(rig, "(none)", mixed ? null : (string?)value ?? "", name => Set(name));
            case PropertyKind.String when p.Name == "hiddenParts" && ModelOf(comp.GameObject) is { } mesh && comps.OfType<Tessera.Rendering3D.MeshRenderer>().ToList() is var all && all.All(r => ModelOf(r.GameObject) == mesh):
                return PartChoice(mesh, all, (name, show) => _session!.Execute($"{(show ? "Show" : "Hide")} {name}", () => { foreach (var r in all) r.ShowPart(name, show); }, ChangeSource.Inspector));
            case PropertyKind.String:
            {
                var tb = new TextBox { Text = mixed ? "" : (string?)value ?? "", Classes = { "field" }, Watermark = Hint() };
                if (p.Multiline)
                {
                    tb.AcceptsReturn = true;
                    tb.NewLine = "\n";
                    tb.TextWrapping = TextWrapping.Wrap;
                    tb.MinHeight = 52;
                    tb.MaxHeight = 160;
                }
                Commit(tb, text => Set(text));
                return tb;
            }
            case PropertyKind.Vector2:
            {
                static float Part(object? v, int i) => ((Vector2)v!)[i];
                return VectorEditor(2, i => Same(v => Part(v, i)) ? Part(p.GetValue(comp), i) : null,
                    (i, f) => SetEach(c => { var v = (Vector2)p.GetValue(c)!; v[i] = f; return v; }));
            }
            case PropertyKind.Vector3:
            {
                static float Part(object? v, int i) => ((Vector3)v!)[i];
                return VectorEditor(3, i => Same(v => Part(v, i)) ? Part(p.GetValue(comp), i) : null,
                    (i, f) => SetEach(c => { var v = (Vector3)p.GetValue(c)!; v[i] = f; return v; }));
            }
            case PropertyKind.Color:
                return ColorEditor((TsColor)value!, mixed, c => Set(c));
            case PropertyKind.Enum:
            {
                var combo = new ComboBox { ItemsSource = p.EnumNames, SelectedItem = mixed ? null : value!.ToString(), PlaceholderText = Mixed, HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12 };
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string n) Set(Enum.Parse(p.ClrType, n)); };
                return combo;
            }
            case PropertyKind.Asset:
            {
                var current = (AssetRef)value!;
                var assets = s.Project.Assets.Assets.Where(a => p.AssetType == AssetType.Any || a.Type == p.AssetType).OrderBy(a => a.RelativePath).ToList();
                var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, PlaceholderText = Mixed };
                combo.Items.Add("(none)");
                foreach (var a in assets) combo.Items.Add(a.RelativePath);
                var missing = !mixed && !current.IsEmpty && assets.All(a => a.Id != current.Id);
                if (missing) combo.Items.Add($"(missing asset {current.Id})");
                combo.SelectedIndex = mixed ? -1 : current.IsEmpty ? 0 : missing ? combo.Items.Count - 1 : assets.FindIndex(a => a.Id == current.Id) + 1;
                combo.SelectionChanged += (_, _) =>
                {
                    var i = combo.SelectedIndex;
                    if (i == 0) Set(AssetRef.None);
                    else if (i > 0 && i <= assets.Count) Set(new AssetRef(assets[i - 1].Id));
                    if (p.AssetType is AssetType.Material or AssetType.Model) Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild); // the button beside it does something else now
                };
                if (p.AssetType == AssetType.Material)
                    return WithMaterialButton(combo, mixed || current.IsEmpty || missing ? null : current.Id, comp.GameObject?.Name ?? "Material", id => Set(new AssetRef(id)));
                return combo;
            }
            case PropertyKind.Entity:
            {
                var current = (EntityRef)value!;
                var objects = s.Scene.Objects.ToList();
                var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, FontSize = 12, PlaceholderText = Mixed };
                combo.Items.Add("(none)");
                foreach (var o in objects) combo.Items.Add(o.Name);
                combo.SelectedIndex = mixed ? -1 : current.IsEmpty ? 0 : objects.FindIndex(o => o.Id == current.Id) + 1;
                combo.SelectionChanged += (_, _) => Set(combo.SelectedIndex <= 0 ? EntityRef.None : new EntityRef(objects[combo.SelectedIndex - 1].Id));
                return combo;
            }
            case PropertyKind.IntList:
            {
                const int MaxInlineValues = 256;
                if (comps.Any(c => ((int[]?)p.GetValue(c) ?? []).Length > MaxInlineValues))
                {
                    // Large lists (e.g. Tilemap.tiles) would freeze the UI as one wrapping text box: show a summary instead.
                    var list = (int[])value!;
                    var summary = comps.Count > 1 ? "Select one object to see this list." : comp is Tilemaps.Tilemap tm
                        ? $"{tm.Columns} x {tm.Rows} cells, {list.Count(v => v >= 0)} painted. Edit with the tile palette (select the object, paint in the Scene view)."
                        : $"{list.Length} values. Too many to edit here; edit the scene file or use a dedicated tool.";
                    return new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, FontSize = 12 };
                }
                string Format(object? v) => string.Join(", ", (int[]?)v ?? []);
                var tb = new TextBox { Text = mixed ? "" : Format(value), Classes = { "field" }, TextWrapping = TextWrapping.Wrap, MaxHeight = 120, Watermark = Hint() ?? "e.g. 0, 1, -1" };
                ToolTip.SetTip(tb, "Comma- or space-separated whole numbers.");
                Commit(tb, text =>
                {
                    var parts = text.Split([',', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries);
                    var list = new int[parts.Length];
                    for (int i = 0; i < parts.Length; i++)
                        if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out list[i])) { tb.Text = Same(Whole) ? Format(p.GetValue(comp)) : ""; return; }
                    Set(list);
                });
                return tb;
            }
            case PropertyKind.PointList:
            {
                // "x, y; x, y; ..." The Scene view can drag them too (select the object).
                static string F(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
                string Format(object? v) => string.Join("; ", ((Vector2[]?)v ?? []).Select(pt => $"{F(pt.X)}, {F(pt.Y)}"));
                var tb = new TextBox
                {
                    Text = mixed ? "" : Format(value), Classes = { "field" }, TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 160, FontFamily = Avalonia.Media.FontFamily.Parse("JetBrains Mono, Consolas, monospace"), Watermark = Hint() ?? "0, 0; 1, 0; 0, 1",
                };
                ToolTip.SetTip(tb, "Points as x, y separated by ';' (in the object's own units), e.g. 0, 0; 2, 0; 1, 1. Press Enter to apply.");
                Commit(tb, text =>
                {
                    var lines = text.Split(['\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var list = new List<Vector2>(lines.Length);
                    foreach (var line in lines)
                    {
                        var nums = line.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                        if (nums.Length != 2
                            || !float.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                            || !float.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                            || !float.IsFinite(x) || !float.IsFinite(y))
                        {
                            tb.Text = Same(Whole) ? Format(p.GetValue(comp)) : "";
                            return;
                        }
                        list.Add(new Vector2(x, y));
                    }
                    Set(list.ToArray());
                });
                return tb;
            }
            default:
                return new TextBlock { Text = value?.ToString() };
        }
    }

    private static readonly string[] AxisLabels = ["X", "Y", "Z"];
    private static readonly IBrush[] AxisBrushes =
        [Tokens.AxisX, Tokens.AxisX, Tokens.AxisX];

    /// <param name="get">The value of an axis, or null when the selected objects differ in it.</param>
    internal static Control VectorEditor(int axes, Func<int, float?> get, Action<int, float> set)
    {
        string Shown(int axis) => get(axis) is { } f ? FormatNumber(f) : "";
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", axes))) };
        for (int i = 0; i < axes; i++)
        {
            var axis = i;
            var tb = new TextBox
            {
                Text = Shown(i), Watermark = get(i) is null ? "mixed" : null, Classes = { "field" }, Margin = new Thickness(i == 0 ? 0 : 3, 0, 0, 0),
                InnerLeftContent = new TextBlock { Text = AxisLabels[i], Foreground = AxisBrushes[i], FontSize = 10, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) },
            };
            AutomationProperties.SetName(tb, AxisLabels[i]);
            Commit(tb, text =>
            {
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f)) { tb.Text = Shown(axis); return; }
                set(axis, f);
            });
            Grid.SetColumn(tb, i);
            grid.Children.Add(tb);
        }
        return grid;
    }

    internal static Control ColorEditor(TsColor color, bool mixed, Action<TsColor> commit, bool alpha = true)
    {
        static AvColor ToAv(TsColor c) => AvColor.FromArgb(c.A8, c.R8, c.G8, c.B8);
        var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Background = mixed ? Brushes.Transparent : new SolidColorBrush(ToAv(color)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
        var hex = new TextBox { Text = mixed ? "" : color.ToHex(), Classes = { "field" }, Watermark = mixed ? Mixed : null, Margin = new Thickness(6, 0, 0, 0) };
        var picker = new ColorView { Color = ToAv(color), IsAlphaVisible = alpha, IsAlphaEnabled = alpha, IsColorPaletteVisible = false, Width = 300 };
        var button = new Button { Content = swatch, Padding = new Thickness(0), Background = Brushes.Transparent, Flyout = new Flyout { Content = picker } };
        ToolTip.SetTip(button, "Pick a color");
        AutomationProperties.SetName(button, "Pick a color");
        void Apply(TsColor c)
        {
            swatch.Background = new SolidColorBrush(ToAv(c));
            hex.Text = c.ToHex();
            commit(c);
        }
        picker.ColorChanged += (_, e) => Apply(TsColor.FromBytes(e.NewColor.R, e.NewColor.G, e.NewColor.B, e.NewColor.A));
        Commit(hex, text =>
        {
            if (TsColor.TryParse(text, out var c)) { picker.Color = ToAv(c); Apply(c); }
            else hex.Text = mixed ? "" : color.ToHex();
        });
        var dock = new DockPanel();
        DockPanel.SetDock(button, Dock.Left);
        dock.Children.Add(button);
        dock.Children.Add(hex);
        return dock;
    }

    // ------------------------------------------------------------------------------------------------- helpers

    /// <summary>Commits a text box on Enter or when it loses focus; Escape reverts.</summary>
    internal static void Commit(TextBox tb, Action<string> commit)
    {
        var original = tb.Text ?? "";
        void CommitIfChanged()
        {
            if ((tb.Text ?? "") == original) return;
            commit(tb.Text ?? "");
            original = tb.Text ?? "";
        }
        tb.GotFocus += (_, _) =>
        {
            original = tb.Text ?? ""; // it may have been given another text since it was made
            _pending = CommitIfChanged;
        };
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitIfChanged(); e.Handled = true; }
            else if (e.Key == Key.Escape) { tb.Text = original; e.Handled = true; }
        };
        tb.LostFocus += (_, _) =>
        {
            _pending = null;
            CommitIfChanged();
        };
    }

    internal static string FormatNumber(object? v) => v switch
    {
        float f => Math.Round(f, 4).ToString("0.####", CultureInfo.InvariantCulture),
        double d => Math.Round(d, 4).ToString("0.####", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => v?.ToString() ?? "",
    };

    internal static Grid Grid2() => new() { ColumnDefinitions = new ColumnDefinitions("92,*"), Margin = new Thickness(0, 2, 0, 0) };

    internal static TextBlock AddRow(Grid grid, int row, string label, Control editor, string? tip)
    {
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Tokens.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!string.IsNullOrEmpty(tip)) ToolTip.SetTip(l, tip);
        Grid.SetRow(l, row);
        Grid.SetRow(editor, row);
        Grid.SetColumn(editor, 1);
        editor.Margin = new Thickness(editor.Margin.Left, 2, editor.Margin.Right, 2);
        grid.Children.Add(l);
        grid.Children.Add(editor);
        NameFields(editor, label);
        return l;
    }

    /// <summary>Tells screen readers what the fields of a row are: "Tag", "Position X".</summary>
    private static void NameFields(Control editor, string label)
    {
        if (editor is Panel panel)
            foreach (var child in panel.Children) NameFields(child, label);
        else if (editor is TextBox or ComboBox or CheckBox or NumericUpDown or Slider)
        {
            var own = AutomationProperties.GetName(editor);
            if (string.IsNullOrEmpty(own) && editor is not CheckBox { Content: string }) AutomationProperties.SetName(editor, label);
            else if (AxisLabels.Contains(own)) AutomationProperties.SetName(editor, $"{label} {own}");
        }
    }
}
