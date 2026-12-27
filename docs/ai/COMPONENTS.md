# Components (v0.1.0)

The live, authoritative list (including plugin components) comes from `tessera components --json`.
In scene files a component is `{ "type": "<Name>", "id": "<optional unique id>", ...properties }`. Omitted
properties take the defaults below.

## Transform (Core, required: exactly one per object)
Position, rotation (Euler degrees) and scale relative to the parent object. 2D uses x/y position and z rotation.

| Property | Type | Default | Notes |
|---|---|---|---|
| `position` | `[x, y, z]` | `[0, 0, 0]` | World units; +x right, +y up |
| `rotation` | `[x, y, z]` | `[0, 0, 0]` | Degrees; 2D rotation is z (counter-clockwise) |
| `scale` | `[x, y, z]` | `[1, 1, 1]` | |

## SpriteRenderer (2D)
Draws a sprite, or a solid rectangle when `sprite` is null.

| Property | Type | Default | Notes |
|---|---|---|---|
| `sprite` | Texture asset id or `null` | `null` | Id from the image's `.meta` |
| `color` | `"#RRGGBB[AA]"` | `"#FFFFFF"` | Multiplied with the texture |
| `size` | `[w, h]` | `[1, 1]` | World units before scale |
| `pivot` | `[x, y]` | `[0.5, 0.5]` | (0,0) bottom-left, (1,1) top-right |
| `layer` | integer | `0` | Higher draws on top |
| `order` | integer | `0` | Order within layer |
| `flipX` / `flipY` | boolean | `false` | Mirror |
| `visible` | boolean | `true` | |

Draw order: `layer`, then `order`, then position in the scene's `objects` list.

## TextRenderer (2D)
Draws text in the world, or fixed to the screen. Works in 2D and 3D scenes.

| Property | Type | Default | Notes |
|---|---|---|---|
| `text` | text | `"Text"` | `\n` starts a new line. `{name}` shows a block variable: first one of this object's scripts, then a scene or game variable. Unknown names stay visible as written |
| `size` | number > 0 | `0.5` | Letter size. In the world: world units. On the screen: the screen is always 10 units high |
| `font` | asset id (Font) or `null` | `null` | A `.ttf` or `.otf` file in `Assets/`; `null` = the built-in font. The texts of `UiLabel`, `UiButton`, `UiBar`, `UiTextBox`, `UiDialogue` and `UiGrid` have it too |
| `color` | `"#RRGGBB[AA]"` | `"#FFFFFF"` | |
| `anchor` | `World`, `TopLeft`, `Top`, `TopRight`, `Left`, `Center`, `Right`, `BottomLeft`, `Bottom`, `BottomRight` | `World` | Anything but `World` fixes the text to the screen; the Transform position is then the offset from there (`y` up) |
| `align` | `Auto`, `Left`, `Center`, `Right` | `Auto` | `Auto` = centered in the world, towards the corner on the screen |
| `maxWidth` | number ≥ 0 | `0` | Longer lines wrap; `0` = never |
| `backgroundColor` | `"#RRGGBB[AA]"` | `"#00000000"` | Rounded box behind the text; transparent = none |
| `layer` / `order` | integer | `0` | As for `SpriteRenderer`. Text fixed to the screen is always above the world |
| `visible` | boolean | `true` | |

A score in the top-left corner: `"anchor": "TopLeft"`, position `[0.3, -0.2, 0]`, text `"Score: {score}"`.
The built-in font covers Latin, Greek and Cyrillic letters and common symbols. A letter that the chosen font doesn't have comes from the built-in one.
Characters that neither has show as empty boxes (warning TS2101).

## Screen elements (UI)
`UiPanel`, `UiLabel`, `UiImage`, `UiButton`, `UiBar`, `UiSlider`, `UiTextBox`, `UiGrid` and `UiDialogue`: see [UI.md](UI.md).

## Camera (Rendering)
The game renders through the first active camera with `primary: true` (else the first active camera).

| Property | Type | Default | Notes |
|---|---|---|---|
| `projection` | `"Orthographic"` \| `"Perspective"` | `"Orthographic"` | Perspective rendering arrives in Phase 5 |
| `orthographicSize` | number ≥ 0.01 | `5` | Half the visible height in world units |
| `fieldOfView` | number 1–179 | `60` | Perspective only |
| `nearClip` / `farClip` | number | `0.1` / `1000` | |
| `backgroundColor` | color | `"#1E2430"` | Screen clear color |
| `primary` | boolean | `true` | |

## VisualScript (Scripting)
Runs a block script on this object. An object may have several.

| Property | Type | Default | Notes |
|---|---|---|---|
| `script` | block script id or `null` | `null` | The `id` inside a `VisualScripts/*.blocks.json` file; see [VISUAL_SCRIPTING.md](VISUAL_SCRIPTING.md) |
| `startValues` | object | `{}` | Own start values for the script's object variables, by name: `{ "health": 50, "drops": ["coin"] }` |

## 3D components
`MeshRenderer`, `Light`, `Rigidbody3D`, `BoxCollider3D`, `SphereCollider3D`, `CapsuleCollider3D`, `ModelCollider3D`, `CharacterController3D`, `CameraFollow3D` and `FirstPersonCamera` are
described in [3D.md](3D.md). `tessera components --json` lists every property with its type and default.

## AudioSource (Audio)
Plays a sound. `sound.*` blocks control it.

| Property | Type | Default | Notes |
|---|---|---|---|
| `clip` | asset id (Audio) or `null` | `null` | `.wav` or `.ogg` |
| `volume` | number 0-1 | `1` | |
| `pitch` | number | `1` | 2 = an octave higher |
| `loop` / `playOnStart` / `spatial` | boolean | `false` | `spatial` fades with distance from the listener |
| `maxDistance` | number | `30` | Distance at which a spatial sound becomes silent |
| `channel` | `Effects` or `Music` | `Effects` | Which volume of `sound.setGroupVolume` it follows |

## AudioListener (Audio)
Spatial sounds are heard from this object (default: the main camera). `masterVolume` (number 0-1, default `1`) sets the overall volume.

## Planned components
An animator for 3D skeletal animation. Using an unknown type gives error `TS1204`.
