using System.Text.Json.Nodes;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Projects;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;

namespace Tessera.Particles;

/// <summary>
/// A particle effect, stored in <c>Effects/&lt;Name&gt;.effect.json</c>. It is a list of modules with settings; the
/// <see cref="ParticleProgram"/> made from it is what runs. Any number of <see cref="ParticleSystem2D"/> objects can play it.
/// </summary>
public sealed class ParticleEffect
{
    public const string FileExtension = ".effect.json";
    public const string Folder = "Effects";
    /// <summary>Largest "Most particles" of one effect.</summary>
    public const int MaxParticles = 20000;
    public const int MaxListItems = 64;

    /// <summary>Parts of the file this version does not know. They are written back unchanged.</summary>
    private readonly JsonObject _unknown = new(), _unknownModules = new();

    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "Effect";
    public string? RelativePath { get; set; }

    public WholeModule Whole { get; } = new();
    public MainModule Main { get; } = new();
    public EmissionModule Emission { get; } = new() { Enabled = true };
    public ShapeModule Shape { get; } = new() { Enabled = true };
    public VelocityModule Velocity { get; } = new();
    public ForceModule Force { get; } = new();
    public ColorModule Color { get; } = new() { Enabled = true };
    public SizeModule Size { get; } = new();
    public RotationModule Rotation { get; } = new();
    public CollisionModule Collision { get; } = new();
    public SubEffectsModule SubEffects { get; } = new();
    public LookModule Look { get; } = new();
    public TrailModule Trail { get; } = new();

    /// <summary>All modules in the order the Inspector shows them.</summary>
    public IReadOnlyList<EffectModule> Modules { get; }

    public ParticleEffect() => Modules = [Whole, Main, Emission, Shape, Look, Color, Size, Rotation, Velocity, Force, Collision, Trail, SubEffects];

    /// <summary>Reads an effect. Returns null when anything in it is wrong, so a damaged file is never half-read and then overwritten.</summary>
    public static ParticleEffect? Deserialize(string text, IssueList issues)
    {
        int before = issues.Items.Count(i => i.Severity == IssueSeverity.Error);
        var root = Json.ParseObject(text, issues);
        if (root is null || !FormatMigrations.Migrate(DocumentKind.ParticleEffect, root, issues, out _)) return null;
        var id = Json.ReadId(root, "id", "", issues, required: true);
        if (id is null) return null;
        var e = new ParticleEffect { Id = id, Name = Json.ReadString(root, "name", "", issues, required: false, fallback: id) ?? id };
        foreach (var (key, node) in root)
        {
            if (key is "formatVersion" or "id" or "name" or "modules") continue;
            e._unknown[key] = node?.DeepClone();
            if (key == "$schema") continue;
            issues.Warning(ParticleIssueCodes.UnknownSetting, $"This version doesn't know \"{key}\". It is kept in the file but does nothing.", key);
        }
        if (root["modules"] is JsonObject modules)
            foreach (var (key, node) in modules)
            {
                var path = Json.Join("modules", key);
                if (e.Modules.FirstOrDefault(m => m.Key == key) is not { } module)
                {
                    e._unknownModules[key] = node?.DeepClone();
                    issues.Warning(ParticleIssueCodes.UnknownSetting, $"This version doesn't know the module \"{key}\". It is kept in the file but does nothing.", path);
                }
                else if (node is JsonObject mo) module.Read(mo, path, issues);
                else issues.Error(ParticleIssueCodes.InvalidSetting, $"\"{key}\" must be an object.", path);
            }
        else if (root["modules"] is not null) issues.Error(ParticleIssueCodes.InvalidEffect, "\"modules\" must be an object.", "modules");
        return issues.Items.Count(i => i.Severity == IssueSeverity.Error) == before ? e : null;
    }

    public string Serialize()
    {
        var modules = new JsonObject();
        foreach (var m in Modules) modules[m.Key] = m.ToJson();
        foreach (var (k, v) in _unknownModules) modules.TryAdd(k, v?.DeepClone());
        var root = new JsonObject { ["formatVersion"] = EngineInfo.FormatVersion, ["id"] = Id, ["name"] = Name, ["modules"] = modules };
        foreach (var (k, v) in _unknown) root.TryAdd(k, v?.DeepClone());
        return Json.Format(root);
    }

