# 2D physics (Physics2D)

Tessera's 2D physics runs on **Box2D** (the Box2D.NET port, MIT, pure C#) since 2026-12-20, in every project. Shapes are
**boxes and circles that turn with their objects**; bodies can tip over and roll (`canRotate`), and **joints** (hinge,
distance/rope/spring, fixed, slider) tie them together (since 2026-12-21).
Source: `src/Engine/Tessera.Engine/Physics2D/` (`PhysicsWorld2D.cs` gathers objects, runs triggers, callbacks and queries;
`PhysicsWorld2D.Box2D.cs` is the bridge to Box2D; `PhysicsWorld2D.Joints.cs` the joints; `Joints2D.cs` the joint
components; `StaticOutline2D.cs` merges static boxes into outlines).

## Units and conventions

| Quantity | Unit | Notes |
|---|---|---|
| Position, size | world units | 1 unit = 1 tile/sprite by convention. x right, y **up**. |
| Velocity | units/s | `Rigidbody2D.velocity` |
| Gravity | units/s² | `physics.gravity` in the project file, default `[0, -20]` |
| Mass | kg (relative) | only ratios matter (pushing, impulses) |
| Force | kg·units/s² | `AddForce`, cleared after every step |
| Angle, turn speed | degrees, degrees/s | counter-clockwise positive; `Transform.rotation.z`, `Rigidbody2D.angularVelocity` |
| Torque | kg·units²/s² | `AddTorque`, counter-clockwise positive, cleared after every step |
| Time step | s | `physics.fixedTimestep`, default 1/60 |

Colliders **turn with their object** (its world rotation, `rotation.z`), for every body type and for static colliders.
Scale is applied first: box size × |world scale|, circle radius × max(|scale.x|, |scale.y|), offset × scale, then the
offset is turned by the object's angle. A box turned by a whole number of quarter turns is treated as upright.

Who turns a body:

| Body | Turns |
|---|---|
| Dynamic, `canRotate: false` (default) | Never by physics: it keeps the angle its Transform has (scripts may still set it). Right for characters. |
| Dynamic, `canRotate: true` | Bumps, pushes, `AddTorque`, `angularVelocity` and joints turn it; its turning inertia comes from its shapes, scaled to its `mass`. Crates, balls, wheels. |
| Kinematic | By `angularVelocity`, or by scripts turning the Transform (a turn made by a script is done with a turning speed, so what it touches is swept along). |
| Static | Only by scripts (each change rebuilds that static shape). |

## Components

```jsonc
{ "type": "Rigidbody2D", "bodyType": "Dynamic", "mass": 1, "gravityScale": 1, "linearDamping": 0,
  "velocity": [0, 0], "continuous": false, "canRotate": false, "angularVelocity": 0, "angularDamping": 0, "canSleep": true }
{ "type": "BoxCollider2D", "size": [1, 1], "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
{ "type": "CircleCollider2D", "radius": 0.5, "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
{ "type": "CapsuleCollider2D", "size": [1, 2], "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
{ "type": "PolygonCollider2D", "points": [[-0.5, -0.5], [0.5, -0.5], [0, 0.5]], "offset": [0, 0], "isTrigger": false, "layer": 0, "friction": 0.2, "bounciness": 0 }
```

* **At rest**: a Dynamic body that has been still for half a second sleeps and costs almost nothing. It wakes when something touches it, when what it
  stands on moves or disappears, and when a block, script or the Inspector changes it. `"canSleep": false` keeps it awake; that is rarely needed.
  How still and how long is deliberately not a setting, and touching always wakes.

