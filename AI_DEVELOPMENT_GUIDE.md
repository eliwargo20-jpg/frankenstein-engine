# AI development guide

This guide is for AI coding agents (e.g. Claude Code) that build games with Tessera **only through files and the CLI**.
You never need the graphical editor. Everything the editor does is plain JSON on disk.

## The loop

```
tessera new MyGame --path <dir> --json        # 1. create (prints projectPath, startupScene)
# 2. edit JSON files (scenes, assets .meta) with normal file tools
tessera validate <dir>/MyGame --json          # 3. check: exit 0 = valid, 1 = errors
# 4. fix every issue using its file + path + hint, repeat 3
tessera run <dir>/MyGame --screenshot shot.png    # 5. render 30 frames, save a PNG, exit
# 6. look at shot.png; adjust; repeat
tessera build <dir>/MyGame                    # 7. package Builds/MyGame/MyGame.exe
```

Exit codes: `0` ok, `1` validation errors, `2` usage error, `3` runtime error.

## Rules that avoid most errors

1. **Every object needs exactly one `Transform`** component.
2. **Ids** match `^[A-Za-z0-9_.-]{1,64}$` and are unique: object ids and component ids within a scene, scene ids within the project, asset ids within the project. Readable ids are encouraged: `"player"`, `"player.sprite"`, `"level-1"`.
3. **`startupScene`** in the `.gameproj` is the scene's `id`, not its file name.
4. **Scenes** live in `Scenes/` and must end with `.scene.json`.
5. **Assets:** put files in `Assets/` and create a `<file>.meta` with an id, or run `tessera import <file> --project <dir> --json`, which copies the file and prints the id. Reference assets by that id (e.g. `SpriteRenderer.sprite`).
6. **Hierarchy:** set `"parent": "<object id>"`. Children's transforms are relative to the parent.
7. **Vectors** are arrays: `[x, y]` or `[x, y, z]`. **Colors** are `"#RRGGBB"` or `"#RRGGBBAA"`.
8. **Omitted properties use defaults.** Run `tessera components --json` to see each property's default, type and description.
9. **Unknown keys are errors** (typo protection). For notes, use keys that start with `_`, e.g. `"_comment"`.
10. **2D coordinates:** +x right, +y up, in world units. A camera with `orthographicSize: 5` shows 10 units of height; the width follows the window aspect ratio (16:9 at 1280×720 shows about 17.8 units).

## Minimal complete project

`MyGame/MyGame.gameproj`
```json
{ "formatVersion": 1, "id": "my-game", "name": "MyGame", "startupScene": "main",
  "window": { "title": "My Game", "width": 1280, "height": 720 } }
```

`MyGame/Scenes/Main.scene.json`
```json
{
  "formatVersion": 1, "id": "main", "name": "Main", "dimension": "2D",
  "objects": [
    { "id": "camera", "name": "Camera", "components": [
      { "type": "Transform", "id": "camera.t" },
      { "type": "Camera", "id": "camera.c", "orthographicSize": 5, "backgroundColor": "#20242C" } ] },
    { "id": "player", "name": "Player", "components": [
      { "type": "Transform", "id": "player.t", "position": [0, 0, 0] },
      { "type": "SpriteRenderer", "id": "player.s", "color": "#4FA3F7", "size": [1, 1] } ] }
  ]
}
```

Also create the standard folders (`Scenes Objects Scripts VisualScripts Assets Animations UI Materials Settings Builds`).
Missing folders are only warnings. `tessera new` creates them for you.

## Reading validation output

```json
{ "severity": "error", "code": "TS1204", "file": "Scenes/Main.scene.json",
  "path": "objects[1].components[1].type",
  "message": "Unknown component type \"SpriteRender\" on object 'Player'.",
  "hint": "Did you mean \"SpriteRenderer\"? Available components: Camera, Transform, SpriteRenderer." }
```
Apply the hint at that file and path, then validate again. All codes are listed in [docs/ai/VALIDATION_CODES.md](docs/ai/VALIDATION_CODES.md).