    /// <summary>An independent copy.</summary>
    public ParticleEffect Clone(string? newId = null)
    {
        var c = Deserialize(Serialize(), new IssueList()) ?? throw new InvalidOperationException("The effect cannot be copied.");
        c.RelativePath = RelativePath;
        if (newId is not null) { c.Id = newId; c.RelativePath = null; }
        return c;
    }

    /// <summary>Ids of the effects this one starts.</summary>
    public IEnumerable<string> UsedEffects => SubEffects.Enabled ? SubEffects.Effects.Where(s => !s.Effect.IsEmpty).Select(s => s.Effect.Id!) : [];

    /// <summary>Turns a simple <see cref="ParticleEmitter2D"/> into an effect that looks the same.</summary>
    public static ParticleEffect FromEmitter(ParticleEmitter2D old, string name)
    {
        var e = new ParticleEffect { Name = name };
        var m = e.Main;
        (m.Duration, m.Loop, m.MaxParticles) = (Math.Clamp(old.Duration, 0.05f, 600), old.Loop, Math.Clamp(old.MaxParticles, 1, MaxParticles));
        static ParticleValue Between(float a, float b) => a == b ? a : (Math.Min(a, b), Math.Max(a, b));
        m.Lifetime = Between(Math.Clamp(old.LifetimeMin, 0.01f, 600), Math.Clamp(old.LifetimeMax, 0.01f, 600));
        m.Speed = Between(Math.Min(old.SpeedMin, 1000), Math.Min(old.SpeedMax, 1000));
        m.Space = old.WorldSpace ? ParticleSpace.World : ParticleSpace.Local;
        m.Seed = Math.Clamp(old.Seed, 0, 9999999);
        // The old emitter has a start and an end size and color. Both become "over lifetime" modules.
        float biggest = Math.Clamp(Math.Max(old.StartSize, old.EndSize), 0.0001f, 1000);
        m.Size = biggest;
        e.Size.Enabled = old.StartSize != old.EndSize;
        e.Size.Size = ParticleCurve.Line(old.StartSize / biggest, old.EndSize / biggest);
        e.Color.Enabled = true;
        e.Color.Colors = new ParticleGradient([(0, old.StartColor), (1, old.EndColor)], [(0, Math.Clamp(old.StartColor.A, 0, 1)), (1, Math.Clamp(old.EndColor.A, 0, 1))]);
        e.Emission.Rate = Math.Clamp(old.EmissionRate, 0, 10000);
        if (old.Burst > 0) e.Emission.Bursts.Add(new ParticleBurst { Count = Math.Min(old.Burst, 10000) });
        (e.Shape.Kind, e.Shape.Radius, e.Shape.Angle, e.Shape.Rotation) = (EmitterShape.Cone, 0, Math.Clamp(old.Spread, 0, 360), old.Direction - 90);
        e.Force.Enabled = old.Gravity != System.Numerics.Vector2.Zero;
        (e.Force.X, e.Force.Y) = (Math.Clamp(old.Gravity.X, -1000, 1000), Math.Clamp(old.Gravity.Y, -1000, 1000));
        e.Look.Texture = old.Texture;
        if (old.Texture.IsEmpty) e.Look.Shape = ParticleShape.Square;
        if (old.Frame >= 0) e.Look.FirstFrame = old.Frame;
        return e;
    }
}

/// <summary>
/// The project's effects (<c>Effects/**/*.effect.json</c>), indexed as <see cref="AssetType.ParticleEffect"/> assets. Also
/// holds the programs made from them, so objects that play the same effect share one.
/// </summary>
public sealed class ParticleEffectLibrary
{
    public const int MaxFiles = 4096;
    public const long MaxFileBytes = 1024 * 1024;
    private readonly Dictionary<string, ParticleEffect> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ParticleProgram> _programs = new(StringComparer.Ordinal);

    public static readonly AssetDatabase.DocumentIndexer Indexer = Index;

