using System.Numerics;
using Avalonia;
using Tessera.Editor.Inspector;
using Tessera.Particles;

namespace Tessera.Editor.Effects;

internal enum PieceKind { Control, Calculation, Root, Module, Added }

/// <summary>A place on the left of a piece where a wire ends. Row -1 is the title.</summary>
/// <param name="Socket">What a value can be connected to; null for the wire that switches the whole piece on.</param>
/// <param name="From">The piece and output the wire comes from, or null.</param>
internal sealed record PieceInput(int Row, string Label, EffectSocket? Socket, (string Piece, string Output)? From);

/// <summary>A place on the right of a piece where wires start. <paramref name="Type"/> is null for wires that switch pieces on.</summary>
internal sealed record PieceOutput(int Row, string Id, string Label, EffectValueType? Type);

/// <summary>One box of the Connect view. It is made from the effect after every edit and never changed itself.</summary>
internal sealed class EffectPiece
{
    public const double Width = 176, Header = 26, Line = 20;

    /// <summary>Also the key of its place in the file: the id of a control or calculation, "effect", "module:…" or "added:…".</summary>
    public required string Key { get; init; }
    public required PieceKind Kind { get; init; }
    public required string Title { get; init; }
    public string Help { get; init; } = "";
    /// <summary>What the settings panel calls it, see <see cref="EffectModulesView.Reveal"/>.</summary>
    public string Place { get; init; } = "";
    /// <summary>Switched off: it keeps its settings but does nothing.</summary>
    public bool Off { get; init; }
    /// <summary>Position in the list of added effects.</summary>
    public int Index { get; init; } = -1;
    public List<PieceInput> Inputs { get; } = [];
    public List<PieceOutput> Outputs { get; } = [];
    /// <summary>Everything a value can be connected to, also what has no row yet.</summary>
    public List<EffectSocket> Sockets { get; } = [];
    public Point At { get; set; }
    public int Rows => Math.Max(Inputs.Select(i => i.Row + 1).DefaultIfEmpty(0).Max(), Outputs.Select(o => o.Row + 1).DefaultIfEmpty(0).Max());
    public Rect Bounds => new(At, new Size(Width, Header + Rows * Line + (Rows > 0 ? 5 : 0)));
    public Point In(PieceInput i) => new(At.X, RowY(i.Row));
    public Point Out(PieceOutput o) => new(At.X + Width, RowY(o.Row));
    private double RowY(int row) => At.Y + (row < 0 ? Header / 2 : Header + row * Line + Line / 2);
}

/// <summary>Turns an effect into the pieces of the Connect view and finds places for them.</summary>
internal static class EffectPieces
{
    public const string Root = "effect", Particles = "particles";

    public static readonly (SubEffectWhen When, string Label)[] Moments =
        [(SubEffectWhen.Together, "Together"), (SubEffectWhen.Birth, "Particle appears"), (SubEffectWhen.WhileAlive, "While it lives"), (SubEffectWhen.Hit, "Particle hits"), (SubEffectWhen.Death, "Particle ends")];

