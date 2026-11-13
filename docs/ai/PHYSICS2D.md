# 2D physics (Physics2D)

Tessera's 2D physics is an arcade-style simulation of **axis-aligned boxes and circles** for platformers, top-down
games and bullet hells. It favors stable, predictable movement over realistic rigid-body dynamics. Source:
`src/Engine/Tessera.Engine/Physics2D/`.

## Units and conventions

| Quantity | Unit | Notes |
|---|---|---|
| Position, size | world units | 1 unit = 1 tile/sprite by convention. x right, y **up**. |
| Velocity | units/s | `Rigidbody2D.velocity` |
| Gravity | units/s² | `physics.gravity` in the project file, default `[0, -20]` |
| Mass | kg (relative) | only ratios matter (pushing, impulses) |
| Force | kg·units/s² | `AddForce`, cleared after every step |
| Time step | s | `physics.fixedTimestep`, default 1/60 |

Rotation is **ignored** by physics: boxes are always axis-aligned and objects never rotate. A rotated object keeps an
axis-aligned collider of its unrotated size (validation reports TS1556). Scale is applied: box size × |world scale|,
circle radius × max(|scale.x|, |scale.y|), offset × scale.

## Components

```jsonc
{ "type": "Rigidbody2D", "bodyType": "Dynamic", "mass": 1, "gravityScale": 1, "linearDamping": 0,
  "velocity": [0, 0], "continuous": false }
{ "type": "BoxCollider2D", "size": [1, 1], "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
{ "type": "CircleCollider2D", "radius": 0.5, "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
```

| Setup | Behaviour |
|---|---|
| Collider, no Rigidbody2D | **Static**: never moves, blocks bodies. |
| Rigidbody2D `Static` + collider | Same as static. |
| Rigidbody2D `Dynamic` + collider | Gravity, forces, collisions, pushed by kinematic bodies, carried by moving platforms. |
| Rigidbody2D `Kinematic` + collider | Moves only by its `velocity` (or by scripts setting the transform). No gravity, never pushed, passes through statics. Pushes and carries dynamic bodies. |
| Rigidbody2D without collider | Moves (gravity/velocity) but never collides (validation warning TS1551). |
| Collider on a child of a moving body (no own Rigidbody2D) | Geometry that follows the parent; it never blocks its own parent body (TS1555 info). As a trigger (hitbox, ground sensor) it detects everything, including static colliders and static triggers. Put solid colliders on the body object itself (use `offset`) for compound shapes. |
| Tilemap / any `IStaticColliderProvider2D` | Its boxes are static colliders owned by that component. |

Only objects that are **active in the hierarchy** take part. Objects can be created, destroyed, activated or
deactivated at any time: the world rediscovers bodies every step.

## Each fixed step

The runtime calls, per frame: `OnStart` → *N* × (`OnFixedUpdate` on all components, then `Physics2D.Step`) →
`OnUpdate` → `OnLateUpdate`. Inside `Step`:

1. Gather bodies and colliders; reset `isGrounded`/`groundNormal`.
2. Kinematic bodies move by `velocity × dt`.
3. Dynamic bodies integrate (semi-implicit Euler): `v += (gravity × gravityScale + force / mass) × dt`, then
   `v *= 1 / (1 + linearDamping × dt)`; forces are cleared.
4. Each dynamic body: carried by the kinematic body it stood on last step; pushed out of anything it overlaps (e.g. a
   kinematic body moved into it); then moved **X first, then Y** with swept box tests against static and kinematic
   geometry (no snagging on tile seams). Velocity into a surface is removed (or reflected by `bounciness`) and friction
   is applied.
5. Dynamic–dynamic contacts: position correction split by inverse mass, restitution and friction impulses.
6. Positions are written back to `Transform.position` (as **local** position for parented objects) and velocities to
   `Rigidbody2D.velocity`.
7. Trigger overlaps are detected, then Enter/Stay/Exit callbacks run.

### Fast bodies

