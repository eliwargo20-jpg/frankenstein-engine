using Tessera.Runtime.GameLoop;

namespace Tessera.Player;

/// <summary>The program of an exported game: it plays the game that lies next to it.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Shops and shortcuts may start a game with words of their own. They mean nothing to it, and must not keep it from starting.
        if (GameLauncher.TryRunPackagedGame([]) is { } code) return code;
        Console.Error.WriteLine($"There is no game next to this program ({GameLauncher.ManifestFileName} is missing).");
        return ExitCodes.Usage;
    }
}
