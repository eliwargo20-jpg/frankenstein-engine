# PlatformerDemo: Ember Hollow

A small, original 2D platformer written entirely as project files: one scene, a handful of PNGs, five animation
clips and an input map. It uses only built-in components. There are no scripts, no editor-generated GUIDs and no
art from other games. Wick, a small lamplighter with a long orange scarf, crosses a mossy meadow at dusk, rides a
raft over a hollow full of glowing mushrooms, and climbs a stone ledge and a lift onto a plateau.

## Controls

| Input | Keyboard | Gamepad |
|---|---|---|
| Run (`MoveX` axis) | A / D, Left / Right | left stick |
| Jump (`Jump` action) | Space, Z, W, Up | A |
| Collider overlay | F2 | |
| Print stats | F3 | |

Hold Jump for a full jump and tap it for a short hop (`jumpCutMultiplier`). Jumping still works for 0.1 s after you
run off a ledge (`coyoteTime`), and a press up to 0.12 s before landing is remembered (`jumpBufferTime`). Walk into a
crate to push it. `Pause` is bound in `Settings/input.json` but no built-in component reads it yet.

## Run it

```bash
tessera validate examples/PlatformerDemo
tessera run examples/PlatformerDemo
```

## Verify it without a keyboard

Scripted input is deterministic: the same script and frame count always give the same picture.

```bash
# run right, jump onto the first step, stand still
tessera run examples/PlatformerDemo --frames 240 --input "Right@20-110; Space@52-70" --screenshot shot-240.png
# mid-jump, about one second in
tessera run examples/PlatformerDemo --frames 62  --input "Right@20-110; Space@52-70" --screenshot shot-62.png
# keep running right, drop into the hollow, show colliders
tessera run examples/PlatformerDemo --frames 480 --input "Right@20-400; Space@52-70,150-165" --debug-physics --screenshot shot-hollow.png
```

What to look for: Wick's feet touch the grass (with `--debug-physics` the cyan player box sits on the green tile
outline), the run/jump/fall poses change, the mountains scroll slower than the hills and the hills slower than the
level, the sky stays fixed, the glow seeds spin, and fireflies drift over the meadow.

The automated version is `tests/Tessera.Engine.Tests/Phase2/ExampleProjectTests.cs`. It validates the project
(zero errors, zero warnings), then simulates it headless with the real input, physics, animation and gameplay
systems. It checks that everything rests on the tiles, that the player moves right and jumps without sinking into
the ground, that walking into a crate pushes it, and that falling into the hollow lands on its floor.

## What is in it

| File | Contents |
|---|---|
| `PlatformerDemo.gameproj` | Window 1280 x 720, startup scene `ember-hollow`, gravity `[0, -30]` for a snappier jump |
| `Settings/input.json` | `MoveX` axis, `Jump` and `Pause` actions |
| `Scenes/EmberHollow.scene.json` | The level. Every object has a readable id and a `_comment` explaining its numbers |
| `Animations/Wick*.anim.json` | `wick-idle` (frames 0-1), `wick-run` (2-7), `wick-jump` (8), `wick-fall` (9) |
| `Animations/GlowSeedSpin.anim.json` | `glow-seed-spin`, the pickup's 4-frame loop |
| `Assets/Sprites/wick.png` | Player sheet, 10 cells of 24 x 24 px, sliced by `"slice"` in its `.meta` |
| `Assets/Sprites/glow-seed.png`, `crate.png`, `raft.png` | Pickup sheet (4 x 16 px cells), pushable box, platform |
| `Assets/Tiles/moss-tiles.png` | Tileset: 12 cells of 16 x 16 px with 1 px margin and 2 px spacing (edges extruded, so nothing bleeds) |
| `Assets/Backgrounds/*.png` | Sky, mountains and hills for the parallax layers |
| `tools/make-art.ps1` | Draws every PNG above from code |
| `tools/make-tiles.ps1` | Turns an ASCII map into the tilemap's `tiles` array |

### Components used

