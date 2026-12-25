using System.Diagnostics;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Physics3D;
using Tessera.VisualScripting;

namespace Tessera.Debugging;

/// <summary>What a <see cref="ProfileItem"/> is.</summary>
public enum ProfileKind { Script, Effect, Body, Other }

/// <summary>What one script, effect, body or other kind of component costs.</summary>
/// <param name="Id">Script or effect id, object id, or the type of component.</param>
/// <param name="Ms">Milliseconds per frame, on average.</param>
/// <param name="MaxMs">Milliseconds in the frame where it took longest.</param>
/// <param name="Objects">How many objects used it.</param>
/// <param name="TopObject">The object where it took longest.</param>
public sealed record ProfileItem(ProfileKind Kind, string Id, string Name, double Ms, double MaxMs, int Objects, string TopObject);

/// <summary>Measurements of the frames since the last report. Times are milliseconds per frame, on average.</summary>
/// <param name="FrameMs">From one frame to the next, with waiting for the screen.</param>
/// <param name="Drawing">Without the effects' part, which counts as <paramref name="Effects"/>.</param>
/// <param name="Other">Animation, sound, C# components and the engine's own bookkeeping.</param>
/// <param name="PhysicsSteps">How often the physics ran in each frame, on average. More than once when frames take long: it then catches up.</param>
/// <param name="MaxWorkMs">The work of the slowest frame, without waiting.</param>
/// <param name="MaxItem">What took longest in that frame, or null.</param>
public sealed record ProfileReport(int Frames, double FrameMs, double Scripts, double Physics, double Effects, double Drawing, double Other,
    double PhysicsSteps, double MaxWorkMs, string? MaxItem, double MaxItemMs, IReadOnlyList<ProfileItem> Items)
{
    /// <summary>Everything the game does in a frame, without waiting for the screen.</summary>
    public double WorkMs => Scripts + Physics + Effects + Drawing + Other;
    /// <summary>The rest of the frame: waiting for the screen, the window and the graphics driver.</summary>
    public double WaitingMs => Math.Max(0, FrameMs - WorkMs);
}

/// <summary>
/// Measures where the time of a frame goes, by name. Registered as a service of the running game; does nothing until
/// <see cref="Enabled"/> is set. The scene runner, the physics worlds and the drawing code report to it.
/// Order in a frame: <see cref="NextFrame"/>, the parts, and <see cref="NextFrame"/> again, which closes the frame.
/// </summary>
public sealed class FrameProfiler
{
    private sealed class Row(ProfileKind kind, string id, string name)
    {
        public readonly ProfileKind Kind = kind;
        public readonly string Id = id, Name = name;
        public long Ticks, Frame, Longest;
        public int Objects;
        public string TopObject = "";
        public long TopTicks;
    }

    private sealed class Entry(Row row, string id, string objectName)
    {
        public readonly Row Row = row;
        public readonly string Id = id, ObjectName = objectName;
        public long Ticks;
        public bool Used;
    }

