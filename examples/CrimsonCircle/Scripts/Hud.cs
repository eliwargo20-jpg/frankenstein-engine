using Tessera.Rendering2D;

namespace CrimsonCircle;

/// <summary>Draws bars and menus, and turns clicks and keys into choices. Every menu works with the mouse and with the keyboard.</summary>
[ComponentInfo("Hud", Category = "Crimson Circle", Description = "Health, experience, weapons, timer, boss bar and all menus of the game.")]
public sealed class Hud : Component, ISpriteSource2D
{
    private sealed record Item(Vector2 Center, Vector2 Size, string Title, Action Do, string Text = "", string Note = "", Shape? Icon = null, Color? Color = null, bool Enabled = true, string Tag = "");
    private enum Page { Main, Shop, Settings }

    private World? _world;
    private World World => _world ??= CrimsonCircle.World.Of(this);
    private readonly List<Item> _items = [];
    private int _selected;
    private Page _page;
    private RunState _shown = (RunState)(-1);
    private int _starter, _biome = -1;
    private Vector2 _mouse;
    private float _open;

    /// <summary>Titles of the buttons on screen, for tests.</summary>
    public IReadOnlyList<string> Buttons => _items.Select(i => i.Title).ToList();
    /// <summary>Where a button is on the screen, in pixels.</summary>
    public Vector2 PixelOf(string title)
    {
        var at = _items.First(i => i.Title.StartsWith(title, StringComparison.OrdinalIgnoreCase)).Center;
        var size = Game!.ScreenSize;
        return new Vector2((at.X / (10 * size.X / size.Y) + 0.5f) * size.X, (0.5f - at.Y / 10) * size.Y);
    }

    public override void OnUpdate(float deltaTime)
    {
        if (Game is not { } game) return;
        var run = World.Run;
        if (run.State != _shown) { _shown = run.State; _page = Page.Main; _selected = 0; _open = 0; }
        _open += game.Time.UnscaledDeltaTime;
        Build(run);
        if (_items.Count == 0) return;
        _selected = Math.Clamp(_selected, 0, _items.Count - 1);

        var (input, size) = (game.Input, game.ScreenSize);
        var mouse = new Vector2((input.MousePosition.X / size.X - 0.5f) * 10 * size.X / size.Y, (0.5f - input.MousePosition.Y / size.Y) * 10);
        int over = _items.FindIndex(i => MathF.Abs(mouse.X - i.Center.X) < i.Size.X / 2 && MathF.Abs(mouse.Y - i.Center.Y) < i.Size.Y / 2);
        if (over >= 0 && mouse != _mouse) _selected = over;
        _mouse = mouse;
        if (input.WasKeyPressed(Key.Down) || input.WasKeyPressed(Key.Right) || input.WasKeyPressed(Key.S) || input.WasKeyPressed(Key.D)) _selected = (_selected + 1) % _items.Count;
        if (input.WasKeyPressed(Key.Up) || input.WasKeyPressed(Key.Left) || input.WasKeyPressed(Key.W) || input.WasKeyPressed(Key.A)) _selected = (_selected + _items.Count - 1) % _items.Count;
        int pick = -1;
        // The fire button is often still held when a menu opens, so clicks count only after a moment.
        if (_open > 0.25f && over >= 0 && input.WasMousePressed(MouseButton.Left)) pick = over;
        else if (input.WasActionPressed("Confirm")) pick = _selected;
        if (run.State == RunState.LevelUp)
            for (int i = 0; i < Math.Min(5, _items.Count); i++) if (input.WasKeyPressed(Key.D1 + i)) pick = i;
        if (pick >= 0 && _items[pick].Enabled) { World.Sounds.Play("pick", 0.4f); _items[pick].Do(); _open = 0.3f; Build(run); }
    }

    // ------------------------------------------------------------------------------------------------ menus