    public IReadOnlyCollection<ParticleEffect> All => _byId.Values;
    /// <summary>Goes up with every change, so running effects notice that they are out of date.</summary>
    public int Revision { get; private set; }

    public ParticleEffect? Get(string? id) => id is null ? null : _byId.GetValueOrDefault(id);

    /// <summary>Adds or replaces an effect. Also call it after changing one.</summary>
    public void Put(ParticleEffect e)
    {
        _byId[e.Id] = e;
        _programs.Clear(); // an effect can be part of others
        Revision++;
    }

    public void Remove(string id)
    {
        _byId.Remove(id);
        _programs.Clear();
        Revision++;
    }

    /// <summary>The program of an effect, made on first use. Null when there is no such effect.</summary>
    public ParticleProgram? ProgramOf(string? id)
    {
        if (Get(id) is not { } e) return null;
        if (!_programs.TryGetValue(e.Id, out var p)) _programs[e.Id] = p = ParticleProgram.Compile(e, this);
        return p;
    }

    public static ParticleEffectLibrary Load(string projectRoot, IssueList issues)
    {
        var lib = new ParticleEffectLibrary();
        foreach (var e in Scan(projectRoot, issues))
        {
            if (lib._byId.TryGetValue(e.Id, out var other))
            {
                issues.CurrentFile = e.RelativePath;
                issues.Error(ParticleIssueCodes.DuplicateEffect, $"Effect id '{e.Id}' is also used by '{other.RelativePath}'; this file is ignored.", "id", "Give each effect a unique id.");
                continue;
            }
            lib._byId[e.Id] = e;
        }
        issues.CurrentFile = null;
        return lib;
    }

    /// <summary>The library registered as a runtime service, or loaded from the project on first use.</summary>
    public static ParticleEffectLibrary For(GameServices game)
    {
        var lib = game.Get<ParticleEffectLibrary>();
        if (lib is null)
        {
            lib = game.ProjectRoot is { } root ? Load(root, new IssueList()) : new ParticleEffectLibrary();
            game.Register(lib);
        }
        return lib;
    }

    /// <summary>Checks the references between effects and to images. Problems inside a file were reported when it was indexed.</summary>
    public static void ValidateProject(GameProject project, IssueList issues)
    {
        var lib = Load(project.RootPath, new IssueList());
        foreach (var e in lib.All)
        {
            issues.CurrentFile = e.RelativePath;
            lib.Validate(e, project.Assets, issues);
        }
        issues.CurrentFile = null;
    }

    /// <summary>Checks one effect: images, other effects, and whether it can ever make a particle.</summary>
    public void Validate(ParticleEffect e, AssetDatabase? assets, IssueList issues)
    {
        void Image(AssetRef r, string path)
        {
            if (r.IsEmpty || assets is null) return;
            if (assets.Get(r.Id!) is not { } entry) issues.Error(ParticleIssueCodes.EffectReference, $"'{e.Name}' uses the image '{r.Id}', which does not exist.", path, "Pick another image, or clear the setting to use a built-in picture.");
            else if (entry.Type != AssetType.Texture) issues.Error(ParticleIssueCodes.EffectReference, $"'{e.Name}' uses '{entry.RelativePath}' as an image, but it is a {entry.Type}.", path, "Pick an image.");
        }
        Image(e.Look.Texture, "modules.look.texture");
        if (e.Trail.Enabled) Image(e.Trail.Texture, "modules.trail.texture");
        if (e.SubEffects.Enabled)
            for (int i = 0; i < e.SubEffects.Effects.Count; i++)
            {
                var s = e.SubEffects.Effects[i];
                var path = $"modules.subEffects.effects[{i}].effect";
                if (s.Effect.IsEmpty) issues.Warning(ParticleIssueCodes.EffectReference, $"'{e.Name}' has an entry under \"More effects\" without an effect.", path, "Pick an effect or remove the entry.");
                else if (Get(s.Effect.Id) is null) issues.Error(ParticleIssueCodes.EffectReference, $"'{e.Name}' adds the effect '{s.Effect.Id}', which does not exist.", path, "Pick another effect or remove the entry.");
            }
        if (DepthOf(e, []) is var depth && depth > ParticleProgram.MaxDepth)
            issues.Warning(ParticleIssueCodes.EffectDepth, depth == int.MaxValue
                    ? $"'{e.Name}' adds itself, directly or through another effect."
                    : $"'{e.Name}' adds effects that add effects, {depth} deep.",
                "modules.subEffects", $"Only {ParticleProgram.MaxDepth} levels are played; deeper ones are skipped.");
        bool rate = e.Emission.Enabled && (e.Emission.Rate.Range().High > 0 || e.Emission.RateOverDistance.Range().High > 0 || e.Emission.Bursts.Any(b => b.Count.Range().High > 0 && b.Time < e.Main.Duration));
        bool startedByOthers = _byId.Values.Any(o => o.SubEffects.Enabled && o.SubEffects.Effects.Any(s => s.When != SubEffectWhen.Together && s.Effect.Id == e.Id));
        if (!rate && !startedByOthers && !(e.SubEffects.Enabled && e.SubEffects.Effects.Any(s => s.When == SubEffectWhen.Together)))
            issues.Warning(ParticleIssueCodes.EmitsNothing, $"'{e.Name}' makes no particles on its own.", "modules.emission", "Set \"Per second\" above 0 or add a burst under Emission. Blocks can also emit particles.");
    }

