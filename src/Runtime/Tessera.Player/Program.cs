using Tessera.Runtime.GameLoop;

namespace Tessera.Player;

/// <summary>The program of an exported game: it plays the game that lies next to it.</summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (GameLauncher.TryRunPackagedGame(args) is { } code) return code;
        Console.Error.WriteLine($"There is no game next to this program ({GameLauncher.ManifestFileName} is missing).");
        return ExitCodes.Usage;
    }
}
