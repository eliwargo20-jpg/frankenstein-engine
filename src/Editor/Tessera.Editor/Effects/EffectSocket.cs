using Avalonia.Controls;
using Avalonia.Media;
using Tessera.Particles;
using Tessera.VisualScripting;

namespace Tessera.Editor.Effects;

/// <summary>Finds a module or list entry in the effect as it is now. Undo replaces the effect, so it is never remembered.</summary>
internal delegate EffectPart? FindPart(ParticleEffect effect);

/// <summary>
/// One place in an effect that a control or calculation can be connected to: a setting, the switch of a module, or a control of an
/// added effect. The settings cards and the Connect view both use it, so they offer and do the same.
/// </summary>
internal abstract class EffectSocket(string key, string name, string help, EffectValueType type)
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Help { get; } = help;
    public EffectValueType Type { get; } = type;

    /// <summary>The id of what is connected, or null.</summary>
    public abstract string? From(ParticleEffect e);
    public abstract string? WhyNot(ParticleEffect e, string from);
    public abstract void Connect(ParticleEffect e, string from);
    public abstract void Disconnect(ParticleEffect e);
    public abstract EffectControl? Expose(ParticleEffect e);
    /// <summary>The other ways this connection can work. Empty when there is only one.</summary>
    public virtual IReadOnlyList<EffectLinkHow> Ways(ParticleEffect e) => [];
    public virtual EffectLinkHow How(ParticleEffect e) => EffectLinkHow.Set;
    public virtual void SetHow(ParticleEffect e, EffectLinkHow how) { }

    /// <summary>A setting of a part. Null when it can't be connected.</summary>
    public static EffectSocket? Of(EffectSetting s, FindPart find) => s.Accepts is { } type ? new SettingSocket(s.Key, s.Info.Label, s.Info.Help, type, find) : null;

    /// <summary>The switch of a module. Null for modules that are always on.</summary>
    public static EffectSocket? SwitchOf(EffectModule m) => m.Always ? null
        : new SettingSocket(EffectModule.EnabledKey, "On", $"Switches {m.Title} on and off.", EffectValueType.Switch, e => e.Modules.FirstOrDefault(x => x.Key == m.Key));

    /// <summary>A control of an added effect.</summary>
    public static EffectSocket Of(EffectControl control, string addedName, FindPart find) => new AddedSocket(control, addedName, find);

    private sealed class SettingSocket(string key, string name, string help, EffectValueType type, FindPart find) : EffectSocket(key, name, help, type)
    {
        private EffectLink? Link(ParticleEffect e) => find(e)?.Links.GetValueOrDefault(Key);
        public override string? From(ParticleEffect e) => Link(e)?.From;
        public override string? WhyNot(ParticleEffect e, string from) => find(e) is { } p ? EffectConnections.WhyNot(e, p, Key, from) : "This does not exist any more.";
        public override void Connect(ParticleEffect e, string from) { if (find(e) is { } p) EffectConnections.Connect(e, p, Key, from); }
        public override void Disconnect(ParticleEffect e) => find(e)?.Links.Remove(Key);
        public override EffectControl? Expose(ParticleEffect e) => find(e) is { } p ? EffectConnections.Expose(e, p, Key) : null;
        public override EffectLinkHow How(ParticleEffect e) => Link(e)?.How ?? EffectLinkHow.Set;
        public override void SetHow(ParticleEffect e, EffectLinkHow how) { if (find(e) is { } p && p.Links.TryGetValue(Key, out var link)) p.Links[Key] = link with { How = how }; }
        public override IReadOnlyList<EffectLinkHow> Ways(ParticleEffect e) => (find(e) is EffectCalculation) ? [] : Type switch
        {
            EffectValueType.Number => [EffectLinkHow.Set, EffectLinkHow.Multiply],
            EffectValueType.Color => [EffectLinkHow.Set, EffectLinkHow.Multiply, EffectLinkHow.Recolor],
            _ => [],
        };
    }

    private sealed class AddedSocket(EffectControl control, string addedName, FindPart find) : EffectSocket("controls." + control.Id, control.Name, control.Help, control.Type)
    {
        private SubEffect? Part(ParticleEffect e) => find(e) as SubEffect;
        public override string? From(ParticleEffect e) => Part(e)?.ControlLinks.GetValueOrDefault(control.Id);
        public override string? WhyNot(ParticleEffect e, string from) => EffectConnections.WhyNot(e, control, from);
        public override void Connect(ParticleEffect e, string from) { if (Part(e) is { } s && WhyNot(e, from) is null) s.ControlLinks[control.Id] = from; }
        public override void Disconnect(ParticleEffect e) => Part(e)?.ControlLinks.Remove(control.Id);
        public override EffectControl? Expose(ParticleEffect e) => Part(e) is { } s ? EffectConnections.Expose(e, s, control, addedName) : null;
    }

    // ------------------------------------------------------------------------------------------------ words, colors and menus

    public static string WayName(EffectLinkHow how) => how switch
    {
        EffectLinkHow.Set => "Replace it",
        EffectLinkHow.Multiply => "Multiply with it",
        _ => "Recolor, and keep white and light",
    };

    /// <summary>What a control or calculation is called.</summary>
    public static string SourceName(ParticleEffect e, string id) => e.Controls.FirstOrDefault(c => c.Id == id)?.Name
        ?? (e.Calculations.FirstOrDefault(c => c.Id == id) is { } calc ? Title(e, calc) : $"(missing {id})");

    /// <summary>"Multiply", or "Multiply 2" when there are several.</summary>
    public static string Title(ParticleEffect e, EffectCalculation c)
    {
        var same = e.Calculations.Where(x => x.Kind == c.Kind).ToList();
        return EffectModulesView.Words(c.Kind.ToString()) + (same.Count > 1 ? $" {same.IndexOf(c) + 1}" : "");
    }

    private static readonly IBrush[] Colors = new[] { BlockCategories.Mathematics, BlockCategories.Graphics2D, BlockCategories.Logic }.Select(c => (IBrush)new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse(BlockCategories.ColorOf(c)))).ToArray();
    /// <summary>The color of a kind of value: the same as the outline of the blocks that give one.</summary>
    public static IBrush Brush(EffectValueType type) => Colors[(int)type];

    /// <summary>Menu entries to connect this, to change how, to disconnect it, or to make a control for it.</summary>
    /// <param name="edit">Does an edit; the text describes it for undo.</param>
    public IEnumerable<Control> Menu(ParticleEffect e, Action<string, Action<ParticleEffect>> edit)
    {
        var from = From(e);
        if (from is null)
        {
            var show = Item("Show as a Simple Control", "Puts it at the top as a control that objects and blocks can change", () => edit($"Show {Name} as a control", x => Expose(x)));
            if (e.Controls.Count >= ParticleEffect.MaxControls) (show.IsEnabled, show.Header) = (false, $"Show as a Simple Control (there are already {ParticleEffect.MaxControls})");
            yield return show;
        }
        var connect = new MenuItem { Header = "Connect to" };
        foreach (var id in e.Controls.Select(c => c.Id).Concat(e.Calculations.Select(c => c.Id)).Where(id => id != from && WhyNot(e, id) is null))
            connect.Items.Add(Item(SourceName(e, id), null, () => edit($"Connect {Name}", x => Connect(x, id))));
        if (connect.Items.Count == 0) connect.Items.Add(new MenuItem { Header = $"There is nothing else that gives {EffectConnections.Words(Type)}", IsEnabled = false });
        yield return connect;
        if (from is null) yield break;
        if (Ways(e) is { Count: > 0 } ways)
        {
            var how = new MenuItem { Header = "What the Connection Does" };
            foreach (var w in ways)
            {
                var item = Item(WayName(w), null, () => edit($"Change connection of {Name}", x => SetHow(x, w)));
                (item.ToggleType, item.IsChecked) = (MenuItemToggleType.Radio, How(e) == w);
                how.Items.Add(item);
            }
            yield return how;
        }
        yield return Item($"Disconnect from {SourceName(e, from)}", "It gets its own value back", () => edit($"Disconnect {Name}", Disconnect));
    }

    internal static MenuItem Item(string header, string? tip, Action click)
    {
        var item = new MenuItem { Header = header };
        if (tip is not null) ToolTip.SetTip(item, tip);
        item.Click += (_, _) => click();
        return item;
    }
}