    private void Build(RunDirector run)
    {
        _items.Clear();
        if (_page == Page.Settings) { BuildSettings(run); return; }
        switch (run.State)
        {
            case RunState.Title when _page == Page.Shop: BuildShop(run); break;
            case RunState.Title: BuildTitle(run); break;
            case RunState.LevelUp:
                float width = 3.7f, gap = 0.35f, left = -(run.Choices.Count - 1) * (width + gap) / 2;
                for (int i = 0; i < run.Choices.Count; i++)
                {
                    var c = run.Choices[i];
                    int n = i;
                    _items.Add(new Item(new Vector2(left + i * (width + gap), -0.4f), new Vector2(width, 5), c.Title, () => run.Pick(n), c.Description, c.LevelText, c.Icon, c.Color, true, c.Rarity.ToString()));
                }
                break;
            case RunState.Paused:
                Column(1.2f, ("Keep playing", run.Resume), ("Settings", () => Show(Page.Settings)), ("Save and leave", run.SaveAndLeave), ("End this run", run.GiveUp));
                break;
            case RunState.Dead: Column(-3.1f, ("Play again", () => StartRun(run)), ("Title screen", run.ToTitle)); break;
            case RunState.Victory: Column(-2.9f, ("Keep fighting", run.PlayOn), ("Title screen", () => { run.Files.DeleteRun(); run.ToTitle(); })); break;
        }
    }

    private void Show(Page page) { _page = page; _selected = 0; }

    private void Column(float top, params (string Title, Action Do)[] items)
    {
        for (int i = 0; i < items.Length; i++) _items.Add(new Item(new Vector2(0, top - i * 0.8f), new Vector2(4.4f, 0.66f), items[i].Title, items[i].Do));
    }

    private void StartRun(RunDirector run)
    {
        var starters = World.Arsenal.AllWeapons.Where(w => w.Starter).ToList();
        if (starters.Count > 0) { run.Progress.Weapon = starters[_starter % starters.Count].Name; run.Store(); }
        run.StartRun(run.FixedSeed != 0 ? run.FixedSeed : RunDirector.NewSeed(), run.Progress.Weapon, _biome < 0 ? null : (Biome)_biome);
    }

    private void BuildTitle(RunDirector run)
    {
        var starters = World.Arsenal.AllWeapons.Where(w => w.Starter).ToList();
        if (_starter == 0 && run.Progress.Weapon.Length > 0) _starter = Math.Max(0, starters.FindIndex(w => w.Name == run.Progress.Weapon));
        var items = new List<(string, Action)>();
        if (run.CanContinue) items.Add(("Continue run", () => run.ContinueRun()));
        items.Add((run.CanContinue ? "New run (ends the saved one)" : "New run", () => StartRun(run)));
        if (starters.Count > 0) items.Add(($"Weapon: {starters[_starter % starters.Count].Name}", () => { _starter = (_starter + 1) % starters.Count; run.Progress.Weapon = starters[_starter].Name; }));
        items.Add(($"Map: {(_biome < 0 ? "Surprise me" : NameOf((Biome)_biome))}", () => _biome = _biome >= 3 ? -1 : _biome + 1));
        items.Add(($"Blood altar ({run.Progress.Shards} shards)", () => Show(Page.Shop)));
        items.Add(("Settings", () => Show(Page.Settings)));
        Column(0.75f, items.ToArray());
    }

    public static string NameOf(Biome b) => b switch { Biome.BloodCrypt => "Blood Crypt", Biome.CorruptedForest => "Corrupted Forest", Biome.ArcaneRuins => "Arcane Ruins", _ => "Ashlands" };

    private void BuildShop(RunDirector run)
    {
        var perks = World.Arsenal.Perks;
        for (int i = 0; i < perks.Count; i++)
        {
            var p = perks[i];
            int level = run.Progress.LevelOf(p.Name), price = p.PriceOf(level + 1);
            bool full = level >= p.MaxLevel;
            _items.Add(new Item(new Vector2((i % 2 == 0 ? -1 : 1) * 3.3f, 1.9f - i / 2 * 1.35f), new Vector2(6.3f, 1.15f), p.Name, () => run.Buy(p), p.Description, full ? "Full" : $"{price} shards", p.Icon, p.Color, !full && run.Progress.Shards >= price, $"{level}/{p.MaxLevel}"));
        }
        _items.Add(new Item(new Vector2(0, -4), new Vector2(4.4f, 0.66f), "Back", () => Show(Page.Main)));
    }

