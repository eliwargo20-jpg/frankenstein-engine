# Roadmap

A feature is complete only when it works inside a real game project and has automated tests. The phases are those of the
Frankenstein Engine specification; [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) says how far each one is.

| Phase | Remaining work, in order |
|---|---|
| 0 Architecture and planning | Done |
| 1 Application shell | Dockable and detachable panels |
| 2 Block editor, 3 Program runtime | Variable tools and the remaining Scratch blocks (think, ask and answer, touching color, graphic effects) are done (2026-12-21); sound effects such as pitch are left |
| 5 Code mode | Removed from the editor on 2026-12-20: games are made with blocks only. The text form stays in the engine for the command line |
| 4 Scene editor | Locking, editor-only visibility, a group command |
| 6 2D engine | Materials and a profiler (effect controls and the Connect view are done, 2026-12-21; Box2D with turning bodies, joints, capsules, polygons and one-way platforms is in since 2026-12-21) |
| 7 Content tools | Rest of the Draw page (masks, rulers and guides, palettes, animated GIF export), audio tools, animation state machines, tweens and blending, asset folders, prefabs inside prefabs (the Draw page, asset browser, prefabs, the sprite animation editor, the UI Designer and menus with keyboard and gamepad are done) |
| 8 Debugging | Breakpoints in blocks (done), C# debugging, profiler, more automated editor UI tests |
| 9 Export | Windows without a .NET install, then Linux and macOS. Android and iOS only after a trial on a device |
| 10 Polish and expansion | More tutorials (the first game is done, 2026-12-21), extension API, accessibility review, skeletal animation |

**Block-only engine plan.** [docs/AUDIT_2026-12-20_BLOCK_ONLY.md](docs/AUDIT_2026-12-20_BLOCK_ONLY.md) has the audit and the
phased plan for a strictly block-based 2D and 3D engine. Milestone 1 (no text code in the editor; vectors, dictionaries and
"for each"; a game made only of blocks) is done. The block debugger (breakpoints, stepping, variable view,
highlighting) is done. 2D physics runs on Box2D.NET (done 2026-12-20). Turning bodies, joints, capsule and polygon colliders and one-way platforms are done (2026-12-21). Crimson
Circle is rebuilt with blocks (2026-12-21, `examples/CrimsonCircleBlocks`), so the block language can carry a whole game. Structures, enums and a
color type from the plan were not needed for it and are not built. Menus work with keyboard and gamepad (2026-12-21). Games can have several scenes (2026-12-22). Next: audio tools.

# History: the original Tessera phases

Finished before the specification was adopted. Their numbers differ from the table above.

A feature is complete only when it works inside a real game project and has automated tests.

### Original phase 1: Foundation ✅ (v0.1.0)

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

### Original phase 2: 2D game development ✅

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
| Simulated rotation and capsule colliders (done 2026-12-21); texture atlases, play-mode live inspection | ⬜ | deferred |

### Original phase 3: Block programming (Scratch-style only, no node graphs): engine and editor done; editor drag/drop not yet clicked through

| Item | Status | Verified by |
|---|---|---|
| Block definition model, 90+ built-in blocks, category colors, code templates | ✅ | `VisualScriptingIntegrationTests`, `tessera blocks` |
| Block-script documents (`VisualScripts/*.blocks.json`), schema, deterministic save | ✅ | `VisualScriptingValidationTests`, `docs/schemas/blocks.schema.json` |
| Compiler + validation (unknown blocks, shapes, types, variables, functions, waits in instant blocks), TS18xx codes | ✅ | `VisualScriptingValidationTests`, `tessera validate` |
| Compiled coroutine runtime: variables (object/scene/global), conditions, loops, waits, custom blocks with params/returns/locals, recursion and runaway guards | ✅ | `VisualScriptingExecutionTests` |
| Events: game start, key, action, collision, touch, messages, copies | ✅ | `VisualScriptingExecutionTests`; `examples/HelloTessera` coin pickup + enemy patrol in a real window |
| `VisualScript` component; one script on many objects | ✅ | tests, example |
| Generated C# view (`tessera code`) | ✅ | `CodeView_ShowsReadableCSharp` |
| Block editor workspace: palette with categories and search, canvas rendering (hats, stacks, C-blocks, reporters, booleans, define headers), off-screen stacks skipped, live error highlighting + problems list | ✅ | `FrankensteinEngine --render-blocks` snapshots of the example scripts and a broken script |
| Block editing: drag from palette, drag stacks/blocks, snap under blocks and into C-block slots and input slots, inline value editing, dropdown/variable pickers, delete/duplicate, comments, collapse, zoom/pan, per-script undo/redo, make variable / make block, attach to object, save | 🟡 | builds; not yet clicked through by hand (see KNOWN_ISSUES) |
| Code workspace shows the generated C# of the open block script (read-only) | ✅ | editor |
| Block scripts edited as blocks or as code ([CODE_MODE.md](docs/ai/CODE_MODE.md)) | ✅ | `BlockCodeTests`, `BlockCodeUiTests` |
| C# ↔ blocks calls (code-backed blocks, visual functions callable from C#) | ⬜ | Phase 4 (needs C# scripting) |
| Audio, 3D, UI and combat block categories | ⬜ | with those engine systems |