    public static List<EffectPiece> Of(ParticleEffect effect, Func<string?, ParticleEffect?> find)
    {
        var pieces = new List<EffectPiece>();
        foreach (var c in effect.Controls)
        {
            var piece = new EffectPiece { Key = c.Id, Kind = PieceKind.Control, Title = c.Name, Help = c.Help, Place = "control:" + c.Id };
            piece.Outputs.Add(new(0, "", Shown(c.Value), c.Type));
            pieces.Add(piece);
        }
        foreach (var c in effect.Calculations)
        {
            var id = c.Id;
            var piece = new EffectPiece { Key = id, Kind = PieceKind.Calculation, Title = EffectSocket.Title(effect, c), Help = EffectSetting.Of(typeof(EffectCalculation))[0].Info.Help, Place = "control:" + id };
            piece.Outputs.Add(new(-1, "", "", c.Type));
            AddSettings(piece, c, e => e.Calculations.FirstOrDefault(x => x.Id == id), effect, always: true);
            pieces.Add(piece);
        }
        var root = new EffectPiece { Key = Root, Kind = PieceKind.Root, Title = effect.Name, Help = "The effect. What is wired to it plays; pull a wire off to switch that piece off.", Place = "main" };
        root.Outputs.Add(new(0, Particles, "Particles", null));
        foreach (var (when, label) in Moments) root.Outputs.Add(new(root.Outputs.Count, when.ToString(), label, null));
        pieces.Add(root);

        foreach (var m in effect.Modules)
        {
            if (m == effect.SubEffects) continue; // its entries are pieces themselves
            var (key, place) = (m.Key, "module:" + m.Key);
            if (!m.Always && !m.Enabled && m.Links.Count == 0 && !effect.Places.ContainsKey(place)) continue;
            var piece = new EffectPiece { Key = place, Kind = PieceKind.Module, Title = m.Title, Help = m.Help, Place = key, Off = !m.Enabled };
            piece.Inputs.Add(new(-1, "", null, m.Enabled ? (Root, Particles) : null));
            if (EffectSocket.SwitchOf(m) is { } on) Add(piece, on, effect, m.Links.ContainsKey(EffectModule.EnabledKey), "On or off");
            AddSettings(piece, m, e => e.Modules.FirstOrDefault(x => x.Key == key), effect);
            if (m == effect.Emission)
                for (int i = 0; i < effect.Emission.Bursts.Count; i++)
                {
                    int at = i;
                    AddSettings(piece, effect.Emission.Bursts[i], e => e.Emission.Bursts.ElementAtOrDefault(at), effect, prefix: $"Burst {i + 1}: ");
                }
            pieces.Add(piece);
        }

        var seen = new Dictionary<string, int>();
        for (int i = 0; i < effect.SubEffects.Effects.Count; i++)
        {
            var (s, at) = (effect.SubEffects.Effects[i], i);
            var id = s.Effect.Id ?? "";
            int n = seen[id] = seen.GetValueOrDefault(id) + 1;
            var other = find(s.Effect.Id);
            bool on = effect.SubEffects.Enabled && s.Shown && !s.Effect.IsEmpty;
            FindPart part = e => e.SubEffects.Effects.ElementAtOrDefault(at);
            var piece = new EffectPiece
            {
                Key = $"added:{id}#{n}", Kind = PieceKind.Added, Index = i, Off = !on, Place = $"layer:{i}",
                Title = other?.Name ?? (s.Effect.IsEmpty ? "(choose an effect)" : "(missing effect)"), Help = "Another effect that belongs to this one. Double-click to open it.",
            };
            piece.Inputs.Add(new(-1, "", null, on ? (Root, s.When.ToString()) : null));
            if (other is not null)
                foreach (var c in other.Controls) Add(piece, EffectSocket.Of(c, other.Name, part), effect, true, c.Name);
            AddSettings(piece, s, part, effect);
            pieces.Add(piece);
        }
        Arrange(pieces, effect.Places);
        return pieces;
    }

    private static string Shown(EffectValue v) => v.Type switch { EffectValueType.Number => InspectorPanel.FormatNumber(v.Number), EffectValueType.Color => v.Color.ToHex(), _ => v.On ? "on" : "off" };

    private static void AddSettings(EffectPiece piece, EffectPart part, FindPart find, ParticleEffect effect, bool always = false, string prefix = "")
    {
        foreach (var s in EffectSetting.Of(part.GetType()))
        {
            bool linked = part.Links.ContainsKey(s.Key);
            if (EffectSocket.Of(s, find) is not { } socket || (!s.IsShown(part) && !linked)) continue;
            Add(piece, socket, effect, always || linked, prefix + s.Info.Label);
        }
    }

    private static void Add(EffectPiece piece, EffectSocket socket, ParticleEffect effect, bool row, string label)
    {
        piece.Sockets.Add(socket);
        if (row) piece.Inputs.Add(new(piece.Inputs.Count(i => i.Row >= 0), label, socket, socket.From(effect) is { } from && effect.TypeOf(from) is not null ? (from, "") : null));
    }

    // ------------------------------------------------------------------------------------------------ places

    internal const double Gap = 14, Column = EffectPiece.Width + 70;

    /// <summary>Gives every piece its place from the file. The others go into columns, from left to right as the wires run: what gives
    /// something, calculations, and what takes something. The room next to the first column stays free, so that no wire runs behind a piece.</summary>
    private static void Arrange(List<EffectPiece> pieces, IReadOnlyDictionary<string, Vector2> places)
    {
        var taken = new List<Rect>();
        foreach (var p in pieces)
            if (places.TryGetValue(p.Key, out var at)) { p.At = new Point(at.X, at.Y); taken.Add(p.Bounds); }
        double below = 0; // the bottom of the first column
        foreach (var p in pieces.Where(p => !places.ContainsKey(p.Key)).OrderBy(p => p.Kind switch { PieceKind.Root => 0, PieceKind.Control => 1, PieceKind.Calculation => 2, PieceKind.Module => 3, _ => 4 }))
        {
            p.At = p.Kind switch
            {
                PieceKind.Root or PieceKind.Control => default,
                PieceKind.Calculation => new Point(Column, below + Gap),
                _ => new Point(pieces.Any(x => x.Kind == PieceKind.Calculation) ? 2 * Column : Column + 40, 0),
            };
            while (taken.Where(t => t.Inflate(Gap - 1).Intersects(p.Bounds)).Select(t => (double?)t.Bottom).Max() is { } bottom) p.At = new Point(p.At.X, bottom + Gap);
            taken.Add(p.Bounds);
            if (p.Kind is PieceKind.Root or PieceKind.Control) below = Math.Max(below, p.Bounds.Bottom);
        }
    }
}
