# Prefabs

A prefab is a reusable object (with its children) saved in `Prefabs/<Name>.prefab.json`. A scene can hold many
**copies** of it. Change the prefab and every copy changes; each copy keeps its own position, rotation and name, and
any change made on the copy itself.

## In the editor

| Action | Where |
|---|---|
| Make a prefab | Right-click an object in the Hierarchy → **Make Prefab**. The object becomes the first copy. |
| Add a copy | Drag the prefab from the Assets tab into the Scene view, double-click it, or press **Place in Scene**. |
| Change every copy | Change any copy, then **Apply to Prefab** (bar at the top of the Inspector, or the Hierarchy menu). |
| Undo a copy's own changes | **Revert** |
| Stop following the prefab | **Unlink**: the objects stay, as ordinary objects. |

Copies show a ◆ in the Hierarchy. Making, applying and reverting are undoable; undo also puts the prefab file back.
Other scenes pick up prefab changes when they are opened, run or validated.

## In blocks and C#

Block `add prefab (name or id) at x () y ()` (id `scene.spawnPrefab`), in C# `Prefab.Spawn(Scene, "Enemy", x, y)`.
The prefab is found by id, then name, then file name. Spawning stops at the scene's object limit.

## File format

`Prefabs/*.prefab.json` ([schema](../schemas/prefab.schema.json)):

```json
{ "formatVersion": 1, "id": "enemy.prefab", "name": "Enemy",
  "objects": [ { "id": "enemy.root", "name": "Enemy", "parent": null, "components": [ { "type": "Transform" } ] } ] }
```

Exactly one top object. Object and component ids are local to the prefab file.

Objects in a scene that belong to a copy have a `prefab` key ([scene schema](../schemas/scene.schema.json)):

```json
"prefab": { "id": "enemy.prefab", "object": "enemy.root", "overrides": ["SpriteRenderer.color"], "added": [] }
```

- `object`: the matching object in the prefab.
- `overrides`: properties the copy changed itself. `name`, `active`, `tag`, `Type.property`, `Type#2.property`
  (second component of a type), `-Type` (component removed on the copy) and, on the top object only,
  `-object:<prefab object id>` (prefab object deleted from the copy). The top object's name, position and rotation
  always belong to the copy.
- `added`: ids of components the copy added itself.

When a scene loads, copies are brought up to date: new prefab objects and components are added, removed ones are
removed, and properties not in `overrides` take the prefab's values. Objects a person added under a copy are never
removed. Values that are object ids inside the prefab are changed to the matching ids in the copy.

## Limits

- Prefabs inside prefabs are not supported; `prefab` keys inside a prefab file are dropped.
- A copy of a prefab that is missing keeps its data and gets warning TS2203.

## Validation codes

| Code | Meaning / fix |
|---|---|
| TS2201 | The prefab file can't be read (bad JSON, no id, newer format) |
| TS2202 | Two prefabs (or a prefab and another asset) use the same id |
| TS2203 | A scene object is a copy of a prefab that doesn't exist; it keeps its data (warning). Unlink it or restore the prefab |
| TS2204 | A prefab needs exactly one top object and at least one object |