Every collider also has `"oneWay": false` (see [One-way platforms](#one-way-platforms)).

* **Capsule**: a box whose two short ends are fully rounded. The longer side of `size` is its length, the shorter its
  thickness (so `[1, 2]` stands up, `[2, 1]` lies down). It scales with the object and turns with it. Good for characters: the
  round bottom rides over small steps and seams where a box catches.
* **Polygon**: `points` are the corners in local units, in order around the shape (either direction). Dents are allowed: the
  outline is split into convex pieces of at most 8 corners each (ear clipping, then merging; F2 shows the seams faintly).
  It must have 3 to 256 corners, some area, and must not cross itself (TS1566; the collider is then ignored with a warning in
  the log). Points scale with the object (a negative scale mirrors them) and turn with it. In the editor, drag the corners in
  the Scene view, or type `x, y; x, y; …` in the Inspector and press Enter.

| Setup | Behaviour |
|---|---|
| Collider, no Rigidbody2D | **Static**: never moves, blocks bodies. |
| Rigidbody2D `Static` + collider | Same as static. |
| Rigidbody2D `Dynamic` + collider | Gravity, forces, collisions, pushed by kinematic bodies, carried by moving platforms. |
| Rigidbody2D `Kinematic` + collider | Moves only by its `velocity` (or by scripts setting the transform). No gravity, never pushed, passes through statics. Pushes and carries dynamic bodies. |
| Rigidbody2D without collider | Moves (gravity/velocity) but never collides (validation warning TS1551). |
| Collider on a child of a moving body (no own Rigidbody2D) | A solid one becomes **part of the parent body** (a compound shape: it collides with the world and moves with the parent; TS1555 info). As a trigger (hitbox, ground sensor) it detects everything, including static colliders and static triggers. |
| Tilemap / any `IStaticColliderProvider2D` | Its boxes are static colliders owned by that component. |

Only objects that are **active in the hierarchy** take part. Objects can be created, destroyed, activated or
deactivated at any time: the world rediscovers bodies every step.

## Each fixed step

The runtime calls, per frame: `OnStart` → *N* × (`OnFixedUpdate` on all components, then `Physics2D.Step`) →
`OnUpdate` → `OnLateUpdate`. Inside `Step`:

1. Gather bodies and colliders; reset `isGrounded`/`groundNormal`.
2. Copy them into the Box2D world: new bodies and shapes are made, removed ones destroyed, moved objects teleported,
   and velocity, mass, gravity scale, damping and forces set. Static boxes (separate colliders and tilemap tiles alike)
   are merged into outlines, so bodies slide across tile seams without catching; the outline is rebuilt only when a
   static box changes. A dynamic body whose shape starts inside a static box is pushed out the shortest way first.
3. Box2D steps once, with `SolverIterations` sub-steps (default 4, 1–16) and continuous collision against static
   geometry.
4. Positions are written back to `Transform.position` (as **local** position for parented objects) and velocities to
   `Rigidbody2D.velocity`; contacts set `isGrounded` and give the collision callbacks.
5. Trigger overlaps are detected along each body's path, then Enter/Stay/Exit callbacks run.

### Fast bodies

Every dynamic body is kept from passing through static geometry, however fast it moves. Turn on `continuous` (a Box2D
"bullet") for small fast bodies that must also hit other moving bodies, such as bullets. Bodies without it can pass
through other dynamic bodies when they move more than their own size per step.

Triggers are tested along each body's path during the step, not only where it ends, so a fast body still hits a thin
coin, checkpoint or kill zone it flies over.

### Friction and bounciness

* Combined friction = `sqrt(a × b)`; combined bounciness = `max(a, b)` (Box2D's rules).
* A controller that **sets** `velocity.x` each fixed step walks at full speed on any ground.
* Against static/kinematic **walls**, a body that touched a wall and no floor in the last step gets no friction, so
  players don't stick to walls while pressing into them (`PhysicsWorld2D.WallFriction = true` changes this).
* Impacts slower than `BounceThreshold` (1 u/s) never bounce, so resting bodies settle.
* `linearDamping` is applied on every sub-step, so it slows bodies slightly more than one step of `1 / (1 + d × dt)`.

### Grounding and moving platforms

* `isGrounded` is true when, at the end of the step, the body touches something whose contact normal has `y > 0.7`
  (slopes up to ~45°); `groundNormal` is that normal (zero when not grounded). Read it in `OnFixedUpdate`.
* A dynamic body grounded on a **kinematic** body moves with it (velocity-driven or transform-driven, e.g. a script
  tweening the platform's position; moves above `MaxCarryDistance` = 4 units count as teleports and don't carry).
  Kinematic bodies push dynamic ones.
* `Rigidbody2D.velocity` of a body standing on a moving platform is its speed **relative to the platform**, so a
  controller that sets `velocity.x` walks on the platform the same way as on the ground. Jumping off keeps the
  platform's speed.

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

## One-way platforms

Turn on `oneWay` on any solid collider (box, circle, capsule or polygon) and it only blocks from one side: things **jump up
through it from below and land on top**. "Up" is the platform object's own up side, so turning the object turns the platform
(upside down, it lets things fall through and blocks from below). It works on static, kinematic (moving lifts) and dynamic
platforms.

* A contact is solid only when the other body touches the top side (the contact normal is within about 45° of up) and was not
  already inside the platform at the start of the step (a small allowance covers one step of falling speed).
* A body that started passing through keeps passing until the two are apart, so walking into a platform from the side or
  jumping up through it never snaps the body onto the top. A body that landed stays on until it leaves.
* `Rigidbody2D.DropThroughPlatforms()` (block "drop through platforms") lets that body fall through every one-way platform it
  stands on, for this step. Call it once; it lands on the next solid surface.
* Raycasts and overlap checks see one-way platforms like any collider. Triggers ignore `oneWay` (TS1567 info).
* Blocks: "one-way platform on/off" sets `oneWay` on every collider of the object.

## Joints

A joint sits on an object with a **Dynamic or Kinematic Rigidbody2D** and ties it to `connectedBody` (an object id), or
pins it to the world when `connectedBody` is null (or names an object without a moving body). Several joints may sit on
one object. Anchors are in the object's own units (scaled and turned with it).

```jsonc
// shared by all four
"connectedBody": null, "anchor": [0, 0], "collideConnected": false, "breakForce": 0
{ "type": "HingeJoint2D", "useMotor": false, "motorSpeed": 90, "maxMotorTorque": 100,
  "useLimits": false, "lowerAngle": -45, "upperAngle": 45 }
{ "type": "DistanceJoint2D", "connectedAnchor": [0, 0], "length": 0, "rope": false, "spring": 0, "damping": 0.5 }
{ "type": "FixedJoint2D", "spring": 0, "damping": 0.5 }
{ "type": "SliderJoint2D", "angle": 0, "useLimits": false, "lowerLimit": -2, "upperLimit": 2,
  "useMotor": false, "motorSpeed": 1, "maxMotorForce": 100 }
```

| Joint | What it does |
|---|---|
| HingeJoint2D | The object swings around `anchor` (doors, pendulums, wheels). Needs `canRotate` on a Dynamic body to swing. Motor in degrees/s; limits in degrees from where it started. `CurrentAngle` reads the swing. |
| DistanceJoint2D | Keeps `anchor` and `connectedAnchor` (on the connected object, or a world point when there is none) `length` apart (0 = the distance at the start). `rope`: may go slack, never longer. `spring` > 0: bounces per second. |
| FixedJoint2D | Glues the two together (`spring` > 0 makes the glue give a little). |
| SliderJoint2D | Slides along a line at `angle` degrees (turned with the object) and doesn't turn. Limits and motor along the line; `CurrentPosition` reads the slide. |

* The joint is made the first time physics sees it and remembers where both ends sit on their bodies. Changing a
  setting (motor, limits, length, stiffness, `collideConnected`) applies to the existing joint; changing
  `connectedBody` or an anchor makes it again from where the objects are at that moment (`Reattach()` does the same).
* `breakForce` > 0: when the joint pulls harder than that, it breaks (`IsBroken`, logged). `Repair()` makes it hold
  again from where the objects are. `CurrentForce` reads the last step's pull.
* Pinned to a static object, a joint holds at the world point where it was made; it doesn't follow that object if a
  script moves it later.
* Removing the component (or the object) lets go.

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
| TS1555 | info | collider without Rigidbody2D under a moving body (it becomes part of that body) |
| TS1556 | — | no longer reported (colliders turn since 2026-12-21) |
| TS1557 | warning | collider larger than / further than 100000 units (precision) |
| TS1558 | error | non-finite physics value (velocity, offset, mass, …) |
| TS1559 | info | `continuous` on a non-dynamic body has no effect |
| TS1560 | warning | dynamic body starts inside static geometry (upright boxes only) |
| TS1561 | warning | joint on an object without a Dynamic or Kinematic Rigidbody2D (it does nothing) |
| TS1562 | warning | joint's `connectedBody` names an object that isn't in the scene |
| TS1563 | error | joint connected to its own object |
| TS1564 | info | hinge on a Dynamic body with `canRotate` off (it can't swing) |
| TS1565 | error | CapsuleCollider2D `size` not positive |
| TS1566 | error | PolygonCollider2D outline can't be used: fewer than 3 corners, no area, crosses itself, or more than 256 corners |
| TS1567 | info | `oneWay` on a trigger has no effect |

Range errors on `mass`, `radius`, `friction`, `bounciness`, `layer`, `linearDamping` are reported as TS1210 while loading.

## Tuning tips

**Platformers**
* Gravity around `[0, -20]` to `[0, -40]`; jump by setting `velocity.y` (e.g. `sqrt(2 × g × height)`), not with forces.
* Set horizontal `velocity.x` directly in `OnFixedUpdate`; use `isGrounded` for jumping and coyote time.
* Give the player a box slightly narrower than a tile (0.8 × 0.9) so it fits through 1-tile gaps; tiles from a tilemap
  or separate 1×1 boxes are merged into one outline and don't snag.
* Moving platforms: Kinematic Rigidbody2D + BoxCollider2D; move by `velocity` or by script.
* One-way platforms: set `oneWay: true` on the platform's collider; to drop through, call `DropThroughPlatforms()` when
  the player presses down.
* A capsule player (e.g. `[0.8, 1.8]`) slides over small steps and tile seams; keep `canRotate` off so it stays upright.
* Slopes and hills: a static PolygonCollider2D.

**Top-down**
* `gravityScale: 0` on every body (or project gravity `[0, 0]`); use `linearDamping` 5–10 for quick stopping, or set
  velocity directly each fixed step.
* Walls have no friction by default, so characters slide along them diagonally.

**Bullet hells / many objects**
* Make bullets **triggers** or Kinematic, and detect hits with `OnTriggerEnter2D`. Performance tests cover 1000
  dynamic boxes and 2000 trigger bullets per step.
* Don't move static colliders (no Rigidbody2D) every frame: each change rebuilds the static outline. Use a Kinematic
  body for anything that moves.
* Keep objects near the origin and colliders reasonably sized. Triggers and queries use a grid whose cell size
  (`PhysicsWorld2D.CellSize`, default 2 units) works best at 1–4× a typical object size.

## Limitations

* No slopes from tilemaps or layer collision matrix. Tilemaps stay axis-aligned (a rotated tilemap is reported as TS1658).
* Only upright static boxes are merged into the outline. Turned boxes, capsules, polygons and one-way platforms are their own
  shapes, so a box sliding across where one meets the ground can catch slightly.
* Bodies falling fast onto any surface (one-way or not) sink about 0.15 units into it for a frame or two before Box2D pushes
  them out; this is normal Box2D behaviour.
* Capsules and polygons count as turned for TS1560, so a body that starts inside one is not reported.
* Turned static boxes are separate boxes, not part of the merged outline, so a body sliding from a turned box onto an
  upright one can catch slightly on the seam.
* A turned box that starts inside static geometry is not reported by TS1560 and is not pushed out before the first step
  (Box2D separates it during the step).
* A kinematic body pushing a dynamic body into a wall can squeeze it into the wall (no crushing callback).
* Moving a static collider (no Rigidbody2D) by script works, but bodies on it are not carried, and each move rebuilds
  the static outline; use Kinematic.
* The outline of static boxes is solid on one side: a body that starts inside a static box is pushed out the shortest
  way, which can be the far side of a thin wall.
* The Box2D world is released when the game stops (`PhysicsWorld2D.Dispose`); worlds that are never disposed are
  released by the garbage collector.
