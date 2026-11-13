# ScriptedTessera

HelloTessera with C# scripts, written by hand like the other examples:

- `Scripts/Bob.cs`: a script component. Each coin has `{ "type": "Bob", "height": 0.15, "speed": ... }`, so the coins
  bob up and down while their block script spins them.
- `Scripts/CoinRules.cs`: two `[Block]` methods. `Coin.blocks.json` calls them when a coin is collected:
  - `code.CoinRules.Message` (a reporter) builds the console message
  - `code.CoinRules.Celebrate` (a stack block) makes the player bigger after all three coins

C# scripts run only in trusted projects (see `docs/ai/CSHARP_SCRIPTING.md`). Without trust, the project still validates.
The coins just don't bob, and the C# blocks are skipped with a warning.

```bash
tessera compile examples/ScriptedTessera                   # compiles, runs nothing
tessera run examples/ScriptedTessera --trust-scripts       # A/D or arrows, Space to jump
```

Automated check: jump into the middle coin. The console shows `Coin 1 of 3 (message from C#)`.

```bash
tessera run examples/ScriptedTessera --trust-scripts --frames 60 --input "Space@5-20" --screenshot shot.png
```
