# Gameplay components (Phase 2)

These components (namespace `Tessera.Gameplay`, editor category **Gameplay**) make a 2D game playable without any
scripting. Add them to objects in a scene file like any other component. Omitted properties use the defaults below.

| Component | Put it on | What it does |
|---|---|---|
| `PlatformerController2D` | the player (with `Rigidbody2D` Dynamic + a collider) | Run, jump, coyote time, jump buffer, variable jump height, air jumps, sprite flip, idle/run/jump/fall clips |
| `TopDownController2D` | the player (optionally with `Rigidbody2D`, `gravityScale: 0`) | 8-direction movement, sprite flip, idle/walk clips |
| `CameraFollow2D` | the camera object | Follows a target with smoothing, dead zone, look-ahead and level bounds |
| `Parallax2D` | each background layer (a root object) | Moves the layer with a fraction of the camera's movement; optional endless horizontal repeat |
| `PathWalker` | characters that find their own way, in 3D and in 2D seen from above | Walks around everything solid when blocks say where to go; see [NAVIGATION.md](NAVIGATION.md) |
| `MovingPlatform2D` | a platform (with `Rigidbody2D` Kinematic + a collider) | Moves between its start and `start + travel`, pausing at each end |

Input names come from `Settings/input.json`. The defaults (`MoveX`, `MoveY`, `Jump`) exist in every new project.

---

## PlatformerController2D

Requires a `Rigidbody2D` with `bodyType: "Dynamic"` and a `BoxCollider2D` or `CircleCollider2D` on the **same object**.
Physics sets the body's grounded flag; the controller sets the body's velocity in the fixed step.

| Property | Type | Default | Notes |
|---|---|---|---|
| `moveAxis` | string | `"MoveX"` | Input axis for left/right |
| `jumpAction` | string | `"Jump"` | Input action for jumping |
| `moveSpeed` | number ≥ 0 | `6` | Max horizontal speed (units/s) |
| `acceleration` | number ≥ 0 | `60` | units/s² while a direction is held |
| `deceleration` | number ≥ 0 | `70` | units/s² with no direction held |
| `airControl` | number 0–1 | `0.65` | Fraction of accel/decel available in the air (0 = keep momentum) |
| `jumpVelocity` | number ≥ 0 | `12` | Upward speed when jumping. Jump height ≈ v² / (2·g·gravityScale) |
| `jumpCutMultiplier` | number 0–1 | `0.5` | Rising speed is multiplied by this once when the button is released (1 = fixed height) |
| `coyoteTime` | number 0–2 | `0.1` | Seconds after leaving a ledge during which jumping still works |
| `jumpBufferTime` | number 0–2 | `0.12` | Seconds a jump press is remembered before landing |
| `maxFallSpeed` | number ≥ 0 | `20` | Downward speed limit |
| `airJumps` | integer 0–100 | `0` | Extra jumps in the air (1 = double jump) |
| `flipSprite` | boolean | `true` | Sets `SpriteRenderer.flipX` when facing left (draw sprites facing right) |
| `idleClip` / `runClip` / `jumpClip` / `fallClip` | animation clip id or `null` | `null` | Played through the object's animation player (`SpriteAnimator`). Missing clips fall back: run→idle, jump→fall→idle, fall→jump→idle |

Runtime state (read-only, not saved): `IsGrounded`, `Facing` (+1/-1), `JumpCount` (jumps since last grounded),
`MoveInput`, `State` (`Idle`/`Run`/`Jump`/`Fall`), `HasBufferedJump`; event `Jumped`; method `RequestJump()`.

Behaviour details:
- Movement and jumping run in the fixed step (60 Hz by default), before the physics step.
- The jump *press* is sampled once per rendered frame (in both the fixed step and the frame update) and buffered, so
  presses are never lost or counted twice regardless of how many fixed steps a frame runs.
- For `GroundIgnoreAfterJump` (0.08 s) after a jump, a stale "grounded" flag is ignored so one press can't jump twice.
- `maxFallSpeed` is applied before the physics step adds gravity, so the speed can exceed it by one step of gravity.

## TopDownController2D

| Property | Type | Default | Notes |
|---|---|---|---|
| `moveXAxis` / `moveYAxis` | string | `"MoveX"` / `"MoveY"` | Input axes (y positive = up) |
| `speed` | number ≥ 0 | `5` | Max speed (units/s) |
| `acceleration` | number ≥ 0 | `40` | units/s²; `0` = instant start/stop |
| `normalizeDiagonal` | boolean | `true` | Limits the input vector to length 1 (diagonals are not faster) |
| `flipSprite` | boolean | `true` | Sets `SpriteRenderer.flipX` when moving left |
| `idleClip` / `walkClip` | animation clip id or `null` | `null` | walk falls back to idle |

With a `Rigidbody2D` the controller sets its velocity in the fixed step (walls block the character); give that body
`gravityScale: 0`. Without a body it moves the Transform directly every frame (no collisions).

## CameraFollow2D