    private void BuildSettings(RunDirector run)
    {
        var p = run.Progress;
        void Change(Action change) { change(); run.ApplySettings(); run.Store(); }
        Column(1.4f,
            ($"Sound: {p.Volume * 100:0} %", () => Change(() => p.Volume = p.Volume > 0.95f ? 0 : MathF.Min(1, MathF.Round(p.Volume * 5 + 1) / 5))),
            ($"Particles: {p.Particles * 100:0} %", () => Change(() => p.Particles = p.Particles >= 1 ? 0.25f : p.Particles >= 0.5f ? 1 : 0.5f)),
            ($"Screen shake: {(p.Shake ? "on" : "off")}", () => Change(() => p.Shake = !p.Shake)),
            ($"Damage numbers: {(p.Numbers ? "on" : "off")}", () => Change(() => p.Numbers = !p.Numbers)),
            ("Back", () => Show(Page.Main)));
    }

    // ------------------------------------------------------------------------------------------------ drawing

    private static readonly Vector2 Middle = new(0.5f), LeftEdge = new(0, 0.5f), RightEdge = new(1, 0.5f);

    private static void Write(Brush b, string text, Vector2 at, float size, Color color, Vector2? pivot = null, float maxWidth = 0, float align = 0.5f)
    {
        var t = Words.Of(text, size, maxWidth, align);
        b.Text(t, at + new Vector2(0.025f, -0.03f), pivot ?? Middle, Ink.Black.Fade(color.A));
        b.Text(t, at, pivot ?? Middle, color);
    }

    private static void Bar(Brush b, Vector2 center, float width, float height, float part, Color color)
    {
        b.Draw(Shape.Square, center, width + 0.12f, height + 0.12f, 0, Ink.Black);
        b.Draw(Shape.Square, center, width, height, 0, Color.Parse("#3A3F4D"));
        part = Math.Clamp(part, 0, 1);
        if (part > 0) b.Draw(Shape.Square, center - new Vector2(width * (1 - part) / 2, 0), width * part, height, 0, color);
    }

    /// <summary>A slot with bracket corners, like the inventory slots of the reference video.</summary>
    private static void Slot(Brush b, Vector2 at, float size, Color corners)
    {
        b.Draw(Shape.Square, at, size, 0, Ink.Black.Fade(0.35f));
        float h = size / 2, arm = size * 0.28f, w = size * 0.085f;
        for (int k = 0; k < 4; k++)
        {
            var s = new Vector2(k % 2 == 0 ? -1 : 1, k < 2 ? -1 : 1);
            var c = at + s * h;
            b.Line(c + new Vector2(s.X * w / 2, 0), c - new Vector2(s.X * arm, 0), w, corners);
            b.Line(c + new Vector2(0, s.Y * w / 2), c - new Vector2(0, s.Y * arm), w, corners);
        }
    }

