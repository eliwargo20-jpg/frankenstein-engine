namespace CrimsonCircle;

public enum RunState { Title, Playing, LevelUp, Paused, Inventory, Dead, Victory }

/// <summary>What happened in a run, for the summary at the end.</summary>
public sealed class RunStats
{
    public float DamageDealt { get; set; }
    public float DamageTaken { get; set; }
    public int Bosses { get; set; }
    public int Evolutions { get; set; }
    public int Chests { get; set; }
}

/// <summary>One card on the upgrade screen.</summary>
public sealed record Choice(string Title, string Description, string LevelText, Rarity Rarity, Shape Icon, Color Color, Action Take);

/// <summary>
/// Leads through the game: title, run, level-up, pause, end. Time stands still in every state but Playing, so menus never
/// cost health. Also owns experience, the offered upgrades, saving, and the progress between runs.
/// </summary>
[ComponentInfo("RunDirector", Category = "Crimson Circle", Description = "Starts and ends runs, counts experience, offers upgrades and saves. Put it first in the scene.")]
public sealed class RunDirector : Component
{
    [Property("Cards to choose from at a new level.", Min = 1, Max = 5)] public int ChoiceCount { get; set; } = 3;
    [Property("Experience for the first level.", Min = 1, Max = 10000)] public float FirstLevel { get; set; } = 6;
    [Property("Extra experience for every further level.", Min = 0, Max = 10000)] public float PerLevel { get; set; } = 5;
    [Property("Seed of the first run. 0 = a different one every time.")] public int FixedSeed { get; set; }
    [Property("Folder for saved games. Empty = the player's own app folder.")] public string SaveFolder { get; set; } = "";

    private World? _world;
    private World World => _world ??= CrimsonCircle.World.Of(this);
    private Dice _dice = new(1);
    private int _levelsWaiting, _chestsWaiting, _paid;

    public RunState State { get; private set; } = RunState.Title;
    public bool IsPlaying => State == RunState.Playing;
    public int Seed { get; private set; } = 1;
    public float Time { get; private set; }
    public int Level { get; private set; } = 1;
    public float Experience { get; private set; }
    public float ExperienceNeeded => MathF.Round(FirstLevel + (Level - 1) * PerLevel + MathF.Pow(Level - 1, 1.7f));
    public RunStats Stats { get; private set; } = new();
    public Progress Progress { get; private set; } = new();
    public SaveFiles Files { get; private set; } = new("");
    public IReadOnlyList<Choice> Choices { get; private set; } = [];
    public bool ChoosingFromChest { get; private set; }
    /// <summary>Something the player should know, for example that a saved game could not be read.</summary>
    public string Notice { get; private set; } = "";
    public int ShardsEarned => World.Swarm.Killed / 12 + (Level - 1) * 2 + Stats.Bosses * 25 + (int)(Time / 30);

    public override void OnStart()
    {
        Files = new SaveFiles(SaveFolder);
        Progress = Files.LoadProgress(out string notice);
        Notice = notice;
    }

    private bool _ready;
    public override void OnUpdate(float deltaTime)
    {
        if (Game is not { } game) return;
        if (!_ready) // all parts have started now; show a map behind the title
        {
            _ready = true;
            ApplySettings();
            Prepare(FixedSeed != 0 ? FixedSeed : NewSeed(), null);
            Enter(RunState.Title);
            return;
        }
        var input = game.Input;
        switch (State)
        {
            case RunState.Playing:
                Time += deltaTime;
                if (input.WasActionPressed("Pause")) Enter(RunState.Paused);
                else if (input.WasActionPressed("Inventory")) Enter(RunState.Inventory);
                else if (_levelsWaiting > 0) { _levelsWaiting--; Offer(false); }
                else if (_chestsWaiting > 0) { _chestsWaiting--; Offer(true); }
                break;
            case RunState.Paused when input.WasActionPressed("Pause"): Resume(); break;
            case RunState.Inventory when input.WasActionPressed("Pause") || input.WasActionPressed("Inventory"): Resume(); break;
        }
    }

    private void Enter(RunState state)
    {
        State = state;
        if (Game is { } game) game.Time.TimeScale = state == RunState.Playing ? 1 : 0;
    }

    public void Resume() { if (State is RunState.Paused or RunState.Inventory) Enter(RunState.Playing); }

    public static int NewSeed() => Random.Shared.Next(1, 999_999);

    // ------------------------------------------------------------------------------------------------ runs

    private void Prepare(int seed, Biome? biome)
    {
        Seed = seed;
        Time = Experience = 0;
        Level = 1;
        _levelsWaiting = _chestsWaiting = _paid = 0;
        Stats = new RunStats();
        _dice = new Dice(seed ^ 0x77);
        var w = World;
        w.Map.Build(seed, biome);
        foreach (GamePart part in new GamePart[] { w.Arsenal, w.Hero, w.Swarm, w.Waves, w.Shots, w.Zones, w.Pickups, w.Decals, w.Camera }) part.Clear();
    }

