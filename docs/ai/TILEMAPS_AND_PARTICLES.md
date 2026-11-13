# Tilemaps and particles

Two 2D components: `Tilemap` (category "2D") draws a grid of tiles from a sliced sprite sheet and can generate
merged static colliders. `ParticleEmitter2D` (category "Effects") emits pooled particles. Both draw through the
normal 2D render queue and sort by `layer`, then `order`, like `SpriteRenderer`.

C# API: `Tessera.Tilemaps.Tilemap`, `Tessera.Tilemaps.TileColliderBuilder`, `Tessera.Tilemaps.Tilemap2DValidation`,
`Tessera.Particles.ParticleEmitter2D`, `Tessera.Particles.ParticleEmitter2DValidation`, codes in
`Tessera.Tilemaps.TilemapIssueCodes`.

## Tilemap

### JSON

```json
{
  "type": "Tilemap",
  "id": "level-tiles",
  "tileset": "terrain-png",
  "columns": 6,
  "cellSize": [1, 1],
  "tiles": [-1, -1, -1, -1, -1, 4, -1, 2, 2, -1, -1, 4, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1],
  "color": "#FFFFFF",
  "layer": 0,
  "order": 0,
  "solid": true,
  "solidTiles": [],
  "isTrigger": false,
  "collisionLayer": 0,
  "visible": true
}
```

