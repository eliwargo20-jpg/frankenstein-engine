# Validation codes

Codes are stable: a code never changes meaning, and new checks get new codes. Each issue also has `file`, `path`
(JSON location), `message` and `hint`.

| Code | Severity | Meaning | Typical fix |
|---|---|---|---|
| TS1001 | error | Invalid JSON (line/column in message) | Fix syntax |
| TS1002 | error | File unreadable or too large | Check permissions/size |
| TS1003 | error | Required field missing | Add the field |
| TS1004 | error | Wrong value type | Use the type named in the message |
| TS1005 | error | Unknown field (typo protection) | Use the suggested name, or prefix with `_` |
| TS1006 | error | Invalid id syntax | Use `^[A-Za-z0-9_.-]{1,64}$` |
| TS1007 | error | File written by a newer engine | Upgrade the engine |
| TS1008 | warning | `formatVersion` missing (assumed current) | Add `"formatVersion": 1` |
| TS1009 | error | Invalid enum/value | Use an allowed value |
| TS1010 | error | The same property name appears twice in one JSON object | Remove one of the duplicate entries |
| TS1011 | warning | Project last saved by a newer engine version, in a format this one can read | Update the engine |
| TS1101 | error | Project not found | Pass a folder containing one `.gameproj` |
| TS1102 | error | Several `.gameproj` files in one folder | Keep exactly one |
| TS1103 | error | `startupScene` missing or not a scene id | Use an id from the hint |
| TS1104 | error | Project has no scenes | Add `Scenes/<Name>.scene.json` |
| TS1201 | error | Duplicate scene id | Make scene ids unique |
| TS1202 | error | Duplicate object id in scene | Make object ids unique |
| TS1203 | error | Duplicate component id in scene | Make ids unique or omit them |
| TS1204 | error | Unknown component type | Use a type from `tessera components` |
| TS1205 | error | Object has no Transform | Add a Transform component |
| TS1206 | error | Component that allows one instance appears twice | Remove the duplicate |
| TS1207 | error | `parent` refers to a missing object | Use an existing id or `null` |
| TS1208 | error | Parent cycle | Set one `parent` to `null` |
| TS1209 | error | Object reference points outside the scene | Use an id from this scene |
| TS1210 | error | Number outside allowed range | Use a value in range |
| TS1211 | warning | `.json` in Scenes/ not named `*.scene.json` (ignored) | Rename it |
| TS1301 | error | Reference to a missing asset id | Import the asset or use an existing id |
| TS1302 | error/warning | Asset type doesn't match (reference or extension) | Reference the right kind of asset |
| TS1303 | error | `.meta` without its asset file (missing asset) | Restore the file or delete the `.meta` |
| TS1304 | warning | Asset file without `.meta` (cannot be referenced) | `tessera import` or create the `.meta` |
| TS1305 | error | Duplicate asset id | Give one asset a new id |
| TS1306 | warning | Asset file type is not supported | Use a supported format or remove the file |
| TS1401 | warning | Standard folder missing | Create the folder |
| TS1402 | error | (reserved) Path escapes the project folder. Today such paths are rejected with an error message by `import`. | Use a relative path inside the project |

## Phase 2 codes

Each subsystem doc has the details. Every issue still carries `file`, `path` and `hint`.

### Input (`Settings/input.json`, `--input` scripts): [INPUT.md](INPUT.md)
| Code | Severity | Meaning |
|---|---|---|
| TS1501 | error | Unknown key name (the hint suggests the closest) |
| TS1502 | error | Unknown mouse button (Left, Right, Middle) |
| TS1503 | error | Unknown gamepad button |
| TS1504 | error | Unknown gamepad axis |
| TS1505 | error | Invalid action or axis name |
| TS1506 | error | Two actions/axes differ only in letter case |
| TS1507 | warning | The same binding appears twice in one list |
| TS1508 | warning | An axis uses the same key as negative and positive |
| TS1509 | error | `deadZone` is not in 0..0.95 |
| TS1510 | warning | An action or axis has no bindings |
| TS1511 | error | Too many actions/axes or bindings |
| TS1512 | error | `Settings/input.json` is too large or unreadable (defaults used) |
| TS1513 | error | Invalid `--input` simulation script |

