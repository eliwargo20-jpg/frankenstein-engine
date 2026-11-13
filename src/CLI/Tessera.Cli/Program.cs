using Tessera.Cli;
using Tessera.Runtime.GameLoop;

// A renamed copy of this executable inside a game build runs the game directly.
if (GameLauncher.TryRunPackagedGame(args) is { } gameExit) return gameExit;

return CommandLine.Execute(args, Console.Out, Console.Error);
