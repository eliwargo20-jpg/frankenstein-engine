# Status

**This is the one place that says how far Frankenstein Engine is.** 2026-12-27, version 0.22.0 plus the changes under "Not released yet" in [CHANGELOG.md](CHANGELOG.md).
Where things are in the code: [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md). What doesn't work: [KNOWN_ISSUES.md](KNOWN_ISSUES.md). What comes next: [UPDATED_ROADMAP.md](UPDATED_ROADMAP.md).
[FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md) describes version 0.9.0 and is history.

| Word | Meaning |
|---|---|
| VERIFIED | Seen working: in an automated test of the real code, and where it says "real window", in the Windows program itself on 2026-12-27 |
| PARTIAL | Works, with the gap that is named |
| BROKEN | There, but doesn't do what it says |
| MISSING | Not there |
| UNVERIFIED | There, but could not be checked here |

All tests on 2026-12-27: 2,273 passed, 0 failed, 1 skipped on purpose (see [TESTING.md](TESTING.md)).

## By area

| Area | State | Evidence, and the gap |
|---|---|---|
| Projects: create, open, save, close, reopen, package | VERIFIED, real window | `WorkflowTests`, `ProjectTests`. Not tried on a second computer |
| Damaged and missing files, crashes, recovery | VERIFIED, real window | `RealWindowFindingsTests`, `InterruptedSaveTests`, `DamagedFilesTests`, `BackupEditorTests`; 80 kills during saves damaged nothing. A real power cut: UNVERIFIED |
| Scene editor: add, move, turn, resize, components, undo | VERIFIED, real window | `EditorUiTests`, `SelectionTests`. MISSING: locking objects |
| Blocks: make, connect, change, delete, save, run | VERIFIED, real window | `BlockBehaviourTests`, `CopyPasteTests`. Custom blocks belong to one script |
| Text code | Removed on purpose | The text form stays for the command line |
| 2D: pictures, animation, tiles, particles, physics, joints | VERIFIED | `Phase2/`, `Physics2DSleepTests`, `ExportedPlayerTests`. MISSING: lights, shaders |
| 3D: shapes, models, materials, light, physics, characters, levels | VERIFIED, real window | `Phase5/`, `Workflows/`. MISSING: joints in 3D, more than one picture in a material |
| Finding a way | PARTIAL | `WalkingTests` and Robot Yard. No jumps, ladders or planning around each other |
| Draw page | VERIFIED, real window | `DrawingPageTests`. Pen pressure: UNVERIFIED |
| Animations, effects, sounds, fonts, prefabs, UI designer | VERIFIED | `AnimationEditorTests`, `EffectEditorTests`, `UiDesignerTests` and others. MISSING: animation state machines |
| Debugger and profiler | VERIFIED | `BlockDebuggerEditorTests`, `FrameProfilerTests` |
| Export for Windows | VERIFIED, real window | `ExportedPlayerTests`. Not tried on a clean computer. The installer is not signed |
| Export for Linux, macOS, Android, iOS, consoles | MISSING | |
| Tutorial and beginner help | PARTIAL | One tutorial (`TutorialTests`) |
| Gamepad | PARTIAL | Only a simulated one (`MenuTests`). A real one: UNVERIFIED |
| Plug-ins, docking panels, cloud | MISSING | |

Nothing is known to be BROKEN: the list `Broken` in `BlockBehaviourTests` is empty.

## Example games, opened, played and stopped in the real window on 2026-12-27

| Game | Result |
|---|---|
| Crimson Circle with blocks (380 objects) | Runs, ends with code 0; `CrimsonCircleBlocks` tests play it to the end |
| 3D Robot Yard, 3D Marble Run, 3D Ghost House | Run, end with code 0; `RobotYardTests`, `MarbleRunTests` and `GhostHouseTests` play them until they are won |

## The specification's acceptance tests

| # | Workflow | State |
|---|---|---|
| 1 to 8 | Projects, sprites, movement, collision, variables, messages, copies, block and text form | VERIFIED |
| 9 | Exported game runs on its own | VERIFIED here, also without .NET. A clean computer: UNVERIFIED |
| 10 | Damaged project file | VERIFIED |
| 11 | Many objects, and a profiler | VERIFIED with 5,000 objects |
| 12 | Package opened elsewhere | VERIFIED in another folder. A second computer: UNVERIFIED |
