# Development status after the audit

2026-12-22, version 0.9.0. This follows the evidence in [FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md) and replaces the phase table that was in
[DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md). That file still says where each part of the code is.

"Usable" means that somebody can finish that work without help. It does not mean that every wish of the specification is met.

| Phase | Before | Now | Why |
|---|---|---|---|
| 0 Architecture | Done | **Done, one gap** | No automatic test runs |
| 1 Application shell | Done | **Usable** | Damaged blocks and objects survive a save since F1 was fixed |
| 2 Block editor | Mostly | **Usable** | No copy and paste. Custom blocks belong to one script |
| 3 Program runtime | Mostly | **Usable in 2D, broken in 3D** | 3D collisions never reach blocks (F2) |
| 4 Scene editor | Mostly | **Usable for small scenes** | Undo takes seconds from about 1,000 objects (F3). No locking |
| 5 Code mode | Removed | **Removed on purpose** | The text form stays for the command line |
| 6 2D engine | Mostly | **Usable** | No lights, shaders or tweens. Many bodies are slow (F5) |
| 7 Content tools | Started | **Mostly** | Draw page, animations, effects, UI and prefabs work. No audio tools, no state machines |
| 8 Debugging | Started | **Partly** | The block debugger works in a real game. No profiler |
| 9 Export | Started | **Windows only, usable** | Runs without .NET from the installed editor. A tiny game is 121 MB. Other systems: nothing |
| 10 Polish | Started | **Started** | One tutorial |
| 3D (not a phase of its own) | "Done except skeletal animation" | **Rendering usable, the rest early** | No 3D objects in the menu, no material editor, simple physics, no collision blocks |

## The specification's acceptance tests

| # | Workflow | State |
|---|---|---|
| 1 to 8 | Projects, sprites, movement, collision, variables, messages, copies, block and text form | Pass in 2D. Collision (4) fails in 3D |
| 9 | Exported game runs on its own | Passes on this computer, also without .NET. Not tried on a clean one |
| 10 | Damaged project file | Passes. A file that can't be read is kept, and so is a damaged part of a scene, script or prefab |
| 11 | Many objects, and a profiler | **Fails.** Games stay fast, the editor does not, and there is no profiler |
| 12 | Package opened elsewhere | Passes in another folder. Not tried on a second computer |

## Next milestone
F11, F2 and F3 of [PRIORITY_FIXES.md](PRIORITY_FIXES.md). F1 and F12 are fixed. Audio tools move back.