A move larger than half a body's smallest size is split into sub-steps (a quarter for `continuous: true`), up to
`MaxSubsteps` (128). Boxes are swept exactly against static/kinematic boxes, so even a box moving 10 units per step stops
at a 0.1-unit wall. Use `continuous` for small fast bodies such as bullets. A `continuous` body is also swept against
other **dynamic** bodies: if it would pass through one within a step, it is moved back to the first point of contact and
the collision is resolved normally (the target is pushed and `OnCollisionEnter2D` fires). Bodies without `continuous`
can still pass through other dynamic bodies when they move more than their own size per step.

Triggers are tested along each body's path during the step, not only where it ends, so a fast body still hits a thin
coin, checkpoint or kill zone it flies over.

### Friction and bounciness

* Combined friction = `sqrt(a × b)`; combined bounciness = `max(a, b)`.
* Friction is Coulomb-style: tangential speed drops by `friction × impact speed` per contact, so a box sliding at 5 u/s
  on friction 0.5 under gravity 20 stops after ~1.25 units. A controller that **sets** `velocity.x` each fixed step
  still walks at full speed on high-friction ground.
* Against static/kinematic **walls** (contact normal mostly horizontal) no friction is applied by default, so players
  don't stick to walls while pressing into them (`PhysicsWorld2D.WallFriction = true` changes this). Floors, ceilings
  and dynamic–dynamic contacts always use friction.
* Impacts slower than `BounceThreshold` (1 u/s) never bounce, so resting bodies settle.

### Grounding and moving platforms

* `isGrounded` is true when, during the last step, the body touched something whose contact normal has `y > 0.7`
  (slopes up to ~45°); `groundNormal` is that normal (zero when not grounded). Read it in `OnFixedUpdate`.
* A dynamic body grounded on a **kinematic** body is moved by that body's displacement each step (velocity-driven or
  transform-driven, e.g. a script tweening the platform's position; moves above `MaxCarryDistance` = 4 units count as
  teleports and don't carry).

## Callbacks

Override on any component of either object:

| Method | When |
|---|---|
| `OnCollisionEnter2D / Stay2D / Exit2D(Collision2D)` | two **non-trigger** colliders started / keep / stopped touching |
| `OnTriggerEnter2D / Stay2D / Exit2D(Collision2D)` | a pair where **either** collider is a trigger |

* Called on **all components of both objects**. `collision.Other` is the other object, `OtherCollider` its collider
  (or the tilemap/provider component), `ThisCollider` yours, `Normal` points **from the other object towards this
  one** (landing on the ground gives `(0, 1)`), `Point` is an approximate contact point, `RelativeVelocity` is this
  body's velocity minus the other's.
* Order per step: all Enter, then Stay, then Exit. Stay fires every step while touching (a resting body touches the
  ground every step).
* Exit fires when the objects separate, when either is **deactivated or destroyed**, or when a collider is removed.
  Removed/inactive objects themselves receive no callbacks.
* Triggers detect static, kinematic and dynamic colliders; two static colliders never generate events.
* When one contact fires callbacks on both objects, the side with the smaller component id (ordinal) is called first, so
  the order is the same in every run and process.
* Callbacks may destroy objects or create new ones. Exceptions are caught and logged (`physics` category); other
  listeners still run. Calling `Step` from a callback is ignored.

## Queries

```csharp
var physics = Game?.Physics2D;                       // null in the editor
RaycastHit2D? hit = physics?.Raycast(origin, Vector2.UnitY * -1, 0.6f, layerMask: 1 << 0, ignore: GameObject);
if (hit is { } h) { /* h.Object, h.Collider, h.Point, h.Normal, h.Distance */ }
IReadOnlyList<GameObject> near = physics?.OverlapCircle(pos, 3f) ?? [];
IReadOnlyList<GameObject> inBox = physics?.OverlapBox(center, size, includeTriggers: true) ?? [];
```

