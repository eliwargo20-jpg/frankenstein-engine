namespace CrimsonCircle;

/// <summary>The game as blocks, so it can also be changed without code. VisualScripts/Rules.blocks.json uses them.</summary>
public static class GameBlocks
{
    private static World? Find(GameObject self) => self.Scene?.Objects.Select(o => o.GetComponent<RunDirector>()).FirstOrDefault(r => r?.Game is not null) is { } run ? World.Of(run) : null;

    [Block("run is going?", Description = "Yes while the player is in a run and it is not paused.")]
    public static bool IsPlaying(GameObject self) => Find(self)?.Run.IsPlaying ?? false;

    [Block("run time", Description = "Seconds since the run started.")]
    public static float RunTime(GameObject self) => Find(self)?.Run.Time ?? 0;

    [Block("player level", Description = "The player's level in this run.")]
    public static float PlayerLevel(GameObject self) => Find(self)?.Run.Level ?? 0;

    [Block("player health", Description = "The player's health.")]
    public static float PlayerHealth(GameObject self) => Find(self)?.Hero.Health ?? 0;

    [Block("enemies alive", Description = "How many enemies there are right now.")]
    public static float EnemiesAlive(GameObject self) => Find(self)?.Swarm.Count ?? 0;

    [Block("heal player by {amount}", Description = "Gives the player health back.")]
    public static void Heal(GameObject self, float amount) => Find(self)?.Hero.Heal(amount);

    [Block("give {amount} experience", Description = "Gives the player experience.")]
    public static void Give(GameObject self, float amount) { if (Find(self) is { } w && w.Run.IsPlaying) w.Run.GainExperience(amount); }

    [Block("send {count} {enemy}", Description = "Sends enemies from outside the screen. Use the name of an enemy object.")]
    public static void Send(GameObject self, float count, string enemy)
    {
        if (Find(self) is not { } w || !w.Run.IsPlaying || w.Swarm.Kind(enemy) is not { } kind) return;
        for (int i = 0; i < Math.Clamp((int)count, 0, 100); i++) if (w.Waves.FindSpawn() is { } at) w.Swarm.Spawn(kind, at, w.Waves.Strength);
    }

    [Block("write {text} over player", Description = "Shows a short text above the player.")]
    public static void Say(GameObject self, string text) { if (Find(self) is { } w) w.Decals.Say(w.Hero.Position + new Vector2(0, 1), text, Ink.Gold, true); }
}