    /// <summary>How many levels of effects an effect adds: 0 for none, 1 if it adds simple effects. <see cref="int.MaxValue"/> if it adds itself.</summary>
    public int DepthOf(string id) => Get(id) is { } e ? DepthOf(e, []) : 0;

    private int DepthOf(ParticleEffect e, HashSet<string> path)
    {
        if (!path.Add(e.Id)) return int.MaxValue;
        int deepest = 0;
        foreach (var id in e.UsedEffects)
            if (Get(id) is { } sub && path.Count < 64)
                deepest = Math.Max(deepest, DepthOf(sub, path) is var d && d == int.MaxValue ? d : d + 1);
        path.Remove(e.Id);
        return deepest;
    }

    private static IEnumerable<AssetEntry> Index(string projectRoot, IssueList issues)
    {
        var root = Path.GetFullPath(projectRoot);
        foreach (var e in Scan(root, issues))
            yield return new AssetEntry(e.Id, AssetType.ParticleEffect, e.RelativePath!, Path.Combine(root, e.RelativePath!.Replace('/', Path.DirectorySeparatorChar)),
                new AssetMeta { Id = e.Id, Type = AssetType.ParticleEffect });
    }

    private static List<ParticleEffect> Scan(string projectRoot, IssueList issues)
    {
        var result = new List<ParticleEffect>();
        string root;
        try { root = Path.GetFullPath(projectRoot); }
        catch (Exception) { return result; }
        var dir = ProjectPaths.ResolveInside(root, ParticleEffect.Folder);
        if (dir is null || !Directory.Exists(dir)) return result;
        List<string> files;
        try
        {
            if ((new DirectoryInfo(dir).Attributes & FileAttributes.ReparsePoint) != 0 && new DirectoryInfo(dir).LinkTarget is not null) return result;
            files = Directory.EnumerateFiles(dir, "*" + ParticleEffect.FileExtension, new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 16,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            }).Where(f => !f.Contains(".tmp-", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return result; }
        var saved = issues.CurrentFile;
        foreach (var file in files)
        {
            var rel = ProjectPaths.ToRelative(root, file);
            issues.CurrentFile = rel;
            try
            {
                var info = new FileInfo(file);
                if (info.LinkTarget is not null) continue; // never follow links out of the project
                if (info.Length > MaxFileBytes) { issues.Error(ParticleIssueCodes.InvalidEffect, "The effect file is too large."); continue; }
                if (ParticleEffect.Deserialize(File.ReadAllText(file), issues) is not { } e) continue;
                e.RelativePath = rel;
                result.Add(e);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { issues.Error(ParticleIssueCodes.InvalidEffect, $"Cannot read the effect: {ex.Message}"); }
        }
        issues.CurrentFile = saved;
        return result;
    }
}
