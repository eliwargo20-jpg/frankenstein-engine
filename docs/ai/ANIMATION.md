# Sprite sheets and sprite animation

How to cut a texture into frames, show one frame, define animation clips and play them.
Schema of clip files: `docs/schemas/animation.schema.json`. Validation codes: TS1601–TS1617 (below).

## 1. Sprite sheets: `slice` in the texture's `.meta`

A texture becomes a sprite sheet when its `.meta` file has a `slice` object:

```json
{ "formatVersion": 1, "id": "tex-player", "type": "Texture", "filter": "Point", "pixelsPerUnit": 16,
  "slice": { "width": 16, "height": 16, "margin": 0, "spacing": 0 } }
```

| field | meaning |
|---|---|
| `width`, `height` | cell size in pixels (required, ≥ 1) |
| `margin` | pixels around the whole sheet before the first cell (default 0) |
| `spacing` | pixels between neighbouring cells (default 0) |

**Frame numbering**: cells are numbered **row-major from the top-left, starting at 0**. With `C` columns,
cell `i` is at column `i % C`, row `i / C`. Its pixel rect is
`x = margin + col * (width + spacing)`, `y = margin + row * (height + spacing)`, size `width x height`.

Columns = `(imageWidth - 2*margin + spacing) / (width + spacing)` (rounded down; partial cells are dropped), rows
likewise with heights. Frame count = columns x rows. Example: a 64x32 image with 16x16 cells has 4 x 2 = 8 frames
(0–3 top row, 4–7 bottom row).

The engine reads the image size from the file header (PNG, JPEG, BMP, TGA) without decoding it
(`Tessera.AssetManagement.ImageInfo.TryGetSize`). Code: `Tessera.Rendering2D.SpriteSheet`.

## 2. Showing one frame: `SpriteRenderer.frame`

```json
{ "type": "SpriteRenderer", "sprite": "tex-player", "frame": 5 }
```

`frame` = -1 (default) draws the whole texture. An index out of range also draws the whole texture.

## 3. Animation clips: `Animations/<Name>.anim.json`

```json
{ "formatVersion": 1, "id": "player-run", "name": "Player Run", "texture": "tex-player",
  "frames": [8, 9, 10, 11], "fps": 12, "loop": true }
```

| field | required | meaning |
|---|---|---|
| `formatVersion` | yes | `1` |
| `id` | yes | unique id (letters, digits, `_ - .`, max 64). Must not collide with any asset id. |
| `name` | no | display name (defaults to the id) |
| `texture` | yes | asset id of a **sliced** texture |
| `frames` | yes | non-empty list of cell indices (may repeat), max 4096 |
| `fps` | no | frames per second, `0 < fps <= 240`, default 12 |
| `loop` | no | default `true`; `false` holds the last frame and raises `Finished` once |
| `durations` | no | seconds per frame (same length as `frames`, each `0 < d <= 60`); overrides `fps` |

Rules: files live anywhere under `Animations/` and must end with `.anim.json` (other `.json` files there get
warning TS1612). Max 1 MiB per file, 4096 files. Unknown fields are errors (prefix custom notes with `_`).
Clips are indexed as assets of type `AnimationClip`, so their ids work in `AssetRef` properties.

## 4. `SpriteAnimator` component

Put it next to a `SpriteRenderer` on the same object:

```json
{ "type": "SpriteRenderer", "size": [1, 1] },
{ "type": "SpriteAnimator", "clip": "player-idle", "playOnStart": true, "speed": 1 }
```

| property | type | default | meaning |
|---|---|---|---|
| `clip` | AnimationClip id or null | null | clip played when the scene starts |
| `playOnStart` | bool | true | start `clip` automatically |
| `speed` | number ≥ 0 | 1 | playback speed multiplier (0 = paused, 2 = double speed) |

Every frame (in `OnUpdate`, using the time-scaled frame delta x `speed`) it sets the renderer's `sprite` to the
clip's texture and `frame` to the current cell. Looping clips wrap; non-looping clips hold the last frame.
Without a `SpriteRenderer` it logs one warning and does nothing (validation warning TS1616).

Runtime members (C#): `CurrentClipId`, `CurrentClip`, `IsPlaying`, `IsFinished`, `CurrentStep` (index into
`frames`), `CurrentFrameIndex` (sheet cell shown), `Time`, `NormalizedTime` (0..1), event
`Action<SpriteAnimator>? Finished`, `Play(id, restart)`, `PlayClip(clip, restart)`, `Stop()`.

## 5. Switching clips from gameplay code: `IAnimationPlayer`

Gameplay components depend on the interface, not on `SpriteAnimator`:

```csharp
using Tessera.Animation;

public sealed class PlayerAnimation : Component
{
    private IAnimationPlayer? _anim;
    public override void OnStart() =>
        _anim = GameObject?.Components.OfType<IAnimationPlayer>().FirstOrDefault();

    public override void OnUpdate(float dt)
    {
        var body = GameObject?.GetComponent<Tessera.Physics2D.Rigidbody2D>();
        if (_anim is null || body is null) return;
        _anim.Play(MathF.Abs(body.Velocity.X) > 0.1f ? "player-run" : "player-idle");
    }
}
```

`Play(id, restart: false)` semantics:
- same clip already assigned and `restart` false → continues uninterrupted (safe to call every frame; resumes after
  `Stop()`; a finished non-looping clip stays finished);
- `restart: true` → starts the clip from its first frame (a non-looping clip can then finish again);
- another id → switches immediately to its first frame;
- `null`/empty → stops and clears the current clip (the renderer keeps its last frame);
- unknown id → logged once per id, ignored (current clip keeps playing).

`Stop()` pauses on the current frame. Subscribe to `Finished` (non-looping clips only) to chain clips, e.g. play
"attack" then go back to "idle".

## 6. Where clips come from at run time

The runtime loads all clips once (`AnimationLibrary.Load(projectRoot, issues)`) and registers the library as a
service (`services.Register(library)`). If no library is registered, the first animator that needs one loads it from
`Game.ProjectRoot` and registers it. Tools/tests can set `SpriteAnimator.Library` directly.

## 7. Validation codes

| code | severity | meaning |
|---|---|---|
| TS1601 | error | `fps` not in (0, 240] |
| TS1602 | error | `frames` missing or empty |
| TS1603 | error | a frame is not a whole number ≥ 0 |
| TS1604 | error | `durations` length differs from `frames` |
| TS1605 | error | a duration is not in (0, 60] seconds |
| TS1606 | error | two clip files use the same id |
| TS1607 | error | clip `texture` id does not exist |
| TS1608 | error | clip `texture` is not a Texture asset |
| TS1609 | error | clip texture has no `slice` in its `.meta` |
| TS1610 | error | a frame index ≥ the sheet's frame count (hint lists the grid and valid range) |
| TS1611 | warning | the texture's pixel size could not be read; frames not checked |
| TS1612 | warning | `.json` in Animations/ not ending with `.anim.json` (ignored) |
| TS1613 | error | clip file larger than 1 MiB or unreadable |
| TS1614 | error | more than 4096 frames |
| TS1615 | warning | more than 4096 clip files |
| TS1616 | warning | SpriteAnimator without SpriteRenderer on the same object |
| TS1617 | error | `formatVersion` newer than supported or malformed |

Generic JSON problems use the shared codes: TS1001 invalid JSON, TS1003 missing field, TS1004 wrong type,
TS1005 unknown field (with "did you mean" hint), TS1006 invalid id. A `SpriteAnimator.clip` that names no clip
is TS1301; one that names a non-clip asset is TS1302.