### Original phase 4: C# scripting: done; Code workspace checked through snapshots, not clicked through

| Item | Status | Verified by |
|---|---|---|
| Roslyn compilation of `Scripts/**/*.cs` with automatic usings; errors as TS1901/TS1902 with file, line and column; `tessera compile`, `tessera validate` | ✅ | `CSharpScriptingTests`, CLI run on `examples/ScriptedTessera` |
| Trust model: scripts compile anywhere but run only in trusted projects (`tessera trust`, `--trust-scripts`, editor prompt); editor-created projects trusted | ✅ | `UntrustedProject_DoesNotRun…`, `Launcher_RequiresTrust…`, CLI |
| Script components: registered from the compiled assembly, saved/loaded like built-ins, inspector support; unloaded scripts keep their data (TS1907 placeholders) | ✅ | tests; `examples/ScriptedTessera` coins bob in a real window |
| `[Block]` C# methods as blocks ("C# Blocks" category, generated C# calls them); missing C# blocks are warnings | ✅ | `BlockMethods_BecomeBlocks…`; real window log "Coin 1 of 3 (message from C#)" |
| C# calls block scripts: `VisualScript.Call`, `GetVariable`/`SetVariable`, `Broadcast` | ✅ | `CSharp_CanCallCustomBlocks…` |
| Builds precompile scripts into `game/GameScripts.dll`; the built game loads it | ✅ | `Build_PrecompilesScripts` |
| Editor Code workspace: file list, C# highlighting, live diagnostics with squiggles, jump to error, templates, Save & Apply hot reload, trust banner, generated C# of blocks | 🟡 | `FrankensteinEngine --render-code` snapshots; typing, Save & Apply and the open-project prompt not clicked through by hand |
| Debugger for C# (breakpoints), code completion | ⬜ | Phase 7 |

### Original phase 5: 3D: done except skeletal animation; editor 3D view checked through snapshots

| Item | Status | Verified by |
|---|---|---|
| OpenGL forward renderer: PBR-lite (GGX + Schlick), base color textures with tiling, emissive, unlit, sRGB lighting, up to 8 lights | ✅ | `examples/Hello3D` screenshots in a real window |
| Directional/point/spot/ambient lights; directional shadow map with PCF | ✅ | real window screenshots (shadows under every object) |
| Perspective and orthographic cameras; `CameraFollow3D` | ✅ | real window, scripted input |
| Built-in primitives (cube, sphere, plane, cylinder, capsule, cone) | ✅ | `MeshAndImportTests` (closed, outward-facing) |
| Materials (`Materials/*.material.json`), indexed as assets, validated (TS2004-TS2006) | ✅ | `Materials_Validate_AndAreIndexedAsAssets` |
| glTF 2.0 (.gltf with data URI / .bin, .glb) and OBJ (+MTL) import, node transforms, untrusted-file limits | ✅ | `Gltf_…`, `Obj_…`; Hello3D models |
| 3D physics: boxes and spheres, stacking, friction, bounce, triggers, raycasts, overlap queries, 3D callbacks | ✅ | `Physics3DTests`, Hello3D crate stack |
| `CharacterController3D` (camera-relative walking, turning, jumping) | ✅ | `CharacterController_WalksForward_AndJumps`, real window |
| Editor 3D view: orbit/pan/zoom, depth-tested grid, light and camera markers, click selection, axis move gizmo with undo | 🟡 | `FrankensteinEngine --render-scene` snapshots; orbit and gizmo dragging not clicked through by hand |
| CPU renderer shared by editor and tests | ✅ | `SoftwareRenderer_DrawsLitCube…` |
| Skeletal animation, glTF animations, embedded glTF textures | ⬜ | later (reported as TS2002 when a model has them) |
| Rotation in physics (rotating bodies, oriented boxes) ✅ 2026-12-21; joints ✅ 2026-12-21; 2D capsule and polygon colliders ✅ 2026-12-21; 3D capsule/mesh colliders | ⬜ | later |
| Rotate and scale gizmos | ✅ | `SelectionTests` (2D and 3D, simulated mouse) |
| 3D block categories | ⬜ | Phase 6 |