Put it on the object that has the `Camera`. It runs after all other updates (late update) and snaps to the target
when the scene starts. It writes the camera's world x/y (z unchanged), so the camera may be parented.

| Property | Type | Default | Notes |
|---|---|---|---|
| `target` | object id or `null` | `null` | Object to follow (e.g. the player). Must not be the camera or its child |
| `offset` | `[x, y]` | `[0, 0]` | Added to the target position |
| `smoothTime` | number 0–10 | `0.15` | Seconds to catch up (critically damped, never overshoots). `0` = exact |
| `deadZone` | `[x, y]` ≥ 0 | `[0, 0]` | Half-size of a box around the camera focus inside which the target can move without moving the camera |
| `lookAhead` | number ≥ 0 | `0` | Units ahead in the target's direction of travel (target needs a `Rigidbody2D`). Full distance at ≥ 1 unit/s, scaled down below that |
| `useBounds` | boolean | `false` | Keep the camera's **view** inside the bounds |
| `boundsMin` / `boundsMax` | `[x, y]` | `[-20, -10]` / `[20, 10]` | Level corners (bottom-left / top-right) |

Bounds use the view size: half-height = `orthographicSize`, half-width = half-height × window aspect. If the bounds
are smaller than the view on an axis, the camera is centered on the bounds on that axis.

## Parallax2D

Put it on a background layer: a **root** object (not a child of the camera) whose children/sprites form the layer.

| Property | Type | Default | Notes |
|---|---|---|---|
| `scrollFactor` | `[x, y]` | `[0.5, 0.5]` | `1` = normal world object, `0` = fixed to the camera, `0.5` = half speed (far away); `> 1` = foreground moving faster |
| `camera` | object id or `null` | `null` | Camera to track; `null` = main camera |
| `repeatWidth` | number ≥ 0 | `0` | `> 0`: the layer is shifted by whole multiples of this width to stay within ±repeatWidth/2 of the camera (endless backgrounds) |

Formula: `position = origin + (camera − cameraStart) × (1 − scrollFactor)`, where `origin` is the layer's authored
position and `cameraStart` the camera's authored position. So the layer appears exactly where it is placed in the editor
while the camera is at its authored position.

For an endless background, make the layer's content cover at least *view width + repeatWidth*; e.g. three copies of a
`repeatWidth`-wide sprite as children at x = −repeatWidth, 0, +repeatWidth.

**Ordering with CameraFollow2D:** both run in late update, and components run in object order, so a layer listed before
the camera would read last frame's camera position. Parallax2D avoids this by asking the camera's `CameraFollow2D` to
finish its update first (`EnsureUpdated`, which runs once per frame). Object order therefore does not matter.

## MovingPlatform2D

| Property | Type | Default | Notes |
|---|---|---|---|
| `travel` | `[x, y]` | `[4, 0]` | End position = start + travel (world units) |
| `speed` | number ≥ 0 | `2` | units/s |
| `pauseTime` | number 0–3600 | `0.5` | Seconds to wait at each end |
| `pingPong` | boolean | `true` | `true` = back and forth forever; `false` = move to the end once and stop |

Give the platform a `Rigidbody2D` with `bodyType: "Kinematic"` and a collider: the platform then drives the body's
velocity so physics carries riders. Without a body (or without a physics world) it moves the Transform directly.
It runs in the fixed step, so timing is exact: a trip takes `|travel| / speed` seconds.

---

## Complete example: platformer player, camera, parallax and a moving platform

Animation clip ids (`hero-idle`, …) are clip documents in `Animations/` (see the sprite animation docs); the clips
are optional, so delete those four lines if you have none. `tex-hero` is a texture asset id.