    /// <summary>Starts a new run. The same seed gives the same map.</summary>
    public void StartRun(int seed, string weapon = "", Biome? biome = null)
    {
        Files.DeleteRun();
        Prepare(seed, biome);
        var arsenal = World.Arsenal;
        if ((arsenal.Weapon(weapon) ?? arsenal.AllWeapons.FirstOrDefault(w => w.Starter) ?? arsenal.AllWeapons.FirstOrDefault()) is { } first) arsenal.Add(first);
        Notice = "";
        Enter(RunState.Playing);
        World.Decals.Say(World.Hero.Position + new Vector2(0, 1.2f), "SURVIVE", Ink.Crimson, true);
    }

    public bool CanContinue => Files.HasRun;

    /// <summary>Goes on with the saved run. Returns false and explains it in <see cref="Notice"/> when that is not possible.</summary>
    public bool ContinueRun()
    {
        var data = Files.LoadRun(out string notice);
        Notice = notice;
        if (data is null) return false;
        Prepare(data.Seed, data.Biome);
        (Time, Level, Experience, Stats, _paid, _levelsWaiting, _chestsWaiting) = (data.Time, Math.Max(1, data.Level), data.Experience, data.Stats, data.Paid, data.LevelsWaiting, data.ChestsWaiting);
        _dice.State = data.Dice == 0 ? 1 : data.Dice;
        Notice = RunData.Restore(data, World);
        Enter(RunState.Paused); // a moment to get ready
        return true;
    }

    /// <summary>Writes the run to disk. Returns false when that failed; the run then simply goes on.</summary>
    public bool SaveRun()
    {
        var data = RunData.Take(World);
        (data.Seed, data.Biome, data.Time, data.Level, data.Experience, data.Stats, data.Paid, data.LevelsWaiting, data.ChestsWaiting, data.Dice) =
            (Seed, World.Map.Data.Biome, Time, Level, Experience, Stats, _paid, _levelsWaiting, _chestsWaiting, _dice.State);
        bool saved = Files.SaveRun(data, out string notice);
        Notice = notice;
        return saved;
    }

    public void SaveAndLeave() { if (SaveRun()) Enter(RunState.Title); }

    /// <summary>Ends the run from the pause menu; what was earned is kept.</summary>
    public void GiveUp()
    {
        Pay();
        Files.DeleteRun();
        Enter(RunState.Dead);
    }

    public void ToTitle() => Enter(RunState.Title);

    public void HeroDied()
    {
        if (State != RunState.Playing) return;
        Pay();
        Files.DeleteRun();
        World.Sounds.Play("explode", 1);
        Enter(RunState.Dead);
    }

    public void BossDefeated(EnemyDefinition kind, Vector2 at)
    {
        Stats.Bosses++;
        World.Pickups.Drop(PickupKind.Chest, at);
        World.Pickups.Drop(PickupKind.Heart, at + new Vector2(1.2f, 0));
        World.Pickups.Drop(PickupKind.Magnet, at - new Vector2(1.2f, 0));
        World.Shots.ClearHostile(at, 100);
        if (Stats.Bosses != World.Waves.BossesToWin) return;
        Progress.Wins++;
        Pay();
        Enter(RunState.Victory);
    }

    /// <summary>After winning: the run goes on and gets harder until the player falls.</summary>
    public void PlayOn() { if (State == RunState.Victory) Enter(RunState.Playing); }

    private void Pay()
    {
        int now = ShardsEarned - _paid;
        _paid += now;
        Progress.Shards += now;
        Progress.BestTime = MathF.Max(Progress.BestTime, Time);
        Progress.BestLevel = Math.Max(Progress.BestLevel, Level);
        Progress.Runs++;
        Store();
    }

    // ------------------------------------------------------------------------------------------------ levels

    public void GainExperience(float amount)
    {
        Experience += amount * (1 + World.Hero.Get(Stat.Experience));
        while (Experience >= ExperienceNeeded)
        {
            Experience -= ExperienceNeeded;
            Level++;
            _levelsWaiting++;
            World.Hero.Heal(World.Hero.MaxHealth * 0.04f);
            World.Decals.Ring(World.Hero.Position, 6, Ink.Gold, 0.5f);
            World.Fx.Play("Critical", World.Hero.Position, Vector2.UnitY, 24, 1.5f);
            World.Sounds.Play("level", 0.9f);
        }
    }

    public void OpenChest() { Stats.Chests++; _chestsWaiting++; World.Sounds.Play("level", 0.8f); }

    private void Offer(bool chest)
    {
        ChoosingFromChest = chest;
        Choices = MakeChoices(ChoiceCount);
        Enter(RunState.LevelUp);
    }

    public void Pick(int index)
    {
        if (State != RunState.LevelUp || (uint)index >= (uint)Choices.Count) return;
        Choices[index].Take();
        Choices = [];
        World.Sounds.Play("pick", 0.7f);
        Enter(RunState.Playing);
    }