| Property | Type | Default | Meaning |
|---|---|---|---|
| `tileset` | texture asset id or null | null | Sprite sheet. Its `.meta` must have `"slice": { "width": W, "height": H }`. Tile values are frame indices (row-major from the sheet's top-left). Null draws solid squares in `color`. |
| `columns` | int >= 1 | 16 | Map width in cells. `tiles` is cut into rows of this length. |
| `cellSize` | [w, h] > 0 | [1, 1] | Cell size in local units. |
| `tiles` | int array | [] | Row-major, **first row = top row**. `-1` = empty, `0+` = frame index. Length should be `columns × rows`. |
| `color` | color | #FFFFFF | Tint for every tile. |
| `layer`, `order` | int | 0 | Sorting, as for SpriteRenderer. |
| `solid` | bool | true | Generate static colliders. |
| `solidTiles` | int array | [] | Which tile values are solid. Empty = every non-empty tile. Example: `[0, 1]` makes only frames 0 and 1 solid (e.g. so decoration tiles are walk-through). |
| `isTrigger` | bool | false | Generated colliders only fire OnTrigger callbacks. |
| `collisionLayer` | int 0-31 | 0 | Physics layer of the generated colliders. |
| `visible` | bool | true | Draw the tiles (colliders are unaffected). |

### Coordinate convention

The object's position is the map's **top-left corner**. Rows grow **downwards** (towards -y), columns to the right.
Cell (c, r) covers `x ∈ [c·w, (c+1)·w]` and `y ∈ [-(r+1)·h, -r·h]` in local space.

The JSON above (`columns: 6`) with the object at position (0, 0):

```
 tiles index:   0  1  2  3  4  5          y
               ------------------         0 ┌──┬──┬──┬──┬──┬──┐   row 0  .  .  .  .  .  4
   row 0:      -1 -1 -1 -1 -1  4            │  │  │  │  │  │4 │
   row 1:      -1  2  2 -1 -1  4         -1 ├──┼──┼──┼──┼──┼──┤   row 1  .  2  2  .  .  4
   row 2:       0  0  0  0  0  0            │  │2 │2 │  │  │4 │
   row 3:       1  1  1  1  1  1         -2 ├──┼──┼──┼──┼──┼──┤   row 2  0  0  0  0  0  0
                                            │0 │0 │0 │0 │0 │0 │
   index = row * columns + column        -3 ├──┼──┼──┼──┼──┼──┤   row 3  1  1  1  1  1  1
                                            │1 │1 │1 │1 │1 │1 │
                                         -4 └──┴──┴──┴──┴──┴──┘
                                            x=0  1  2  3  4  5  6
```

The cell under world point P is `tilemap.WorldToCell(scene, P)`; the world center of a cell is
`tilemap.CellToWorld(scene, c, r)`. Local helpers: `CellToLocal` (center), `CellCornerToLocal` (top-left),
`LocalToCell` (points on a boundary belong to the cell to the right / below; results may be outside the map — check
`InBounds`). Rendering and these helpers use the full world matrix (rotation included). Scale works everywhere.

### Editing from code

```csharp
var map = obj.GetComponent<Tilemap>()!;
map.SetTile(10, 2, 5);        // grows the map if (10, 2) is outside; existing cells keep their (column, row)
map.Fill(0, 9, 40, 3, 1);     // rectangle: top-left (0, 9), 40 × 3 cells, frame 1
map.Resize(64, 16);           // explicit size, keeps content
int t = map.GetTile(3, 4);    // -1 when empty or outside
map.Clear();                  // all cells empty, size kept
```

Every edit increments `Version`, which invalidates the collider cache. If you change `map.Tiles[i]` directly, call
`map.MarkChanged()`.

### Collider merging

When `solid` is true the solid cells are merged into axis-aligned boxes and given to the physics world through
`IStaticColliderProvider2D` (each box behaves like a static `BoxCollider2D` owned by the tilemap; `Collision2D.OtherCollider`
is the `Tilemap`). The algorithm (`TileColliderBuilder`) is greedy and deterministic:

1. Each row is split into horizontal runs of consecutive solid cells.
2. A run is merged into the box directly above it when that box has exactly the same start column and width.

So a filled 10×3 block becomes **1** box; an L shape becomes **2**; a typical platformer screen of several hundred solid
tiles becomes a handful of boxes. Fewer boxes means faster physics and no "ghost" bumps on seams within a box.

Boxes use the object's world **translation and scale**; **rotation is ignored** (physics boxes are axis-aligned),
so do not rotate solid tilemaps (validation warns, TS1658). The merged rectangles and the world boxes are cached and
only rebuilt when the tiles, cell size, `solid`/`solidTiles`, `isTrigger`/`collisionLayer` or the world transform change.
`map.ColliderRects` exposes the merged rectangles in cell coordinates for debugging.

### Size limits and large maps

- Hard limits: `columns` ≤ 4096 and ≤ 1,048,576 cells per tilemap (TS1655).
- Recommended: at most **256 × 256** cells per Tilemap. `tiles` is written as a single JSON line
  (`"tiles": [0, 0, -1, ...]`), roughly 3 bytes per cell, so a 256×256 map is ~200 KB of scene JSON. Larger levels
  should be split into several Tilemap objects placed side by side (e.g. one per screen or 64×64 chunk). Scene files
  are limited to 64 MB in total.
- Rendering emits one quad per non-empty cell with no per-tile allocation; there is no camera culling yet, so very large
  maps cost draw time even when off-screen. Chunking also helps here once culling is added.

## ParticleEmitter2D

```json
{
  "type": "ParticleEmitter2D",
  "id": "dust",
  "texture": null,
  "frame": -1,
  "playOnStart": true,
  "loop": true,
  "duration": 5,
  "emissionRate": 10,
  "burst": 0,
  "maxParticles": 100,
  "lifetimeMin": 1,
  "lifetimeMax": 1.5,
  "speedMin": 1,
  "speedMax": 2,
  "direction": 90,
  "spread": 30,
  "gravity": [0, 0],
  "startSize": 0.2,
  "endSize": 0.05,
  "startColor": "#FFFFFF",
  "endColor": "#FFFFFF00",
  "worldSpace": true,
  "seed": 0,
  "layer": 0,
  "order": 0
}
```

| Property | Type | Default | Meaning |
|---|---|---|---|
| `texture` | texture asset id or null | null | Particle image. Null draws solid squares. |
| `frame` | int >= -1 | -1 | Sprite-sheet frame of `texture` (needs `slice`); -1 = whole texture. |
| `playOnStart` | bool | true | Start emitting when the scene starts. |
| `loop` | bool | true | Repeat the emission cycle forever; otherwise stop after one cycle. |
| `duration` | 0.01-3600 s | 5 | Length of one emission cycle. |
| `emissionRate` | 0-100000 /s | 10 | Particles per second while emitting. |
| `burst` | 0-10000 | 0 | Particles emitted at once at the start of **every** cycle (and on `Play()`). |
| `maxParticles` | 1-10000 | 100 | Pool size. When full, new particles are dropped. |
| `lifetimeMin` / `lifetimeMax` | > 0 s | 1 / 1.5 | Random lifetime per particle. |
| `speedMin` / `speedMax` | ≥ 0 units/s | 1 / 2 | Random start speed. |
| `direction` | degrees | 90 | 0 = right, 90 = up; added to the object's world rotation. |
| `spread` | 0-360 | 30 | Total cone width around `direction`; 360 = all directions. |
| `gravity` | [x, y] units/s² | [0, 0] | Constant acceleration, e.g. [0, -9.8]. |
| `startSize` / `endSize` | ≥ 0 | 0.2 / 0.05 | Quad size, interpolated over the lifetime. |
| `startColor` / `endColor` | color | #FFFFFF / #FFFFFF00 | Interpolated over the lifetime, alpha included (so the default fades out). |
| `worldSpace` | bool | true | On: particles stay where they were emitted (trails, smoke behind a moving player); size is in world units. Off: particles live in the object's local space and move, rotate and scale with it; `gravity` is local. |
| `seed` | int | 0 | 0 = different every run. Any other value makes the effect identical on every run (and every `Play()`). |
| `layer` / `order` | int | 0 | Sorting. |

Runtime API: `Play()` (restart the cycle, emit the burst), `Stop(clear = false)`, `Emit(count)` (one-off, works
while stopped, returns how many fit), `AliveCount`, `IsEmitting`, `Capacity`, `Particles` (read-only span).

Behaviour notes:

- Simulation happens in `OnUpdate` with the frame's **scaled** delta time, so `Game.Time.TimeScale` and pausing apply.
  Emission is frame-rate independent (fractional particles carry over between frames).
- Nothing is simulated or drawn in the editor (edit mode); emitters only show while the game runs.
- The pool is allocated once (on start or first `Play`/`Emit`) and reallocated only if `maxParticles` changes. Updating
  and drawing allocate nothing. Dead particles are swap-removed, so draw order among particles is not stable.
- Random numbers come from a built-in xorshift generator, so a fixed `seed` gives the same result on every platform.

Performance: each live particle is one quad. Several hundred particles per emitter and a few thousand in total are
fine. Keep `maxParticles` close to `emissionRate × lifetimeMax + burst` (validation warns when it is too small, TS1676).

## Validation codes (TS1651-TS1699)

| Code | Severity | Problem | Fix |
|---|---|---|---|
| TS1651 | error | Tilemap `columns` < 1 | Set the map width in cells. |
| TS1652 | warning | `tiles` length is not a multiple of `columns` | Pad with -1 or remove extra entries. |
| TS1653 | error | Tile value below -1 | Use -1 (empty) or a frame index. |
| TS1654 | error | `cellSize` not positive | e.g. [1, 1]. |
| TS1655 | error | Map larger than 4096 columns / 1,048,576 cells | Split into several tilemaps. |
| TS1656 | error | Tileset texture has no `slice` | Add `slice` to its `.meta`. |
| TS1657 | warning | Negative value in `solidTiles` | Remove it. |
| TS1658 | warning | Solid tilemap is rotated (colliders ignore rotation) | Reset rotation or set `solid: false`. |
| TS1659 | error | Tile index ≥ tileset frame count | Use a valid frame or fix `slice`. |
| TS1660 | warning | Texture size unreadable, frames not checked | Use a valid image file. |
| TS1671 | warning | `lifetimeMin > lifetimeMax` or `speedMin > speedMax` | Swap the values. |
| TS1672 | warning | `emissionRate` and `burst` are both 0 | Set one of them, or call `Emit()` from code. |
| TS1673 | warning | `burst` > `maxParticles` | Raise `maxParticles`. |
| TS1674 | warning | `frame` set but particle texture not sliced | `frame: -1` or add `slice`. |
| TS1675 | error | Particle `frame` ≥ frame count | Use a valid frame. |
| TS1676 | warning | `maxParticles` below `emissionRate × lifetimeMax + burst` | Raise `maxParticles`. |

Missing or wrong-type `tileset`/`texture` assets are reported by the general asset checks (TS1301, TS1302), and
single-property ranges (e.g. `maxParticles` 1-10000) by TS1210.
