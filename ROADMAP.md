# Roadmap

A feature is complete only when it works inside a real game project and has automated tests.

## Phase 1: Foundation ✅ (v0.1.0)

| Item | Status | Verified by |
|---|---|---|
| Repository, solution, modular projects | ✅ | `dotnet build` |
| Desktop editor launches (dark theme, menus, toolbar, panels, workspace tabs) | ✅ | manual run |
| Create / save / reopen projects | ✅ | `ProjectTests`, editor run |
| Native project format (`.gameproj`, `*.scene.json`, `.meta`) with JSON schemas | ✅ | `SerializationTests`, `docs/schemas` |
| Scene hierarchy (tree, search, create, rename, duplicate, delete, re-parent, reorder) | ✅ | editor run |
| Create game objects (empty, sprite, camera) | ✅ | editor run |
| Inspector (all property kinds, add/remove components, color picker) | ✅ | editor run |
| Runtime window rendering a 2D scene (OpenGL, textures, batching) | ✅ | `tessera run --screenshot` |
| Run / pause / stop / restart from the editor (separate process) | ✅ | editor run |
| CLI: new, validate, inspect, run, build, import, components | ✅ | `CliTests` |
| Undo/redo, autosave, crash recovery, atomic saves, backups | ✅ | `ProjectTests.Recovery_*`, editor run |
| Format versioning and migration pipeline | ✅ | `SerializationTests` |
| Plugin component registration | ✅ | `ComponentRegistryTests` |
| Example project written by hand | ✅ | `examples/HelloTessera` |

Remaining Phase 1 polish (non-blocking): see [KNOWN_ISSUES.md](KNOWN_ISSUES.md).

## Phase 2: 2D game development ✅

| Item | Status | Verified by |
|---|---|---|
| Input: keyboard, mouse, gamepad, named actions/axes in `Settings/input.json` | ✅ | `InputTests`, scripted `tessera run --input` |
| 2D physics: `Rigidbody2D`, box and circle colliders, triggers, collision callbacks, raycasts, overlap queries | ✅ | `Physics2DTests`, `--debug-physics` screenshot |
| Sprite sheets (`slice` in `.meta`) and `SpriteAnimator` with `Animations/*.anim.json` clips | ✅ | `AnimationTests` |
| `Tilemap` with merged static colliders; `ParticleEmitter2D` with pooling | ✅ | `TilemapTests`, `ParticleTests` |
| `PlatformerController2D`, `TopDownController2D`, `CameraFollow2D`, `Parallax2D`, `MovingPlatform2D` | ✅ | `GameplayTests`, `Phase2IntegrationTests` |
| Runtime wiring: fixed-step loop, deterministic scripted runs, F2 collider overlay | ✅ | `examples/HelloTessera` run with `--input` + `--screenshot` |
| Validator hooks, schemas and AI docs for every new format and component | ✅ | `Phase2IntegrationTests`, schema test |
| Editor: new components editable in the inspector, tilemaps and particles visible in the scene view | ✅ | editor launch on the example |
| Editor: collider gizmos, tile painting, create-menu presets, texture slice settings, input-map editor, asset thumbnails | ✅ | editor run: tilemap selection, palette, paint stroke + single-step undo; the rest built and launched but not clicked through |
| Dedicated platformer example with tilemap, animation clips and parallax | ✅ | `examples/PlatformerDemo`: `tessera validate` clean, scripted `--input` run + screenshots, `ExampleProjectTests` |
| Independent code review of the Phase 2 subsystems | ✅ | 26 findings from 3 reviewers; all fixed or answered, with regression tests in `ReviewFixesTests` and `FreshProcessTests` |
| Capsule colliders, simulated rotation, texture atlases, play-mode live inspection | ⬜ | deferred |

## Phase 3: Block programming (Scratch-style only, no node graphs)
- Block definition model and IR (`VisualScripts/*.blocks.json`), see ARCHITECTURE.md.
- Categories: Events, Movement, Transform, Variables, Logic, Math, Physics, Combat, Animation, Audio, Input, 2D, 3D, UI, Scene.
- Block editor: palette with categories and search, snapping, nesting, C-blocks, reporters, booleans, custom blocks with params/returns/locals, comments, collapsible stacks, copy/paste, multi-select, zoom/pan, undo, error highlighting, virtualized canvas.
- `VisualScript` component; reusable script assets attachable to many objects.
- Compiled execution with coroutines; validator for block types and slots.
- Acceptance: the 14 checks in the spec (drag, snap, nest, variables, conditions, loops, functions, save/reopen, runtime execution, error display, generated code, C#↔blocks calls, AI-authored scripts).

## Phase 4: Code integration
- Code workspace (AvaloniaEdit), Roslyn compilation with diagnostics in Problems.
- C# script components, `[Block]` code-backed blocks, visual functions callable from C#.
- Generated C# view of block scripts. Untrusted-script consent flow.

## Phase 5: 3D
- 3D renderer (forward, PBR-lite), perspective/orthographic cameras, materials, textures.
- Directional/point/spot lights with shadows. glTF/GLB and OBJ import. 3D physics, character controller.
- Skeletal animation. 3D viewport with gizmos.

## Phase 6: Advanced editor
- Animation timeline, UI layout editor, particle editor, debugger (breakpoints in blocks/C#), asset dependency view.
- Dockable/rearrangeable panels, layout presets per workspace, editor plugins (custom panels), opt-in plugin assembly loading.

## Phase 7: AI compatibility
- Schemas for every format (blocks, animations, materials, UI, input). `tessera schema` to export them from the registry.
- More AI examples (platformer, top-down, shooter), AI-assisted debugging workflow (`tessera doctor`).

## Phase 8: Exporting
- Self-contained single-folder player (no .NET install needed), asset packing, build profiles, Linux/macOS targets.