### 2D physics: [PHYSICS2D.md](PHYSICS2D.md)
| Code | Severity | Meaning |
|---|---|---|
| TS1551 | warning | Rigidbody2D without a collider |
| TS1552 | error | Box collider size is zero, negative or not finite |
| TS1553 | warning | Collider on an object with zero scale |
| TS1554 | warning | Moving rigidbody nested under another moving rigidbody |
| TS1555 | info | Collider without its own body under a moving body (becomes part of it) |
| TS1556 | — | No longer reported (colliders turn with their objects since 2026-12-21) |
| TS1557 | warning | Extremely large or far-away collider |
| TS1558 | error | Non-finite physics value |
| TS1559 | info | `continuous` on a non-dynamic body has no effect |
| TS1560 | warning | Dynamic body starts inside static geometry |
| TS1561 | warning | Joint on an object without a Dynamic or Kinematic Rigidbody2D |
| TS1562 | warning | Joint connected to an object that isn't in the scene |
| TS1563 | error | Joint connected to its own object |
| TS1564 | info | Hinge on a Dynamic body with `canRotate` off (it can't swing) |
| TS1565 | error | CapsuleCollider2D `size` not positive |
| TS1566 | error | PolygonCollider2D outline can't be used (fewer than 3 corners, no area, crosses itself, over 256 corners) |
| TS1567 | info | `oneWay` on a trigger (it has no effect) |

### Animation clips (`Animations/*.anim.json`): [ANIMATION.md](ANIMATION.md)
| Code | Severity | Meaning |
|---|---|---|
| TS1601 | error | `fps` not in (0, 240] |
| TS1602 | error | `frames` missing or empty |
| TS1603 | error | A frame index is not a whole number >= 0 |
| TS1604 | error | `durations` length differs from `frames` |
| TS1605 | error | A duration is not in (0, 60] seconds |
| TS1606 | error | Duplicate clip id |
| TS1607 | error | Clip texture id does not exist |
| TS1608 | error | Clip texture is not a Texture |
| TS1609 | error | Clip texture has no `slice` in its .meta |
| TS1610 | error | Frame index beyond the texture's frame count |
| TS1611 | warning | Texture size unreadable; frames not checked |
| TS1612 | warning | `.json` in Animations/ not named `*.anim.json` (ignored) |
| TS1613 | error | Clip file too large or unreadable |
| TS1614 | error | Too many frames in one clip |
| TS1615 | warning | Too many clip files (rest ignored) |
| TS1616 | warning | SpriteAnimator without a SpriteRenderer |
| TS1617 | error | Clip `formatVersion` newer than supported or malformed |
| TS1618 | error | Animation event without a usable name, or on a frame the clip does not have |

### Tilemaps and particles: [TILEMAPS_AND_PARTICLES.md](TILEMAPS_AND_PARTICLES.md)
| Code | Severity | Meaning |
|---|---|---|
| TS1651 | error | `columns` smaller than 1 |
| TS1652 | warning | `tiles` length not a multiple of `columns` |
| TS1653 | error | Tile value smaller than -1 |
| TS1654 | error | `cellSize` not positive and finite |
| TS1655 | error | Map larger than the allowed maximum |
| TS1656 | error | Tileset has no `slice` in its .meta |
| TS1657 | warning | `solidTiles` contains a negative value |
| TS1658 | warning | Solid tilemap is rotated (colliders ignore rotation) |
| TS1659 | error | Tile index beyond the tileset's frame count |
| TS1660 | warning | Texture size unreadable; tile indices not checked |
| TS1671 | warning | Particle min/max pair inverted |
| TS1672 | warning | Emitter can never emit |
| TS1673 | warning | `burst` larger than `maxParticles` |
| TS1674 | warning | Particle `frame` set but texture not sliced |
| TS1675 | error | Particle `frame` beyond the texture's frame count |
| TS1676 | warning | Steady-state particle count exceeds `maxParticles` |

### Particle effects: [PARTICLE_EFFECTS.md](PARTICLE_EFFECTS.md)
| Code | Severity | Meaning |
|---|---|---|
| TS1680 | error | Effect file cannot be read |
| TS1681 | error | Two effects have the same id |
| TS1682 | error | A setting has a value it cannot have |
| TS1683 | warning | Unknown module or setting; it is kept |
| TS1684 | error | An effect uses an asset that does not exist or has the wrong type (warning: an empty entry under `subEffects`) |
| TS1685 | warning | Effects start each other in a circle or too deep |
| TS1686 | warning | The effect never makes a particle |
| TS1687 | warning | `ParticleSystem2D` without an effect |
| TS1688 | warning | A link names a control or calculation that does not exist, does not fit or goes in a circle; the setting keeps its own value |
| TS1689 | warning | A layer or object sets a control its effect does not have |

### Gameplay components: [GAMEPLAY_COMPONENTS.md](GAMEPLAY_COMPONENTS.md)
| Code | Meaning |
|---|---|
| TS1701 | PlatformerController2D without a Rigidbody2D |
| TS1702 | PlatformerController2D without a collider |
| TS1703 | PlatformerController2D body is not Dynamic |
| TS1704 | TopDownController2D body has gravity |
| TS1705 | CameraFollow2D has no target |
| TS1706 | CameraFollow2D is not on a Camera object |
| TS1707 | CameraFollow2D bounds are invalid |
| TS1708 | CameraFollow2D target is itself or its child |
| TS1709 | Parallax2D camera missing or invalid |
| TS1710 | Parallax2D layer is a child of its camera |
| TS1711 | MovingPlatform2D body is not Kinematic |
| TS1712 | MovingPlatform2D never moves |
| TS1713 | Several movement components on one object |
| TS1714 | Animation clips set but no animation player on the object |
| TS1715 | `PathWalker` on an object that gravity pulls down in 2D: it only walks left and right |
| TS1716 | `PathWalker` on an object with a Static Rigidbody2D: it never moves |
| TS1717 | `ModelCollider3D` on an object without a MeshRenderer: it is a cube of size 1 |
| TS1718 | `ModelCollider3D` on something that falls, or as a trigger: only the box around the model counts |
| TS1719 | `FirstPersonCamera` on an object without a Camera |
| TS1720 | `FirstPersonCamera` and `CameraFollow3D` on one object |

### Block scripts (`VisualScripts/*.blocks.json`): [VISUAL_SCRIPTING.md](VISUAL_SCRIPTING.md)
| Code | Meaning |
|---|---|
| TS1801 | Unknown block id (hint suggests the closest) |
| TS1802 | Block in the wrong kind of slot (value as a step, step in an input, hat inside a stack) |
| TS1803 | Input type mismatch (error for true/false slots, warning for number slots) |
| TS1804 | Unknown input name |
| TS1805 | Unknown variable |
| TS1806 | Unknown custom block |
| TS1807 | Unknown parameter |
| TS1808 | Duplicate variable, custom block, parameter or script id |
| TS1809 | `return` or a parameter used outside a custom block |
| TS1810 | Waiting inside an instant (or value-returning) custom block |
| TS1811 | Script without an event hat |
| TS1812 | Unknown branch of a C-block |
| TS1813 | Invalid dropdown value (e.g. key name) |
| TS1814 | File exceeds limits (blocks, nesting, scripts, text) |
| TS1815 | `.json` in VisualScripts/ not named `*.blocks.json` (warning) |
| TS1816 | Unreachable blocks after stop/return/delete (warning) |
| TS1817 | Event input is a block instead of a plain value |
| TS1818 | Invalid name |
| TS1819 | Two script files use the same id |
| TS1820 | Script file too large or unreadable |
| TS1821 | Custom block used as a value but returns nothing |
| TS1822 | Block code can't be read ([CODE_MODE.md](CODE_MODE.md)); line and column are given |
| TS1823 | Block code uses something from another language, or something only blocks' files can hold |
| TS1824 | A start value of an object names no variable of its script, or has the wrong kind (warning; the script's value is used) |
| TS1825 | A block names a scene the project doesn't have (warning; the block does nothing) |
| TS1826 | A place in a script holds no readable block. It is kept in the file; repair or delete it. `tessera validate` reports the cause instead (TS1003 to TS1005) |
| TS1827 | A block names no sound, one the project doesn't have, or one the game can't play (warning; nothing is played) |

## 3D models and materials (TS20xx)

| Code | Meaning / fix |
|---|---|
| TS2001 | Model file unreadable or invalid (not glTF 2.0/OBJ, broken buffers, bad indices) |
| TS2002 | Model feature not imported (shape keys, sparse accessors, more than four bones per point, non-triangle primitives, a damaged animation or picture): warning |
| TS2003 | Model too large (256 MB file, 4 million vertices) |
| TS2004 | Invalid material file (bad color, `metallic`/`roughness` outside 0..1, bad `tiling`) |
| TS2005 | Material `texture` does not exist or is not a texture |
| TS2006 | Two material files use the same id |
| TS2007 | A `ModelAnimator` has no 3D model on its object, or one without animations (warning; nothing moves) |
| TS2008 | A `ModelAnimator` starts with an animation its model doesn't have (warning; the fix lists the names) |
| TS2009 | An `AttachToModel` has no parent with an animated 3D model, or names a body part it doesn't have (warning; the object stays at its parent's middle) |
| TS2010 | `hiddenParts` of a `MeshRenderer` names a part its model doesn't have (warning; the fix lists the parts) |

## Text (TS21xx)

| Code | Meaning / fix |
|---|---|
| TS2101 | A `TextRenderer` text has characters that neither its font nor the built-in one has; they show as empty boxes (warning) |

## Prefabs (TS22xx): [PREFABS.md](PREFABS.md)

| Code | Meaning / fix |
|---|---|
| TS2201 | The prefab file can't be read (bad JSON, no id, newer format) |
| TS2202 | Two prefabs (or a prefab and another asset) use the same id |
| TS2203 | A scene object is a copy of a prefab that doesn't exist; it keeps its data (warning). Unlink it or restore the prefab |
| TS2204 | A prefab needs exactly one top object and at least one object |

## Screen elements (TS23xx): [UI.md](UI.md)

| Code | Meaning / fix |
|---|---|
| TS2301 | An object has more than one screen element; only the first is used (warning). Put the other on an object inside it |
| TS2302 | A screen element is turned or scaled with its Transform, which it ignores (warning). Change `size` |
| TS2303 | A screen element has no width or height (warning) |
| TS2304 | The highest value of a bar or slider isn't above its lowest (warning). Raise `max` |
| TS2305 | A panel with `menu` on has no button or other usable element in it (warning) |
| TS2306 | The `backButton` of a menu is not the name of an element in it (warning) |

## Drawings (TS24xx): [DRAWINGS.md](DRAWINGS.md)

| Code | Meaning / fix |
|---|---|
| TS2401 | A drawing can't be read, or is larger than 512 MB. Get an older one from `.tessera/backups` |
| TS2402 | A part of a drawing is wrong or unknown. The editor doesn't open the file, so nothing in it gets lost |
| TS2403 | The picture made from a drawing is missing. Open the project in the editor and save |

## C# scripts (TS19xx)

The location of compiler messages is `line N, column M` (in `tessera compile --json`: `line`, `column`).

| Code | Meaning / fix |
|---|---|
| TS1901 | C# compiler error. The message starts with the C# code (`CS0103: ...`) |
| TS1902 | C# compiler warning |
| TS1903 | The project has C# scripts but is not trusted, so they do not run. Use `tessera trust <project>` or `--trust-scripts` |
| TS1904 | Compiled scripts could not be loaded, or a script file could not be read |
| TS1905 | A `[Block]` method has an unsupported signature (not public static, unsupported parameter or return type, label/parameter mismatch) |
| TS1906 | A script component cannot be registered (missing `[ComponentInfo]`, name already used, unsupported `[Property]` type) |
| TS1907 | A scene uses a component from C# scripts that are not loaded. It is kept unchanged (warning) |
| TS1908 | Too many or too large script files (2000 files, 1 MB each) |