    private readonly Dictionary<Component, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(ProfileKind, string), Row> _rows = [];
    private bool _enabled, _open, _skip, _ran;
    private long _began;
    // This frame.
    private long _update, _steps, _physics, _draw, _scripts, _effects, _drawnEffects;
    // Since the last report.
    private int _frames;
    private long _sumSteps, _sumFrame, _sumScripts, _sumPhysics, _sumEffects, _sumDrawing, _sumOther, _maxWork, _maxItemTicks;
    private string? _maxItem;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            _open = false;
            Clear();
            _entries.Clear();
            _rows.Clear();
        }
    }

    /// <summary>Frames measured since the last report.</summary>
    public int Frames => _frames;

    /// <summary>Closes the last frame and starts another one. Call at the same place in every frame.</summary>
    public void NextFrame()
    {
        if (!_enabled) return;
        long now = Stopwatch.GetTimestamp();
        if (_open) Close(now - _began);
        ClearFrame();
        _open = true;
        _began = Stopwatch.GetTimestamp();
    }

    /// <summary>This frame doesn't count: the game waited at a breakpoint or loaded another scene.</summary>
    public void SkipFrame() => _skip = true;

    /// <summary>The time a component took, counted for its script, its effect or its type.</summary>
    /// <param name="drawing">Part of drawing the picture and not of the update.</param>
    public void Add(Component c, long ticks, bool drawing = false)
    {
        if (!_enabled) return;
        var id = IdOf(c);
        if (!_entries.TryGetValue(c, out var e) || !string.Equals(e.Id, id, StringComparison.Ordinal))
            _entries[c] = e = new Entry(RowFor(c, id), id, c.GameObject?.Name ?? "");
        e.Ticks += ticks;
        e.Used = true;
        e.Row.Frame += ticks;
        if (e.Row.Kind == ProfileKind.Script && !drawing) _scripts += ticks;
        else if (e.Row.Kind == ProfileKind.Effect)
        {
            if (drawing) _drawnEffects += ticks;
            else _effects += ticks;
        }
    }

    /// <summary>The whole update of the scene, the part of it that was physics, and how many steps the physics made.</summary>
    public void AddUpdate(long ticks, long physics, long steps = 0)
    {
        _steps += steps;
        _update += ticks;
        _physics += physics;
        _ran = true;
    }

    /// <summary>Drawing the picture, with the parts that <see cref="Add"/> got.</summary>
    public void AddDrawing(long ticks) => _draw += ticks;

    private static string IdOf(Component c) => c switch
    {
        VisualScript s => s.Script.Id ?? "",
        ParticleSystem2D p => p.Effect.Id ?? "",
        ParticleEmitter2D or Rigidbody3D => c.GameObject?.Id ?? "",
        _ => c.TypeName,
    };

    private Row RowFor(Component c, string id)
    {
        var (kind, name) = c switch
        {
            VisualScript s => (ProfileKind.Script, s.DebugDocument?.Name),
            ParticleSystem2D p => (ProfileKind.Effect, p.Game is { } g ? ParticleEffectLibrary.For(g).Get(id)?.Name : null),
            ParticleEmitter2D => (ProfileKind.Effect, c.GameObject?.Name),
            Rigidbody3D => (ProfileKind.Body, c.GameObject?.Name),
            _ => (ProfileKind.Other, id),
        };
        if (_rows.TryGetValue((kind, id), out var row)) return row;
        return _rows[(kind, id)] = new Row(kind, id, string.IsNullOrEmpty(name) ? (id.Length > 0 ? id : "(not chosen)") : name);
    }

    private void Close(long frame)
    {
        if (!_ran || _skip) // paused, or not a normal frame
        {
            foreach (var row in _rows.Values) row.Frame = 0;
            return;
        }
        long longest = 0;
        Row? most = null;
        foreach (var row in _rows.Values)
        {
            if (row.Frame == 0) continue;
            row.Ticks += row.Frame;
            row.Longest = Math.Max(row.Longest, row.Frame);
            if (row.Frame > longest) (longest, most) = (row.Frame, row);
            row.Frame = 0;
        }
        _frames++;
        _sumFrame += frame;
        _sumSteps += _steps;
        _sumScripts += _scripts;
        _sumPhysics += _physics;
        _sumEffects += _effects + _drawnEffects;
        _sumDrawing += Math.Max(0, _draw - _drawnEffects);
        _sumOther += Math.Max(0, _update - _physics - _scripts - _effects);
        if (_update + _draw <= _maxWork) return;
        _maxWork = _update + _draw;
        (_maxItem, _maxItemTicks) = (most?.Name, longest);
    }

    /// <summary>The measurements since the last report, or null when no frame ran. Starts over.</summary>
    /// <param name="most">Most items of each kind.</param>
    public ProfileReport? Take(int most = 40)
    {
        if (!_enabled || _frames == 0) return null;
        List<Component>? gone = null;
        foreach (var (c, e) in _entries)
        {
            if (!e.Used) { (gone ??= []).Add(c); continue; }
            e.Row.Objects++;
            if (e.Ticks > e.Row.TopTicks || e.Row.TopObject.Length == 0) (e.Row.TopTicks, e.Row.TopObject) = (e.Ticks, e.ObjectName);
            (e.Ticks, e.Used) = (0, false);
        }
        if (gone is not null) foreach (var c in gone) _entries.Remove(c); // removed objects must not stay in memory
        double PerFrame(long ticks) => Ms(ticks) / _frames;
        // Every component is started once, also those that then do nothing. Only parts that take time are worth a line.
        var items = _rows.Values.Where(r => r.Ticks > 0 && (r.Kind != ProfileKind.Other || PerFrame(r.Ticks) >= 0.0005)).GroupBy(r => r.Kind)
            .SelectMany(g => g.OrderByDescending(r => r.Ticks).ThenBy(r => r.Id, StringComparer.Ordinal).Take(most))
            .OrderByDescending(r => r.Ticks).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new ProfileItem(r.Kind, r.Id, r.Name, PerFrame(r.Ticks), Ms(r.Longest), r.Objects, r.TopObject)).ToList();
        var report = new ProfileReport(_frames, PerFrame(_sumFrame), PerFrame(_sumScripts), PerFrame(_sumPhysics), PerFrame(_sumEffects),
            PerFrame(_sumDrawing), PerFrame(_sumOther),
            (double)_sumSteps / _frames, Ms(_maxWork), _maxItem, Ms(_maxItemTicks), items);
        foreach (var key in _rows.Where(r => r.Value.Objects == 0).Select(r => r.Key).ToList()) _rows.Remove(key);
        foreach (var r in _rows.Values) (r.Ticks, r.Longest, r.Objects, r.TopObject, r.TopTicks) = (0, 0, 0, "", 0);
        Clear();
        return report;
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    private void Clear()
    {
        _frames = 0;
        _sumSteps = _sumFrame = _sumScripts = _sumPhysics = _sumEffects = _sumDrawing = _sumOther = _maxWork = _maxItemTicks = 0;
        _maxItem = null;
        ClearFrame();
    }

    private void ClearFrame()
    {
        _update = _steps = _physics = _draw = _scripts = _effects = _drawnEffects = 0;
        _skip = _ran = false;
    }
}
