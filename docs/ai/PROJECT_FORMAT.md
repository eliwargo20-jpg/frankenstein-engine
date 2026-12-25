# Project format (formatVersion 1)

All files are UTF-8 JSON. Comments (`//`, `/* */`) and trailing commas are accepted when reading. The engine writes
2-space indentation, LF line endings and stable key order, so diffs stay small. Keys that start with `_` are ignored
everywhere and can hold notes. The editor keeps them in scenes, scripts and prefabs, and also keeps whatever it can't read there. Comments are not written back.

```
MyGame/
  MyGame.gameproj          project settings (exactly one per folder)
  Scenes/*.scene.json      scenes
  Assets/**                images, audio, models; each with a <file>.meta sidecar
  Effects/*.effect.json    particle effects, see PARTICLE_EFFECTS.md
  Drawings/*.drawing.json  sources of pictures made in the editor, see DRAWINGS.md
  Prefabs/*.prefab.json    prefabs (reusable objects), see PREFABS.md
  Objects/ Scripts/ VisualScripts/ Animations/ UI/ Materials/ Settings/   (used by later phases)
  Builds/                  build output (git-ignored)
  .tessera/                engine-managed: backups/, autosave/, play/, trash/ (assets deleted in the editor) (git-ignored)
```

## Stable ids
Projects, scenes, objects, components and assets each have an `id` matching `^[A-Za-z0-9_.-]{1,64}$`. References
always use ids, never names or paths, so renaming and moving things never breaks them. The editor generates GUIDs;
hand-written files may use readable ids.

| Scope | Must be unique within |
|---|---|
| scene id | project |
| object id, component id | scene |
| asset id | project |

## `<Name>.gameproj`
Schema: [../schemas/project.schema.json](../schemas/project.schema.json)

| Field | Required | Description |
|---|---|---|
| `formatVersion` | yes | `1` |
| `id` | yes | project id |
| `name` | yes | display name; build output is named after it |
| `description` | no | |
| `engineVersion` | no | written by the engine (informational) |
| `startupScene` | for run/build | scene **id** to load first |
| `fastLoops` | no | `true` = loops that only calculate do their turns at once. Written for new projects; missing = `false` |
| `window` | no | `title`, `width` (64–16384), `height`, `vsync`, `resizable` |

## `Scenes/<Name>.scene.json`
Schema: [../schemas/scene.schema.json](../schemas/scene.schema.json)

| Field | Required | Description |
|---|---|---|
| `formatVersion` | yes | `1` |
| `id`, `name` | yes | |
| `dimension` | no | `"2D"` (default) or `"3D"` |
| `objects` | yes | array of game objects |

Game object:

| Field | Required | Default | Description |
|---|---|---|---|
| `id` | yes | | unique in scene |
| `name` | no | `"GameObject"` | |
| `active` | no | `true` | inactive objects and their children are skipped |
| `tag` | no | `""` | free-form group label |
| `parent` | no | `null` | parent object id; transforms are relative to the parent |
| `components` | yes | | must include exactly one `Transform`; see [COMPONENTS.md](COMPONENTS.md) |

The order of `objects` is the sibling order in the hierarchy, and it breaks ties in sprite draw order.

## `Assets/<file>.meta`
Schema: [../schemas/asset-meta.schema.json](../schemas/asset-meta.schema.json)

```json
{ "formatVersion": 1, "id": "tex-hero", "type": "Texture", "filter": "Point", "pixelsPerUnit": 16 }
```

| Extension | type |
|---|---|
| .png .jpg .jpeg .bmp .tga | `Texture` |
| .wav .ogg .mp3 .flac | `Audio` |
| .gltf .glb .obj | `Model` |
| .ttf .otf | `Font` |
| other | `Other` |

Materials (`Materials/*.material.json`), particle effects, animation clips and block scripts are documents: their id is inside the file
and they have no `.meta`. See [3D.md](3D.md) for the material format.

`filter`: `"Linear"` (smooth) or `"Point"` (crisp pixel art). Move or rename an asset together with its `.meta` and
every reference stays valid. The editor creates missing `.meta` files when it opens a project. The validator only
warns about them (it never writes).

## Versioning
`formatVersion` lets future engines migrate old files automatically (`FormatMigrations`). A file with a newer
version than the engine supports is rejected with `TS1007` and never misread. The editor doesn't open a project that has such a file, and
the project can't be run or built. `engineVersion` names the newest version that saved the project; if that is newer than the engine but the
format is the same, the project opens with the warning `TS1011`.

## Limits (untrusted-input safety)
Files over 64 MB and JSON nested more than 64 levels deep are rejected. Asset paths can't escape the project
folder.
