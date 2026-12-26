# Development status after the audit

**Changed on 2026-12-23:** 3D blocks work, big scenes are quick to undo and play. The rows below are up to date; the evidence is at the top of [FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md).

2026-12-22, version 0.9.0. This follows the evidence in [FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md) and replaces the phase table that was in
[DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md). That file still says where each part of the code is.

"Usable" means that somebody can finish that work without help. It does not mean that every wish of the specification is met.

| Phase | Before | Now | Why |
|---|---|---|---|
| 0 Architecture | Done | **Done** | Tests run on every push, on .NET 10 |
| 1 Application shell | Done | **Usable** | Damaged blocks and objects survive a save since F1 was fixed |
| 2 Block editor | Mostly | **Usable** | No copy and paste. Custom blocks belong to one script |
| 3 Program runtime | Mostly | **Usable in 2D and 3D** | A 3D game was made with blocks only (F2 fixed) |
| 4 Scene editor | Mostly | **Usable** | Undo is quick with 1,000 objects; opening them takes about 3 s (F3). No locking |
| 5 Code mode | Removed | **Removed on purpose** | The text form stays for the command line |
| 6 2D engine | Mostly | **Usable** | No lights or shaders. Many bodies are slow (F5) |
| 7 Content tools | Started | **Mostly** | Draw page, animations, effects, UI and prefabs, sounds and own fonts work. No state machines |
| 8 Debugging | Started | **Partly** | The block debugger works in a real game. The profiler names what each script, effect and moving 3D body costs |
| 9 Export | Started | **Windows only, usable** | Runs without .NET from the installed editor. A tiny game is 61 MB. Other systems: nothing |
| 10 Polish | Started | **Started** | One tutorial |
| 3D (not a phase of its own) | "Done except skeletal animation" | **Small games can be made** | Template, material window, physics with turning. No animated models, mesh shapes for collisions or 3D joints |

## The specification's acceptance tests

| # | Workflow | State |
|---|---|---|
| 1 to 8 | Projects, sprites, movement, collision, variables, messages, copies, block and text form | Pass, collision (4) in 2D and 3D |
| 9 | Exported game runs on its own | Passes on this computer, also without .NET. Not tried on a clean one |
| 10 | Damaged project file | Passes. A file that can't be read is kept, and so is a damaged part of a scene, script or prefab |
| 11 | Many objects, and a profiler | Passes. The editor stays quick while a game with 5,000 objects runs and is measured |
| 12 | Package opened elsewhere | Passes in another folder. Not tried on a second computer |

## Next milestone
Step 7 in [UPDATED_ROADMAP.md](UPDATED_ROADMAP.md): 3D that can be made. Sounds, tweens, fonts and faster loops (step 6) and the profiler (step 5) are done. Restoring a backup, and deleting and renaming scripts, are done. F1, F2, F3, F7, F9, F10, F11, F12 and F13 of [PRIORITY_FIXES.md](PRIORITY_FIXES.md) are done.
