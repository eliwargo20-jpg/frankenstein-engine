# Audit: Frankenstein Engine against the "strictly block-based 2D/3D engine" specification

Date 2026-12-20 · commit `57928d0` · 1,050 automated tests passing (engine 903, editor 70, Crimson Circle 77).

## Decisions taken before the audit (by the project owner)

| Question | Decision |
|---|---|
| C# workspace and the block "code mode" | Removed from the editor. The C# engine stays for internal use and extensions, so projects with C# scripts still load and run. Crimson Circle is to be rebuilt with blocks. |
| Theme | Keep the current black-and-white editor (blocks in color). The navy/teal palette in the specification is not used. |
| Technology | Keep C# / .NET 8, Avalonia and OpenGL. Replace single parts only where a review shows a clear gain (see "Stack review"). |

## 1. Current architecture

Assemblies with one-way dependencies (see [ARCHITECTURE.md](../ARCHITECTURE.md)):

| Assembly | Role | Depends on |
|---|---|---|
| `Tessera.Engine` | Core types, game objects and components, scenes, serialization, assets, prefabs, projects, validation, block scripts (compiler + runtime), 2D and 3D physics, animation, particles, tilemaps, audio contracts, CPU 3D rasterizer | .NET only |
| `Tessera.Rendering` | OpenGL 2D batch renderer, 3D forward renderer with one shadow map | Engine, Silk.NET |
| `Tessera.Scripting` | C# scripts (Roslyn), trust list | Engine, Roslyn |
| `Tessera.Runtime` | Game window, game loop, scene runner, builds, OpenAL audio | Engine, Rendering, Silk.NET |
| `Tessera.Cli` | `tessera` command line (new, validate, run, build, pack, blocks, code …) | Engine, Runtime |
| `Tessera.Editor` | Avalonia editor; runs games in a separate process | Engine, Runtime, Avalonia |

Separation already matches the specification: the runtime never references the editor, exported games run without it,
and the editor runs games as a child process.

## 2. Existing engine systems (working, tested)

| Area | What exists |
|---|---|
| Projects | Versioned JSON format with migrations, atomic saves with backups, autosave and crash recovery, portable `.frankpack` packages, 7 templates |
| Scenes | Object hierarchy, components, prefabs with overrides, 2D or 3D per scene |
| Blocks | 147 built-in blocks in 18 categories; typed IR (`*.blocks.json`) compiled once to a delegate tree; cooperative scheduler; variables, lists, custom blocks with parameters and return values, broadcasts, clones, recursion limit |
| 2D | Batched sprite rendering, sprite sheets, animation clips, tilemaps, cameras, text, particles (CPU) with a layered effect editor, physics with layers/masks/raycasts/triggers |
| 3D | Meshes (glTF/GLB/OBJ), PBR-lite materials, up to 8 lights with one shadow map, simple physics, character controller, camera follow |
| Audio | WAV/OGG through OpenAL, audio sources and listener |
| Editor | Hierarchy, Inspector, 2D/3D views with move/rotate/scale handles, multi-selection, block editor, effect editor, asset browser, console, problems, play/pause/stop, beginner/advanced modes, command palette |
| Export | Windows builds (self-contained), tested by running them |

## 3. Mock or incomplete features found

No buttons without actions or mock data were found in the editor (each nav entry opens a working tool; tools that do not
exist are not listed). Incomplete areas:

| Area | State |
|---|---|
| 2D physics | Bodies do not rotate; no joints, shape casts, capsules or continuous collision |
| 3D physics | Box/sphere push-out solver only: no rotation, joints, shape casts or mesh colliders |
| Block language | Types are number, text, boolean, object, list. No dictionaries, vectors, colors, enums or structures; no "for each"; events cannot carry values; no signals between objects with parameters |
| Debugging | Console and problems list only. No breakpoints, stepping, watches or block highlighting |
| Animation | Sprite frame clips only (since 2026-12-21 with an editor, timeline and events). No tweens of any property, state machines, skeletal animation or IK |
| Rendering | No 2D lights, normal maps, post-processing, skybox, fog, LOD, instancing, occlusion culling or GPU profiling |
| Missing tools | UI designer, visual shader editor, VFX node graph, terrain, navigation/pathfinding, networking |
| Editor layout | Panels resize and hide; they cannot be docked, undocked or saved as custom layouts |
| Platforms | Only Windows has been run |