```json
{
  "formatVersion": 1,
  "id": "level-1",
  "name": "Level 1",
  "dimension": "2D",
  "objects": [
    {
      "id": "main-camera",
      "name": "Main Camera",
      "components": [
        { "type": "Transform", "position": [0, 0, 0] },
        { "type": "Camera", "orthographicSize": 6, "backgroundColor": "#1B2233" },
        { "type": "CameraFollow2D", "target": "player", "offset": [0, 1], "smoothTime": 0.15,
          "deadZone": [0.5, 0.75], "lookAhead": 1.5,
          "useBounds": true, "boundsMin": [-30, -8], "boundsMax": [30, 20] }
      ]
    },
    {
      "id": "bg-far",
      "name": "Background Far",
      "components": [
        { "type": "Transform", "position": [0, 2, 0] },
        { "type": "SpriteRenderer", "size": [80, 14], "color": "#2A3550", "layer": -20 },
        { "type": "Parallax2D", "scrollFactor": [0.2, 0.6], "camera": "main-camera" }
      ]
    },
    {
      "id": "bg-hills",
      "name": "Background Hills",
      "components": [
        { "type": "Transform", "position": [0, -1, 0] },
        { "type": "Parallax2D", "scrollFactor": [0.5, 0.8], "repeatWidth": 24 }
      ]
    },
    {
      "id": "bg-hills-a", "name": "Hills A", "parent": "bg-hills",
      "components": [
        { "type": "Transform", "position": [-24, 0, 0] },
        { "type": "SpriteRenderer", "size": [24, 6], "color": "#33405E", "layer": -10 }
      ]
    },
    {
      "id": "bg-hills-b", "name": "Hills B", "parent": "bg-hills",
      "components": [
        { "type": "Transform", "position": [0, 0, 0] },
        { "type": "SpriteRenderer", "size": [24, 6], "color": "#33405E", "layer": -10 }
      ]
    },
    {
      "id": "bg-hills-c", "name": "Hills C", "parent": "bg-hills",
      "components": [
        { "type": "Transform", "position": [24, 0, 0] },
        { "type": "SpriteRenderer", "size": [24, 6], "color": "#33405E", "layer": -10 }
      ]
    },
    {
      "id": "ground",
      "name": "Ground",
      "components": [
        { "type": "Transform", "position": [0, -4, 0] },
        { "type": "SpriteRenderer", "size": [60, 2], "color": "#3E4A5C" },
        { "type": "BoxCollider2D", "size": [60, 2] }
      ]
    },
    {
      "id": "lift",
      "name": "Moving Platform",
      "components": [
        { "type": "Transform", "position": [6, -1, 0] },
        { "type": "SpriteRenderer", "size": [3, 0.5], "color": "#56657A" },
        { "type": "Rigidbody2D", "bodyType": "Kinematic", "gravityScale": 0 },
        { "type": "BoxCollider2D", "size": [3, 0.5] },
        { "type": "MovingPlatform2D", "travel": [0, 4], "speed": 1.5, "pauseTime": 1, "pingPong": true }
      ]
    },
    {
      "id": "player",
      "name": "Player",
      "tag": "Player",
      "components": [
        { "type": "Transform", "position": [0, -2.25, 0] },
        { "type": "SpriteRenderer", "sprite": "tex-hero", "size": [1.5, 1.5], "order": 10 },
        { "type": "Rigidbody2D", "bodyType": "Dynamic", "gravityScale": 1 },
        { "type": "BoxCollider2D", "size": [0.8, 1.4] },
        { "type": "PlatformerController2D",
          "moveSpeed": 7, "jumpVelocity": 13, "airJumps": 1, "coyoteTime": 0.1, "jumpBufferTime": 0.12,
          "idleClip": "hero-idle", "runClip": "hero-run", "jumpClip": "hero-jump", "fallClip": "hero-fall" }
      ]
    }
  ]
}
```

For a **top-down** game, replace the player's controller and body with:

```json
{ "type": "Rigidbody2D", "bodyType": "Dynamic", "gravityScale": 0 },
{ "type": "BoxCollider2D", "size": [0.8, 0.8] },
{ "type": "TopDownController2D", "speed": 5, "acceleration": 40, "normalizeDiagonal": true }
```

If the clips are used, the player also needs an animation player component (`SpriteAnimator`) on the same object.

---

## Validation codes (TS1701–TS1749)

All are **warnings**: the game runs, but the component cannot work as intended. Each message names the object and
the JSON path (`objects[i].components[j].property`) and includes a fix.

| Code | Meaning | Fix |
|---|---|---|
| TS1701 | `PlatformerController2D` without a `Rigidbody2D` | Add a Dynamic `Rigidbody2D` |
| TS1702 | `PlatformerController2D` without a collider | Add a `BoxCollider2D` / `CircleCollider2D` |
| TS1703 | `PlatformerController2D` body is not Dynamic | Set `bodyType: "Dynamic"` |
| TS1704 | `TopDownController2D` with a Dynamic body whose `gravityScale` ≠ 0 | Set `gravityScale: 0` |
| TS1705 | `CameraFollow2D` has no `target` | Set `target` to the player's id |
| TS1706 | `CameraFollow2D` is not on a Camera object | Move it to the camera object |
| TS1707 | `CameraFollow2D` `boundsMin` is not below/left of `boundsMax` | Swap the corners |
| TS1708 | `CameraFollow2D` targets the camera itself or its child | Target a non-child object |
| TS1709 | `Parallax2D` camera has no `Camera` component, or the scene has no camera | Point `camera` at a camera object or use `null` |
| TS1710 | `Parallax2D` layer is a child of its camera | Make the layer a root object |
| TS1711 | `MovingPlatform2D` body is not Kinematic | Set `bodyType: "Kinematic"` |
| TS1712 | `MovingPlatform2D` has zero `travel` or `speed` | Set non-zero values |
| TS1713 | Several movement components on one object | Keep one |
| TS1714 | Controller has clips but no animation player on the object | Add a `SpriteAnimator` |
| TS1715 | `PathWalker` with a Dynamic 2D body whose `gravityScale` ≠ 0: it only walks left and right | Set `gravityScale: 0` |
| TS1716 | `PathWalker` with a Static 2D body | Set `bodyType: "Dynamic"` |

At runtime the same problems are logged once per component (category `gameplay`) instead of throwing.
