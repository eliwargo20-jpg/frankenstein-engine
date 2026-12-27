# Characters that find their own way

For 3D games, and 2D games seen from above. Blocks tell a character where to go; it finds the way around everything solid.
Code: `src/Engine/Tessera.Engine/Navigation/`. Blocks: `VisualScripting/BuiltInWalkBlocks.cs`. Tests: `Workflows/WalkingTests.cs`, `WalkableGroundTests.cs`.

## Blocks (Movement)

| Block | Id | Notes |
|---|---|---|
| walk to (place) with speed () (and wait / and go on) | `walking.walkTo` | An object as the place stands for its feet. Asking for the same place again changes nothing, so it can be in "forever" |
| follow (object) with speed () until () away | `walking.follow` | Goes on until "stop walking". With distance 0 it runs into the other one |
| stop walking | `walking.stop` | |
| walking? | `walking.isWalking` | No when it has arrived |
| can I walk to (place)? | `walking.canReach` | |
| length of my way to (place) | `walking.wayLength` | -1 without a way |
| when I arrive | `walking.whenArrived` | Following: each time it has caught up |
| when I find no way | `walking.whenNoWay` | |

Without a way it goes as near as it can. "Walk to" then ends, so "and wait" never waits for ever. "Follow" keeps trying, and goes on when a door opens.
A "walk to" that gets stuck for 5 seconds ends too.

## Component `PathWalker`

The blocks add it when it is missing. Add it yourself to change its settings and to see the walkable ground in the editor.

```json
{ "type": "PathWalker", "speed": 3, "faceDirection": true, "radius": 0, "height": 0, "stepHeight": 0.3, "maxSlope": 45 }
```

- `radius` and `height` are how much room it needs. 0 = as its colliders are. `height`, `stepHeight` and `maxSlope` (at most 80 degrees) are for 3D.
- It moves the body's velocity. Without a body it moves the object, in 3D along the floor.
- `speed` counts only when code calls `WalkTo` or `Follow` without a speed; the blocks always have one.
- C#: `WalkTo(place, speed)`, `Follow(object, distance, speed)`, `Stop()`, `IsWalking`, `Way`, `Arrived`, `FoundNoWay`, `PathWalker.WayTo(object, game, place)`.

## What is solid

Colliders that are not triggers, solid tilemaps included, on objects without a body or with a kinematic or static one. Things that physics moves count while
they lie still, if they may tip over (`canRotate`). Characters never count: walkers don't plan around each other, they bump and look for the way again.
Models with a `ModelCollider3D` count with every triangle: floors, stairs, ramps and hills up to `maxSlope` are ground, the rest is a wall.
The scene is looked at four times a second. When something solid has moved, the map is made again.

## How it works

- `WalkMap` cuts the ground into squares of about 0.4 times the radius, in pieces of 16 x 16 that are only looked at when a search comes near. Levels that are
  very large for the walker get bigger squares. For a model, only the triangles near a square are looked at. In 3D a square has a floor for each thing one can stand on, so ways lead over and under bridges.
- With a tilemap in 2D the squares fit into the tiles. A way one tile wide is found when the character is a little narrower than a tile.
- An opening should be about a fifth wider than the character.
- The search is A* with a small extra cost beside walls and drops. Corners that aren't needed are left out afterwards. One search looks at 60,000 squares at most.
- All walkers share a budget of squares per frame. It counts squares and not time, so a game plays the same way every time.

## Limits

- No jumps, ladders, or drops from an edge. Balls and tilted capsules are walked around, not over.
- 2D games seen from the side have gravity: there a walker only goes left and right, and says so once.
- `tiles.wayTo` and `tiles.stepsTo` still work as before. For very many enemies that all go to the same place on a tilemap they are cheaper.

## In the editor

Select an object with a `PathWalker`: the scene view marks the ground it can reach from where it stands. That changes at once when you move walls or the object.

Checks: TS1713 (another movement component on the same object), TS1715 (gravity in 2D), TS1716 (static body).
