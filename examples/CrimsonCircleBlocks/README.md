# Crimson Circle, made with blocks

The same kind of game as [CrimsonCircle](../CrimsonCircle/README.md), a top-down survivor roguelite, but without a single line of C#:
28 block scripts with about 6,000 blocks. It exists to answer one question: can a whole game be made with blocks alone?

```bash
tessera run examples/CrimsonCircleBlocks
```
In the editor: open the project and press Play. It asks for no trust, because there is no C# code in it.

| Key | What it does |
|---|---|
| W A S D or arrows | Walk |
| Mouse, hold left button | Aim and fire |
| Space | Dash (nothing hurts you meanwhile) |
| E | Blood nova |
| 1 / 2 | Fists / weapon |
| 1, 2, 3 while choosing | Take that card |
| Tab, Esc | Your build, pause |

## Change the game
One script serves many objects. What makes a Fireball different from a Blood Bolt are the **start values** of its variables: select the object
and look at **Start values** in the Inspector. To make a new weapon, enemy or upgrade, duplicate an object and change its values.

| Group in the hierarchy | Script | Each object is |
|---|---|---|
| Weapons | Weapon | One weapon: element, pattern, damage, pause between shots, icon |
| Enemies | Enemy (bosses also Boss) | One kind of enemy. They are switched off and only copied |
| Upgrades, Blood Altar | Upgrade | One upgrade in a run, or a lasting one with a price |
| Evolutions | Evolution | Weapon + upgrade = stronger weapon |

| Script | What it does |
|---|---|
| Game | Title, run, choice, pause, end; experience, saving |
| Map | Draws a map from a number; the same number gives the same map |
| Hero, Weapon, Blade, Aura, Shot, Nova, Blast, Falling Star, Rift, Pool, Ray | The player and everything that hurts enemies |
| Enemy, Boss, Enemy Shot, Waves | Enemies, and when they come |
| Choices | Which three cards you get |
| Pickup | Orbs, hearts, magnets, chests, guarded chests, shrines |
| Hud | All screens |
| View Point, Pointer, Stain, Ring, Number, Sounds | Camera, mouse mark, blood, rings, damage numbers, sounds |

Scripts talk through messages such as "hurt" and "experience", which carry a value.

## What is different from the C# version
- **A saved run** keeps the map, the time, your weapons, upgrades and health. Enemies and things on the ground are not saved.
- **It costs more time per enemy.** Every enemy is a real object with its own script. With 340 enemies, a laptop with
  integrated graphics needed about 10 ms per frame (measured 2026-12-21).
- **Numbers and behavior are close, not identical.** Shots, zones and bosses were built again, not translated line by line.
- **Menus also work with the arrow keys and Enter, or with a gamepad.** Those of the C# version need the mouse.
- No music, no gamepad aiming (the same as in the C# version).

## Saved games
In `%LOCALAPPDATA%\Frankenstein Engine Games\CrimsonCircleBlocks (…)`. The variable `FRANKENSTEIN_SAVES` names another folder.

## Pictures and sounds
Pictures are made by `tools/make_art.py` (Python with numpy and Pillow). Sounds and effects are those of the C# version, which are made by its own scripts.

## Tests
`tests/Tessera.Engine.Tests/Games` plays the project through keys and mouse without a window: the acceptance points of the C# version, every
weapon, both bosses, winning, losing, the blood altar and a saved run.
