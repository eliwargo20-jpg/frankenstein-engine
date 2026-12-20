// C# methods marked [Block] appear in the block palette under "Extension Blocks".
// Coin.blocks.json uses both of these when a coin is collected.

public static class CoinRules
{
    [Block("coin message for {coins}", Description = "The text shown when a coin is collected.")]
    public static string Message(float coins) => coins >= 3 ? $"All {coins} coins collected!" : $"Coin {coins} of 3 (message from C#)";

    [Block("celebrate {coins}", Description = "Makes the player bigger once every coin is collected.")]
    public static void Celebrate(GameObject self, float coins)
    {
        if (coins < 3) return;
        var player = self.Scene?.Objects.FirstOrDefault(o => o.Tag == "Player");
        if (player?.Transform is { } t) t.Scale = new Vector3(1.3f, 1.3f, 1f);
    }
}
