# Crimson Circle

A top-down survivor roguelite. You are one circle with two hands; the Crimson Circle keeps sending creatures. Survive, collect
experience, choose upgrades, let weapons evolve and defeat three bosses.

```bash
tessera run examples/CrimsonCircle --trust-scripts
```
In the editor: open the project, choose Trust, press Play. A release build (`-c Release`) runs much smoother than a debug build.

| Key | What it does |
|---|---|
| W A S D or arrows | Walk |
| Mouse, hold left button | Aim and fire |
| Space | Dash (nothing hurts you meanwhile) |
| E | Blood nova |
| 1 / 2 | Fists / weapon |
| Tab, Esc | Your build, pause |

Keys are in `Settings/input.json`.

## Changing the game without code
Everything in this table is an object in `Scenes/Arena.scene.json`. Select it and change its values in the Inspector, or duplicate it.

| Group in the hierarchy | Each object is |
|---|---|
| Weapons | One weapon: damage type, pattern (projectile, nova, chain, rain, aura, orbit, beam, rift), numbers, look, effects |
| Enemies | One kind of enemy: movement, attack, numbers, when it appears |
| Upgrades, Blood Altar | One upgrade in a run, or a permanent one with a price |
| Evolutions | Weapon + upgrade = stronger weapon |
| Effects | One particle effect, made in the Effects workspace (`Effects/*.effect.json`) |
| Swarm (WaveDirector) | How fast it gets harder, elites, bosses, bosses needed to win |
| Map (MapBuilder) | Size, rooms, treasures, hazards |
| Run (RunDirector) | Experience per level; a fixed seed |

`VisualScripts/Rules.blocks.json` uses the game's own blocks (`Scripts/GameBlocks.cs`) for the first hint and a gift at level 10.

## How the code is divided
`World` finds all parts. `RunDirector` leads through title, run, level-up and end. `Hero`, `Arsenal`, `Projectiles`, `Zones`, `Swarm`,
`BossBrain`, `WaveDirector`, `Pickups`, `Decals`, `Effects`, `CameraRig`, `Sounds` and `Hud` each own one thing. `MapGenerator` makes a
map from a seed and has no other dependency. Enemies and shots are plain values in arrays, not scene objects, so hundreds cost little.

## Saved games
The progress and one saved run are in `%LOCALAPPDATA%\Frankenstein Engine Games\Crimson Circle`. The variable `CRIMSON_CIRCLE_SAVES` names another
folder. A file that can't be read is kept under another name. Shots in the air are not saved with a run.

## Pictures and sounds
All made by `tools/make_art.py` and `tools/make_sounds.py` (Python with numpy and Pillow). Nothing is taken from another game.

## Tests
`dotnet test tests/CrimsonCircle.Tests` plays the real project through keys and mouse, with one test for each point of the acceptance list
(`AcceptanceTests.cs`), and lets a bot play whole runs.