    private static float WeightOf(Rarity r) => r switch { Rarity.Common => 60, Rarity.Rare => 30, Rarity.Epic => 12, _ => 4 };

    /// <summary>Evolutions that are ready come first; the rest is drawn at random from everything that can still get better.</summary>
    public List<Choice> MakeChoices(int count)
    {
        var a = World.Arsenal;
        var chosen = new List<Choice>();
        foreach (var (_, from, to) in a.ReadyEvolutions())
            if (chosen.Count < count)
                chosen.Add(new Choice(to.Name, to.Description, $"{from.Kind.Name} evolves", Rarity.Legendary, to.Icon, to.Color, () => { a.Evolve(from, to); Stats.Evolutions++; }));

        var pool = new List<(float Weight, Choice Choice)>();
        foreach (var slot in a.Weapons)
            if (slot.Level < slot.Kind.MaxLevel)
                pool.Add((WeightOf(slot.Kind.Rarity) * 1.5f, new Choice(slot.Kind.Name, NextLevel(a, slot), $"Level {slot.Level} > {slot.Level + 1}", slot.Kind.Rarity, slot.Kind.Icon, slot.Kind.Color, () => a.Add(slot.Kind))));
        if (a.Weapons.Count < a.MaxWeapons)
            foreach (var k in a.AllWeapons)
                if (!k.Evolved && a.Owned(k) is null && !a.Evolutions.Any(e => Same(e.Weapon, k.Name) && a.Weapons.Any(w => Same(w.Kind.Name, e.Result))))
                    pool.Add((WeightOf(k.Rarity) * 0.7f, new Choice(k.Name, k.Description, "New weapon", k.Rarity, k.Icon, k.Color, () => a.Add(k))));
        foreach (var u in a.AllUpgrades)
        {
            int level = a.LevelOf(u);
            if (level >= u.MaxLevel || (level == 0 && a.Passives.Count >= a.MaxPassives)) continue;
            // An upgrade that one of the weapons needs to evolve comes up more often.
            bool needed = a.Evolutions.Any(e => Same(e.Upgrade, u.Name) && level < e.UpgradeLevel && a.Weapons.Any(w => Same(w.Kind.Name, e.Weapon)));
            pool.Add((WeightOf(u.Rarity) * (needed ? 4 : 1.2f), new Choice(u.Name, u.Description, level == 0 ? "New upgrade" : $"Level {level} > {level + 1}", u.Rarity, u.Icon, u.Color, () => a.Add(u))));
        }
        while (chosen.Count < count && pool.Count > 0)
        {
            float left = _dice.Float() * pool.Sum(p => p.Weight);
            int i = 0;
            while (i < pool.Count - 1 && (left -= pool[i].Weight) > 0) i++;
            chosen.Add(pool[i].Choice);
            pool.RemoveAt(i);
        }
        if (chosen.Count < count) chosen.Add(new Choice("Fresh Blood", "Heals 40 % of your health.", "Right now", Rarity.Common, Shape.Drop, Ink.Crimson, () => World.Hero.Heal(World.Hero.MaxHealth * 0.4f)));
        return chosen;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string NextLevel(Arsenal a, WeaponSlot slot)
    {
        var (now, next) = (a.PowerOf(slot), a.PowerOf(slot, slot.Level + 1));
        var parts = new List<string> { $"Damage {now.Blow.Damage:0} > {next.Blow.Damage:0}" };
        if (next.Count > now.Count) parts.Add($"Count {now.Count} > {next.Count}");
        if (next.Jumps > now.Jumps) parts.Add($"Jumps {now.Jumps} > {next.Jumps}");
        if (next.Cooldown < now.Cooldown * 0.995f) parts.Add($"{(now.Cooldown / next.Cooldown - 1) * 100:0} % faster");
        return string.Join("\n", parts);
    }

    // ------------------------------------------------------------------------------------------------ between runs

    /// <summary>Buys one level of a permanent upgrade.</summary>
    public bool Buy(UpgradeDefinition perk)
    {
        int level = Progress.LevelOf(perk.Name), price = perk.PriceOf(level + 1);
        if (level >= perk.MaxLevel || Progress.Shards < price) return false;
        Progress.Shards -= price;
        Progress.Perks[perk.Name] = level + 1;
        World.Hero.Recalculate();
        World.Sounds.Play("pick", 0.7f);
        Store();
        return true;
    }

    public void Store()
    {
        if (!Files.SaveProgress(Progress, out string notice)) Notice = notice;
    }

    public void ApplySettings()
    {
        World.Sounds.Volume = Progress.Volume;
        World.Camera.ShakeStrength = Progress.Shake ? 1 : 0;
        World.Fx.Quality = Progress.Particles;
        World.Decals.ShowNumbers = Progress.Numbers;
    }
}