## What is not available yet (don't generate it)
- There is no audio yet.
- Skeletal animation and audio.

## Making it playable (Phase 2)
Games are playable without scripts by combining built-in components:

- **Player:** `SpriteRenderer` + `Rigidbody2D` + `BoxCollider2D` + `PlatformerController2D` (or `TopDownController2D` with `gravityScale: 0`).
- **Ground and walls:** `BoxCollider2D` with no rigidbody (static), or a `Tilemap` with `solid: true`.
- **Pickups:** a collider with `isTrigger: true`.
- **Camera:** `CameraFollow2D` with `target` set to the player's id.
- **Extras:** `SpriteAnimator` (clips in `Animations/*.anim.json`), `Parallax2D`, `MovingPlatform2D`, `ParticleEmitter2D`.

Controls come from `Settings/input.json` (see [docs/ai/INPUT.md](docs/ai/INPUT.md)). Verify gameplay without a keyboard:

```
tessera run <project> --frames 150 --input "Right@30-120; Space@60-80" --screenshot shot.png --debug-physics
```

The same project, input script and frame count always produce the same picture. Component details:
[PHYSICS2D.md](docs/ai/PHYSICS2D.md), [GAMEPLAY_COMPONENTS.md](docs/ai/GAMEPLAY_COMPONENTS.md),
[ANIMATION.md](docs/ai/ANIMATION.md), [TILEMAPS_AND_PARTICLES.md](docs/ai/TILEMAPS_AND_PARTICLES.md), [PARTICLE_EFFECTS.md](docs/ai/PARTICLE_EFFECTS.md).
`examples/HelloTessera` is a complete playable scene.

## Custom logic with block scripts (Phase 3)
For behaviour the built-in components don't cover (pickups, patrols, counters, doors, spawning), write a block script in
`VisualScripts/<Name>.blocks.json` and attach it with `{ "type": "VisualScript", "script": "<script id>" }`. Blocks are
Scratch-style statements with nested value blocks. See [docs/ai/VISUAL_SCRIPTING.md](docs/ai/VISUAL_SCRIPTING.md); `tessera blocks --json`
lists every block, and `tessera code <project> --script <id>` shows the equivalent C#.

## 3D scenes (Phase 5)
Set `"dimension": "3D"` on the scene and give the camera `"projection": "Perspective"`. Then build the scene from:
- `MeshRenderer` (built-in `shape`, or a `.gltf`/`.glb`/`.obj` `model`) with a `material` from `Materials/*.material.json`
- `Light` (one Directional with `castShadows`, plus one Ambient)
- `Rigidbody3D` with `BoxCollider3D`/`SphereCollider3D`/`CapsuleCollider3D`
- `CharacterController3D` + `CameraFollow3D` for a player

Objects face their local -Z. `rotation: [-50, -30, 0]` aims a sun down and to the side. Full reference:
[docs/ai/3D.md](docs/ai/3D.md); example: `examples/Hello3D`.

## C# scripts (Phase 4)
When blocks are not enough, write C# in `Scripts/<Name>.cs`:
- components: a class with `[ComponentInfo("Name")]` deriving from `Component`
- blocks: public static methods with `[Block("label {param}")]`

Check them with `tessera compile <project> --json`. It never runs code; errors come with file, line and column. Scripts
**run only in trusted projects**: pass `--trust-scripts` to `tessera run` (or run `tessera trust <project>` once). Only do
that for code you wrote or reviewed. Details: [docs/ai/CSHARP_SCRIPTING.md](docs/ai/CSHARP_SCRIPTING.md); example:
`examples/ScriptedTessera`.

## Reference
- [docs/ai/PROJECT_FORMAT.md](docs/ai/PROJECT_FORMAT.md): every file and field
- [docs/ai/COMPONENTS.md](docs/ai/COMPONENTS.md): component reference
- [docs/ai/CLI.md](docs/ai/CLI.md): all commands and options
- [docs/schemas/](docs/schemas/): JSON Schemas (point your editor or validator at them)
- [examples/HelloTessera](examples/HelloTessera): a complete hand-written project
