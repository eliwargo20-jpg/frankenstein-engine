using System.IO;
using System.Text.Json;

namespace CrimsonCircle;

/// <summary>What stays between runs.</summary>
public sealed class Progress
{
    public int Version { get; set; } = 1;
    public int Shards { get; set; }
    public int Runs { get; set; }
    public int Wins { get; set; }
    public int BestLevel { get; set; }
    public float BestTime { get; set; }
    public Dictionary<string, int> Perks { get; set; } = new();
    public string Weapon { get; set; } = "";
    public float Volume { get; set; } = 0.6f;
    public float Particles { get; set; } = 1;
    public bool Shake { get; set; } = true;
    public bool Numbers { get; set; } = true;

    public int LevelOf(string perk) => Perks.GetValueOrDefault(perk);
}

/// <summary>A saved run. The map is not in it: it is built again from the seed.</summary>
public sealed class RunData
{
    public sealed record Owned(string Name, int Level, float Dealt);
    public sealed record Foe(string Name, float X, float Y, float Health, float MaxHealth, float Damage, bool Elite);
    public sealed record Item(PickupKind Kind, float X, float Y, float Value, int Place);

    public int Version { get; set; } = 1;
    public int Seed { get; set; }
    public Biome Biome { get; set; }
    public float Time { get; set; }
    public int Level { get; set; } = 1;
    public float Experience { get; set; }
    public RunStats Stats { get; set; } = new();
    public int Paid { get; set; }
    public int LevelsWaiting { get; set; }
    public int ChestsWaiting { get; set; }
    public uint Dice { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Health { get; set; }
    public int Killed { get; set; }
    public WaveState Waves { get; set; } = new();
    public List<Owned> Weapons { get; set; } = [];
    public List<Owned> Upgrades { get; set; } = [];
    public List<Foe> Enemies { get; set; } = [];
    public List<Item> Items { get; set; } = [];

    public static RunData Take(World w)
    {
        var data = new RunData { X = w.Hero.Position.X, Y = w.Hero.Position.Y, Health = w.Hero.Health, Waves = w.Waves.Remember(), Killed = w.Swarm.Killed };
        data.Weapons.AddRange(w.Arsenal.Weapons.Select(s => new Owned(s.Kind.Name, s.Level, s.Dealt)));
        data.Upgrades.AddRange(w.Arsenal.Passives.Select(s => new Owned(s.Kind.Name, s.Level, 0)));
        foreach (var e in w.Swarm.All) if (!e.Dead) data.Enemies.Add(new Foe(e.Kind.Name, e.Position.X, e.Position.Y, e.Health, e.MaxHealth, e.Damage, e.Elite));
        data.Items.AddRange(w.Pickups.All.ToArray().Select(p => new Item(p.Kind, p.Position.X, p.Position.Y, p.Value, p.Place)));
        return data;
    }

    /// <summary>Puts everything back. Returns what could not be restored, for example a weapon that was removed from the game.</summary>
    public static string Restore(RunData data, World w)
    {
        var lost = new List<string>();
        foreach (var o in data.Weapons)
            if (w.Arsenal.Weapon(o.Name) is { } kind) w.Arsenal.Weapons.Add(new WeaponSlot(kind, Math.Clamp(o.Level, 1, kind.MaxLevel)) { Dealt = o.Dealt }); else lost.Add(o.Name);
        foreach (var o in data.Upgrades)
            if (w.Arsenal.Upgrade(o.Name) is { } kind) w.Arsenal.Passives.Add(new PassiveSlot(kind, Math.Clamp(o.Level, 1, kind.MaxLevel))); else lost.Add(o.Name);
        w.Hero.Recalculate();
        w.Hero.Position = w.Map.Data.PushOut(new Vector2(data.X, data.Y), w.Hero.Radius);
        w.Hero.Health = Math.Clamp(data.Health, 1, w.Hero.MaxHealth);
        w.Map.Data.FindWaysTo(w.Hero.Position);
        foreach (var f in data.Enemies)
            if (w.Swarm.Kind(f.Name) is not { } kind) { if (!lost.Contains(f.Name)) lost.Add(f.Name); }
            else if (w.Swarm.Spawn(kind, new Vector2(f.X, f.Y), 1, f.Elite) is >= 0 and var i)
            {
                ref var e = ref w.Swarm[i];
                (e.Health, e.MaxHealth, e.Damage, e.Age) = (f.Health, f.MaxHealth, f.Damage, 1);
            }
        w.Swarm.SetKilled(data.Killed);
        w.Waves.Recall(data.Waves);
        w.Pickups.Restore(data.Items);
        w.Camera.Clear();
        return lost.Count == 0 ? "" : "Not in the game any more: " + string.Join(", ", lost);
    }
}

/// <summary>
/// The two files of the game: the progress and the saved run. They are written to a temporary file first, so a crash never
/// leaves half a file. A file that cannot be read is kept under another name instead of being overwritten.
/// </summary>
public sealed class SaveFiles
{
    /// <summary>When set, all saved games go here. Used by tests, so they never touch the player's own files.</summary>
    public const string FolderVariable = "CRIMSON_CIRCLE_SAVES";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public SaveFiles(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) folder = Environment.GetEnvironmentVariable(FolderVariable) ?? "";
        Folder = string.IsNullOrWhiteSpace(folder) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Frankenstein Engine Games", "Crimson Circle") : folder;
    }

    public string Folder { get; }
    public string ProgressPath => Path.Combine(Folder, "progress.json");
    public string RunPath => Path.Combine(Folder, "run.json");
    public bool HasRun => File.Exists(RunPath);

    public Progress LoadProgress(out string notice) => Load<Progress>(ProgressPath, "progress", p => p.Version == 1 && p.Perks is not null, out notice) ?? new Progress();
    public RunData? LoadRun(out string notice) => Load<RunData>(RunPath, "saved run", r => r.Version == 1 && r.Seed != 0 && r.Weapons is not null && float.IsFinite(r.X) && float.IsFinite(r.Y), out notice);
    public bool SaveProgress(Progress progress, out string notice) => Save(ProgressPath, progress, "progress", out notice);
    public bool SaveRun(RunData run, out string notice) => Save(RunPath, run, "run", out notice);

    public void DeleteRun()
    {
        try { File.Delete(RunPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("crimson", $"The finished run could not be removed: {e.Message}"); }
    }

    private static bool Save<T>(string path, T data, string what, out string notice)
    {
        notice = "";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SafeFile.WriteAllText(path, JsonSerializer.Serialize(data, Json));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            notice = $"Your {what} could not be saved: {e.Message}";
            Log.Warn("crimson", notice);
            return false;
        }
    }

    private static T? Load<T>(string path, string what, Func<T, bool> valid, out string notice) where T : class
    {
        notice = "";
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonSerializer.Deserialize<T>(SafeFile.ReadAllTextLimited(path), Json) is { } data && valid(data)) return data;
        }
        catch (JsonException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            notice = $"Your {what} could not be opened: {e.Message}";
            return null;
        }
        string kept = path + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        try { File.Move(path, kept, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { kept = path; }
        notice = $"Your {what} is damaged. The file was kept as {Path.GetFileName(kept)}.";
        Log.Warn("crimson", notice);
        return null;
    }
}