    private static string Clock(float time) => $"{(int)time / 60}:{(int)time % 60:00}";

    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (Game is null) return;
        var b = new Brush(queue, 100, 0, true);
        var run = World.Run;
        float half = 5 * queue.Aspect;
        if (run.State != RunState.Title) DrawBars(b, run, half);
        if (run.State == RunState.Playing)
        {
            if (World.Hero.Health < World.Hero.MaxHealth * 0.3f)
                for (int s = -1; s <= 1; s += 2) b.Draw(Shape.Halo, new Vector2(s * half, 0), 5, 14, 0, Ink.Crimson.Fade(0.28f + 0.12f * MathF.Sin((float)Game.Time.Time * 6)));
            return;
        }
        b.Draw(Shape.Square, Vector2.Zero, half * 2 + 1, 11, 0, Ink.Navy.Fade(run.State is RunState.Title ? 0.62f : 0.72f));
        if (_page == Page.Settings) Write(b, "Settings", new Vector2(0, 3), 0.8f, Ink.White);
        else
            switch (run.State)
            {
                case RunState.Title: DrawTitle(b, run); break;
                case RunState.LevelUp:
                    Write(b, run.ChoosingFromChest ? "TREASURE!" : $"LEVEL {run.Level}", new Vector2(0, 3.6f), 0.9f, Ink.Gold);
                    Write(b, "Choose one. Click it or press its number.", new Vector2(0, 2.8f), 0.32f, Ink.Grey);
                    break;
                case RunState.Paused:
                    Write(b, "PAUSED", new Vector2(0, 2.9f), 0.9f, Ink.White);
                    Write(b, $"Map seed {run.Seed}", new Vector2(0, 2.15f), 0.32f, Ink.Grey);
                    break;
                case RunState.Inventory: DrawInventory(b, run); break;
                case RunState.Dead: DrawSummary(b, run, "YOU FELL", Ink.Crimson); break;
                case RunState.Victory: DrawSummary(b, run, "THE CIRCLE IS BROKEN", Ink.Gold); break;
            }
        for (int i = 0; i < _items.Count; i++) DrawItem(b, _items[i], i == _selected, i, run.State == RunState.LevelUp);
        if (run.Notice.Length > 0) Write(b, run.Notice, new Vector2(0, -4.7f), 0.28f, Ink.Gold);
    }

    private static void DrawItem(Brush b, Item item, bool selected, int index, bool numbered)
    {
        var frame = item.Enabled ? selected ? Ink.White : Color.Parse("#4A5166") : Color.Parse("#2C3142");
        b.Panel(item.Center, item.Size + new Vector2(0.09f), 0.1f, frame);
        b.Panel(item.Center, item.Size, 0.08f, selected ? Color.Parse("#20273A") : Color.Parse("#141926"));
        var text = item.Enabled ? Ink.White : Ink.Grey.Fade(0.6f);
        var color = item.Color ?? Ink.White;
        if (item.Size.Y > 2)
        {
            var top = item.Center + new Vector2(0, item.Size.Y / 2);
            var rare = item.Tag switch { "Rare" => Ink.Electric, "Epic" => Ink.Arcane, "Legendary" => Ink.Gold, _ => Ink.Grey };
            b.Draw(Shape.Square, top - new Vector2(0, 0.06f), item.Size.X, 0.12f, 0, rare);
            Slot(b, top - new Vector2(0, 1.2f), 1.3f, rare);
            if (item.Icon is { } icon) b.Outlined(icon, top - new Vector2(0, 1.2f), 0.85f, icon == Shape.Drop ? MathF.PI / 2 : 0, color, 0.07f);
            Write(b, item.Title, top - new Vector2(0, 2.25f), 0.4f, text, maxWidth: item.Size.X - 0.3f);
            Write(b, item.Note, top - new Vector2(0, 2.75f), 0.28f, rare);
            Write(b, item.Text, top - new Vector2(0, 3.05f), 0.28f, Ink.Bone, new Vector2(0.5f, 1), item.Size.X - 0.5f);
            Write(b, item.Tag + (numbered ? $"   [{index + 1}]" : ""), item.Center - new Vector2(0, item.Size.Y / 2 - 0.25f), 0.24f, rare);
        }
        else if (item.Icon is { } icon)
        {
            var left = item.Center - new Vector2(item.Size.X / 2, 0);
            b.Outlined(icon, left + new Vector2(0.55f, 0), 0.6f, icon == Shape.Drop ? MathF.PI / 2 : 0, color, 0.06f);
            Write(b, item.Title, left + new Vector2(1.1f, 0.25f), 0.34f, text, LeftEdge);
            Write(b, item.Text, left + new Vector2(1.1f, -0.2f), 0.25f, Ink.Grey, LeftEdge);
            Write(b, item.Note, left + new Vector2(item.Size.X - 0.25f, 0.25f), 0.28f, item.Enabled ? Ink.Gold : Ink.Grey, RightEdge);
            Write(b, item.Tag, left + new Vector2(item.Size.X - 0.25f, -0.2f), 0.25f, Ink.Grey, RightEdge);
        }
        else Write(b, item.Title, item.Center, 0.36f, text);
    }

    private void DrawTitle(Brush b, RunDirector run)
    {
        float time = (float)Game!.Time.FrameCount / 60;
        if (_page == Page.Shop)
        {
            Write(b, "BLOOD ALTAR", new Vector2(0, 4.1f), 0.8f, Ink.Crimson);
            Write(b, $"{run.Progress.Shards} blood shards. These upgrades stay for every run.", new Vector2(0, 3.3f), 0.3f, Ink.Bone);
            return;
        }
        b.Draw(Shape.RuneWheel, new Vector2(0, 2.9f), 4.6f, time * 0.15f, Ink.Crimson.Fade(0.35f));
        Write(b, "CRIMSON CIRCLE", new Vector2(0, 3.05f), 1.25f, Ink.White);
        Write(b, "Walk: WASD    Aim and fire: mouse    Dash: Space    Blood nova: E    Fists: 1    Weapon: 2    Inventory: Tab    Pause: Esc", new Vector2(0, 1.85f), 0.25f, Ink.Grey);
        if (run.Progress.Runs > 0) Write(b, $"Best time {Clock(run.Progress.BestTime)}    Best level {run.Progress.BestLevel}    Wins {run.Progress.Wins}", new Vector2(0, -4.2f), 0.28f, Ink.Grey);
    }

    private void DrawBars(Brush b, RunDirector run, float half)
    {
        var (hero, arsenal) = (World.Hero, World.Arsenal);
        // Experience over the whole width, then level, time and wave.
        Bar(b, new Vector2(0, 4.86f), half * 2 - 0.3f, 0.16f, run.Experience / run.ExperienceNeeded, Ink.Electric);
        Write(b, $"Level {run.Level}", new Vector2(-half + 0.2f, 4.45f), 0.36f, Ink.White, LeftEdge);
        Write(b, Clock(run.Time), new Vector2(0, 4.35f), 0.56f, Ink.White);
        Write(b, $"Wave {World.Waves.Wave}", new Vector2(0, 3.92f), 0.27f, Ink.Bone);
        Write(b, $"{World.Swarm.Killed} defeated", new Vector2(half - 0.2f, 4.45f), 0.32f, Ink.Bone, RightEdge);

        int boss = World.Waves.BossIndex();
        if (boss >= 0)
        {
            ref var e = ref World.Swarm[boss];
            Write(b, e.Kind.Name, new Vector2(0, 3.5f), 0.34f, Ink.Mix(e.Kind.Color, Ink.White, 0.4f));
            Bar(b, new Vector2(0, 3.18f), 8, 0.22f, e.HealthPart, e.Kind.Color);
            for (int k = 1; k < 3; k++) b.Draw(Shape.Square, new Vector2(-4 + 8 * k / 3f, 3.18f), 0.06f, 0.22f, 0, Ink.Black);
        }

        // Health at the bottom in the middle.
        float part = hero.Health / MathF.Max(1, hero.MaxHealth);
        Bar(b, new Vector2(0, -4.6f), 5.4f, 0.4f, part, part < 0.3f ? Ink.Crimson : Ink.White);
        Write(b, $"{MathF.Ceiling(hero.Health):0} / {hero.MaxHealth:0}", new Vector2(0, -4.6f), 0.28f, part < 0.45f ? Ink.White : Ink.Bone);
        Ready(b, new Vector2(-3.3f, -4.55f), hero.DashWait / MathF.Max(0.01f, hero.DashCooldown), "Space", Shape.Crescent, Ink.Electric);
        Ready(b, new Vector2(3.3f, -4.55f), hero.SpecialWait / MathF.Max(0.01f, hero.SpecialCooldown), "E", Shape.Drop, Ink.Crimson);

        for (int i = 0; i < arsenal.MaxWeapons; i++)
        {
            var at = new Vector2(half - 0.6f - i % 3 * 0.98f, -4.4f + i / 3 * 0.98f);
            bool used = i < arsenal.Weapons.Count;
            Slot(b, at, 0.8f, used && arsenal.Weapons[i] == arsenal.Main && !hero.HandsOnly ? Ink.White : Ink.Black);
            if (!used) continue;
            var w = arsenal.Weapons[i];
            b.Outlined(w.Kind.Icon, at, 0.5f, w.Kind.Icon == Shape.Drop ? MathF.PI / 2 : 0, w.Kind.Color, 0.05f);
            Write(b, w.Kind.Evolved ? "*" : w.Level.ToString(), at + new Vector2(0.28f, -0.26f), 0.26f, Ink.White);
        }
        for (int i = 0; i < arsenal.Passives.Count; i++)
        {
            var at = new Vector2(-half + 0.45f + i % 4 * 0.62f, -4.5f + i / 4 * 0.62f);
            var p = arsenal.Passives[i];
            Slot(b, at, 0.5f, Ink.Black);
            b.Outlined(p.Kind.Icon, at, 0.28f, p.Kind.Icon == Shape.Drop ? MathF.PI / 2 : 0, p.Kind.Color, 0.04f);
            Write(b, p.Level.ToString(), at + new Vector2(0.18f, -0.16f), 0.2f, Ink.White);
        }
    }

    private static void Ready(Brush b, Vector2 at, float left, string key, Shape icon, Color color)
    {
        left = Math.Clamp(left, 0, 1);
        Slot(b, at, 0.62f, left <= 0 ? Ink.White : Ink.Black);
        b.Outlined(icon, at, 0.36f, icon == Shape.Drop ? MathF.PI / 2 : 0, left <= 0 ? color : Ink.Grey.Fade(0.5f), 0.04f);
        if (left > 0) b.Draw(Shape.Square, at - new Vector2(0, 0.31f * (1 - left)), 0.62f, 0.62f * left, 0, Ink.Black.Fade(0.55f));
        Write(b, key, at + new Vector2(0, 0.47f), 0.2f, Ink.Bone);
    }

    private void DrawInventory(Brush b, RunDirector run)
    {
        var (hero, arsenal) = (World.Hero, World.Arsenal);
        Write(b, "YOUR BUILD", new Vector2(0, 3.3f), 0.7f, Ink.White);
        Write(b, "Tab or Esc to go on", new Vector2(0, 2.75f), 0.28f, Ink.Grey);
        float y = 2.1f;
        foreach (var w in arsenal.Weapons)
        {
            var p = arsenal.PowerOf(w);
            b.Outlined(w.Kind.Icon, new Vector2(-6.9f, y), 0.4f, 0, w.Kind.Color, 0.05f);
            Write(b, $"{w.Kind.Name}  {(w.Kind.Evolved ? "evolved" : $"level {w.Level}")}", new Vector2(-6.5f, y + 0.13f), 0.3f, Ink.White, LeftEdge);
            Write(b, $"{p.Blow.Damage:0} {w.Kind.Element} damage every {p.Cooldown:0.00} s, x{p.Count}, {w.Dealt:0} dealt", new Vector2(-6.5f, y - 0.17f), 0.22f, Ink.Grey, LeftEdge);
            y -= 0.75f;
        }
        y = 2.1f;
        foreach (var p in arsenal.Passives)
        {
            b.Outlined(p.Kind.Icon, new Vector2(1.1f, y), 0.34f, 0, p.Kind.Color, 0.04f);
            Write(b, $"{p.Kind.Name}  {p.Level}/{p.Kind.MaxLevel}", new Vector2(1.5f, y), 0.27f, Ink.White, LeftEdge);
            y -= 0.5f;
        }
        Write(b, $"Health {hero.Health:0}/{hero.MaxHealth:0}   Armor {hero.Get(Stat.Armor):0}   Speed {hero.WalkSpeed * (1 + hero.Get(Stat.MoveSpeed)):0.0}   Pickup range {hero.PickupRange:0.0}", new Vector2(0, -3.4f), 0.28f, Ink.Bone);
    }

    private void DrawSummary(Brush b, RunDirector run, string title, Color color)
    {
        Write(b, title, new Vector2(0, 3.4f), 1, color);
        var s = run.Stats;
        string[] left = ["Time", "Level", "Defeated", "Bosses", "Damage dealt", "Damage taken", "Chests", "Map", "Blood shards"];
        string[] right = [Clock(run.Time), run.Level.ToString(), World.Swarm.Killed.ToString(), s.Bosses.ToString(), $"{s.DamageDealt:0}", $"{s.DamageTaken:0}", s.Chests.ToString(), $"{NameOf(World.Map.Data.Biome)} {run.Seed}", $"+{run.ShardsEarned}"];
        for (int i = 0; i < left.Length; i++)
        {
            Write(b, left[i], new Vector2(-6.5f, 2.3f - i * 0.5f), 0.3f, Ink.Grey, LeftEdge);
            Write(b, right[i], new Vector2(-0.6f, 2.3f - i * 0.5f), 0.3f, i == 8 ? Ink.Crimson : Ink.White, RightEdge);
        }
        float most = MathF.Max(1, World.Arsenal.Weapons.Select(w => w.Dealt).DefaultIfEmpty(1).Max()), y = 2.3f;
        foreach (var w in World.Arsenal.Weapons)
        {
            Write(b, $"{w.Kind.Name}  {(w.Kind.Evolved ? "evolved" : $"level {w.Level}")}", new Vector2(0.8f, y), 0.28f, Ink.White, LeftEdge);
            Write(b, $"{w.Dealt:0}", new Vector2(6.5f, y), 0.28f, Ink.White, RightEdge);
            Bar(b, new Vector2(3.65f, y - 0.28f), 5.7f, 0.1f, w.Dealt / most, w.Kind.Color);
            y -= 0.75f;
        }
    }
}