* Raycasts skip triggers and the `ignore` object (and colliders attached under it); a ray that starts inside a
  collider hits it at distance 0. Use `float.PositiveInfinity` for an unlimited ray.
* Layer masks: bit `1 << layer` (layer 0–31 on each collider; `-1` = all). There is no layer collision matrix yet: all
  layers collide with each other.
* Queries see positions from the end of the last physics step. Call `PhysicsWorld2D.SyncTransforms()` after
  teleporting objects in a script if you need to query them in the same frame (or set `AutoSyncTransforms`).
* `PhysicsWorld2D` also has non-allocating overloads `OverlapBox(center, size, List<GameObject> results, …)` and
  `OverlapCircle(center, radius, List<GameObject> results, …)` for per-frame use.

## Debugging

* **F2** in a running game, or `tessera run --debug-physics`, draws collider outlines: static **green**, dynamic
  **cyan**, kinematic **orange**, triggers **yellow**, plus contact normals in red. The editor uses the same
  `PhysicsDebugDraw.AddColliders`.
* Physics warnings (non-finite values, degenerate colliders, failing tilemap providers) are logged once per object in
  the `physics` log category.

## Validation codes (TS1551–TS1599)

| Code | Severity | Meaning |
|---|---|---|
| TS1551 | warning | Rigidbody2D without a collider on the same object |
| TS1552 | error | BoxCollider2D `size` not positive |
| TS1553 | warning | collider object has zero world scale (collider ignored) |
| TS1554 | warning | moving Rigidbody2D nested inside another moving Rigidbody2D |
| TS1555 | info | collider without Rigidbody2D under a moving body (acts as attached static geometry) |
| TS1556 | info | rotated collider (rotation ignored) |
| TS1557 | warning | collider larger than / further than 100000 units (precision) |
| TS1558 | error | non-finite physics value (velocity, offset, mass, …) |
| TS1559 | info | `continuous` on a non-dynamic body has no effect |
| TS1560 | warning | dynamic body starts inside static geometry |

Range errors on `mass`, `radius`, `friction`, `bounciness`, `layer`, `linearDamping` are reported as TS1210 while loading.

## Tuning tips

**Platformers**
* Gravity around `[0, -20]` to `[0, -40]`; jump by setting `velocity.y` (e.g. `sqrt(2 × g × height)`), not with forces.
* Set horizontal `velocity.x` directly in `OnFixedUpdate`; use `isGrounded` for jumping and coyote time.
* Give the player a box slightly narrower than a tile (0.8 × 0.9) so it fits through 1-tile gaps; tiles from a tilemap
  or separate 1×1 boxes don't snag.
* Moving platforms: Kinematic Rigidbody2D + BoxCollider2D; move by `velocity` or by script.
* One-way platforms are not built in yet (planned).

**Top-down**
* `gravityScale: 0` on every body (or project gravity `[0, 0]`); use `linearDamping` 5–10 for quick stopping, or set
  velocity directly each fixed step.
* Walls have no friction by default, so characters slide along them diagonally.

**Bullet hells / many objects**
* Make bullets **triggers** (trigger-only bodies skip collision resolution) or Kinematic, and detect hits with
  `OnTriggerEnter2D`. The broadphase is a uniform spatial hash with reused buffers; performance tests cover 1000
  dynamic boxes and 2000 trigger bullets per step.
* Keep objects near the origin and colliders reasonably sized; the broadphase cell size (`PhysicsWorld2D.CellSize`,
  default 2 units) works best at 1–4× a typical object size.

## Limitations (Phase 2)

* No rotation, angular velocity, joints, polygons, slopes from tilemaps, one-way platforms or layer collision matrix.
* Dynamic–dynamic contacts are not swept (fast dynamic bodies can pass through each other).
* A kinematic body pushing a dynamic body into a wall can squeeze it into the wall (no crushing callback).
* Stacks of many dynamic boxes settle with a few millimetres of overlap (position slop).
* Moving a static collider (no Rigidbody2D) by script works, but bodies on it are not carried; use Kinematic.