| Object(s) | Components |
|---|---|
| `main-camera` | `Camera` (orthographic size 5.625: 20 x 11.25 units, exactly 4 screen px per art px), `CameraFollow2D` (smoothing, dead zone, look-ahead, level bounds) |
| `sky`, `mountains`, `hills` | `Parallax2D` (scroll factors 0, 0.15 and 0.45; mountains and hills repeat every 16 units) with `SpriteRenderer` children |
| `terrain` | `Tilemap`, 64 x 12 tiles, `solid` with merged static colliders. Grass tufts, flowers and mushrooms are left out of `solidTiles`, so you walk through them |
| `raft` | Kinematic `Rigidbody2D` + `BoxCollider2D` + `MovingPlatform2D`. Ferries the player across the hollow |
| `lift` | The same, moving vertically. Carries the player up to the stone ledge |
| `crate-1`, `crate-2` | Dynamic `Rigidbody2D` (mass 2) + `BoxCollider2D`. Pushable |
| `seed-01` .. `seed-12` | `SpriteRenderer` + `SpriteAnimator` + trigger `CircleCollider2D` (tag `Pickup`) |
| `player` | `SpriteRenderer` + `SpriteAnimator` + Dynamic `Rigidbody2D` + `BoxCollider2D` + `PlatformerController2D` with the four clips |
| `player-embers` | `ParticleEmitter2D` child of the player. Sparks trail from the scarf |
| `fireflies-meadow`, `spores-hollow`, `fireflies-plateau` | `ParticleEmitter2D` ambience |

Glow seeds report overlaps (`OnTriggerEnter2D`) but nothing collects them yet. Collecting needs a script, which
arrives with block programming (Phase 3) and C# scripts (Phase 4).

## Level layout

One unit is one tile is 16 px. The ground surface is y = 0, and the level spans x = 0 .. 64 (the camera bounds are
x 0 .. 64, y -4 .. 12).

- x 0 and x 63: end walls (top at y = 5).
- x 1 .. 22: the meadow. The first crate, then two raised steps (tops at y = 1 from x = 11 and y = 2 from x = 15).
- x 22 .. 30: the hollow. A gap two tiles deep with glowing mushrooms and spores. The raft moves back and forth
  across it at ground level. If you fall in, jump out (a full jump is about 3 units high).
- x 30 .. 47: a low stone ledge (x 33 .. 36, top y = 2), a high one (x 38 .. 41, top y = 4), the second crate and
  the lift.
- x 47 .. 54: the plateau (top at y = 3). Push crate 2 against it and jump from the crate, or ride the lift.
- x 54 .. 63: the far meadow and the end wall.

## How it was made

1. **Art.** `tools/make-art.ps1` draws all eight PNGs pixel by pixel with System.Drawing. It uses fixed palettes and
   a deterministic hash instead of random numbers, so re-running it reproduces the committed files byte for byte:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File examples\PlatformerDemo\tools\make-art.ps1
   ```

   The `.meta` files are written by hand: readable ids (`tex-wick`, `tex-moss-tiles`, ...), `Point` filtering and
   16 pixels per unit. Sprite sheets are sliced with `"slice": { "width": .., "height": .. }`. The tileset adds
   `"margin": 1, "spacing": 2`, because each tile's border pixels are duplicated outward. That stops neighbouring
   tiles from bleeding at fractional camera positions.
2. **Level.** The terrain is drawn as an ASCII map in `tools/make-tiles.ps1` (legend in the script). Running it prints
   the 768 numbers that go into `terrain.tilemap.tiles`:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File examples\PlatformerDemo\tools\make-tiles.ps1
   ```

3. **Scene.** Everything else in `Scenes/EmberHollow.scene.json` is written by hand. Sizes come from pixel sizes
   (the 24 px player cell is 1.5 units). Colliders are placed so their bottom edge is the sprite's feet. Jump height
   follows from `jumpVelocity^2 / (2 * gravity)`.
4. **Check.** Run `tessera validate`, take the scripted screenshots above, then run `ExampleProjectTests`.