## 4. What must be kept

Everything in section 2. In particular the block IR, compiler and scheduler are the right foundation for a block-only
engine: the specification's "typed IR as source of truth, compiled once, not interpreted per frame" is how it already
works. Projects keep their format; every change below comes with a migration where the format changes.

## 5. The most serious changes for a strictly block-based engine

1. **Remove text code from the editor** (C# workspace, block code mode). Keep C# as the internal/extension layer.
2. **Make the block language complete enough to replace C#**: vectors, colors, dictionaries, "for each", object
   references as values, events and messages that carry values, timers, structures and enums. Crimson Circle (about
   3,900 lines of C#) is the yardstick: when it can be rebuilt with blocks, the language is complete enough.
3. **A block debugger**: breakpoints on blocks, step, watches, highlighting of the running block, errors that name the
   block, script and object.
4. **Real physics with rotation and joints** in 2D and 3D (see the stack review).
5. **Animation beyond sprite frames**: property tweens and timelines first, then state machines, then skeletal.
6. **Every engine system exposed as blocks**, with beginner and advanced versions of the same operations.

## 6. Stack review

The suggested stack (Tauri, React, Rust, wgpu, Rapier) is compared with the current one.

| Concern | Current | Suggested | Verdict |
|---|---|---|---|
| Editor UI | Avalonia 11 (C#), 70 UI tests running headless | Tauri 2 + React | Keep Avalonia: one language across editor and engine, no IPC boundary between them, already tested headless |
| Engine language | C# / .NET 8 | Rust | Keep C#: 1,050 tests and every system would have to be rewritten; .NET 8 has good performance, and the block compiler builds delegate trees |
| Graphics | OpenGL 3.3 through Silk.NET | wgpu | Keep OpenGL for now behind the existing renderer interfaces. Vulkan/Direct3D/Metal through Silk.NET stay possible later without leaving .NET. macOS deprecates OpenGL: revisit before a macOS release |
| 2D physics | Own solver, no rotation | Rapier2D | Replace. Candidates checked on nuget.org 2026-12-20: **Box2D.NET** 3.1.654 (C# port of Box2D v3, MIT, ikpil) and **Aether.Physics2D** 2.2.0 (MS-PL). Box2D.NET is the first choice: Box2D v3 design, permissive license |
| 3D physics | Own push-out solver | — | Replace with **BepuPhysics** 2.4.0 (pure C#, Apache-2.0, used by Stride) |
| Navigation | None | — | **DotRecast** 2026.3.1 (C# port of Recast/Detour, zlib) for 3D navigation meshes; grid A* in C# for 2D |
| Audio | OpenAL Soft (LGPL, separate DLL) | Kira | Keep; buses, pitch and fades can be built on OpenAL |
| Project format | Versioned JSON with migrations | Versioned JSON | Keep |

Licenses above are as published by the projects; each one is confirmed from the package files before it is added, and
recorded in [DEPENDENCIES.md](DEPENDENCIES.md). Nothing new was added in this milestone.

The dependency and license report for what is used today is [docs/DEPENDENCIES.md](DEPENDENCIES.md) (reviewed 2026-12-18,
still current: no packages changed since).

## 7. Phased plan

The specification's phases, mapped onto what exists. Each phase ends with working features, tests and updated docs.

| Phase | Work | State |
|---|---|---|
| 0 Audit | This document; dependency report; plan; milestone 1 | Done |
| 1 Engine foundation | Runtime/editor separation, projects, scenes, hierarchy, components, resources, serialization, 2D renderer, 3D renderer | Exists; remove text code from the editor (milestone 1) |
| 2 Visual programming core | Typed values (vector, color, dictionary), for each, events with values, timers; block debugger (breakpoints, step, watches, highlighting); a game made entirely with blocks | Milestone 1 starts it |
| 3 Complete 2D | Box2D.NET physics with rotation and joints, 2D lights and normal maps, tweens and timeline, grid pathfinding, UI blocks | |
| 4 Complete 3D | BepuPhysics, skeletal animation, environment (sky, fog), post-processing, DotRecast navigation, terrain | |
| 5 Advanced editors | UI designer, visual shader editor, VFX graph (done 2026-12-21 as the Connect view), animation state machines | |
| 6 Professional tools | Profiler, docking layouts, build presets, Linux and macOS builds | |
| 7 Advanced | Networking, large worlds, procedural generation, plugin ecosystem | |

Samples required by the specification (2D platformer, top-down shooter, 2D RPG, 3D first-person, 3D third-person, 3D
platformer, hybrid) are built with blocks only, one per phase where the needed systems land.

## 8. Milestone 1: "Blocks only" foundation

Goal: the editor offers no text programming, and the block language gains the value types and loops that C# was used
for most.

Acceptance tests (automated):

1. The editor has no Code workspace, no "New C# Script" command and no code-mode switch in the block editor.
2. A project that has C# scripts still opens, validates and runs (they are treated as extensions), with no data lost.
3. Vector values: make a vector, read x/y/z, add, subtract, scale, length, normalize, distance; position blocks take and
   give vectors.
4. Dictionary variables: set, get, has key, remove, keys, size; saved with the script and kept between frames.
5. "For each item in list" runs its body once per item, can be stopped, and works inside custom blocks.
6. A small game made only with blocks runs headless and reaches its goal.
7. All existing tests still pass; old block scripts load unchanged.

## Milestone 1 result (2026-12-20)

All seven acceptance points pass:

1. The editor has no Code workspace, no "New C# Script" and no code switch in the block editor (`BlockOnlyEditorTests`). The
   "C# Blocks" category is now "Extension Blocks".
2. Projects with C# still open, validate and run unchanged: `tessera validate` passes on `examples/ScriptedTessera` and
   `examples/CrimsonCircle` without changing a file, and the Crimson Circle suite (77 tests) passes.
3. Vectors: 14 blocks (`vectors.*`), vector values in variables, position blocks that take and give vectors.
4. Dictionaries: variables whose default is a JSON object, 8 blocks (`dictionaries.*`), saved with the script, kept between frames.
5. `lists.forEach`: walks a copy of the list, can be stopped, works inside instant custom blocks.
6. `BlockOnlyGame_ReachesItsGoal`: a runner made only of blocks walks a route with vector blocks, counts visits in a dictionary and
   broadcasts "finished"; a second object hears it and records the win.
7. All 1073 tests pass (engine 931, editor 65, Crimson Circle 77). Old scripts load unchanged.

## Milestone 2 result: block debugger (2026-12-20)

1. Breakpoints on statement blocks (right-click → "Pause here", F9), kept through edits, undo and redo, sent to the game before its
   first frame and whenever they change.
2. The game pauses right before the block, mid-frame; its window stays alive and the editor shows the block and the Debugger tab.
3. Next Block (also into custom blocks), Next Frame and Continue; stopping while paused ends the game cleanly.
4. Variables of a chosen or paused object, with scene and game variables, including vectors, lists and dictionaries.
5. Running blocks highlighted; failed blocks marked with their message and listed.
6. Tested: 15 engine tests, 5 editor tests, a scripted run of a real game process through the whole protocol, and a check by hand
   in the editor. All 1093 tests pass (engine 946, editor 70, Crimson Circle 77).

Not done: saving breakpoints, conditional breakpoints, expandable lists and dictionaries in the variable view, stepping through C#.

Not done in milestone 1: colors and enums as value types, events that carry values, custom-block parameters of vector or
dictionary type, and the docs the specification asks for that don't exist yet (RENDERING.md, PHYSICS.md, EXPORTING.md).

