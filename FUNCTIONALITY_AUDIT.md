# Functionality audit

Done on 2026-12-22 for version 0.9.0 (commit `9cb2779`). No engine code was changed. Two test files were added so the evidence can be run again.
What to do about the findings: [PRIORITY_FIXES.md](PRIORITY_FIXES.md) (the F numbers below).

| Word | Meaning here |
|---|---|
| VERIFIED | Seen working in this audit: in an automated test that drives the real code, or in a running game |
| PARTIAL | Works, but with a named gap |
| BROKEN | Present, and does not do what it says |
| MISSING | Not there |
| UNVERIFIED | Could not be checked here |

Since the audit: **F1, F12, F2 and the undo half of F3 are fixed** (2026-12-22 and 2026-12-23, after this text was written). The rest describes version 0.9.0 as it was found.

## State on 2026-12-23 of what changed

| Feature | Was | Now | Evidence, and how to see it |
|---|---|---|---|
| 3D: "when I bump into", "when I touch", "touching?" | BROKEN | VERIFIED | `Blocks3DTests.AHit_TellsWhatWhereWhichWayAndHowFast`, `CrystalYardTests`; run `examples/CrystalYard` and pick up a crystal |
| Physics blocks on a 3D body | BROKEN | VERIFIED | `Blocks3DTests.TheOlderPhysicsBlocks_WorkWithA3DBody_AndKeepDepth`, `Velocity_Impulse_AndForce_MoveBodies_ByTheirMass` |
| Camera blocks in 3D | BROKEN | VERIFIED | `Blocks3DTests.Camera_…`; press M in Crystal Yard |
| Placing, turning, resizing, rays, copies at a place, mouse and gamepad blocks | MISSING | VERIFIED, the gamepad only simulated | `Blocks3DTests`; its last test fails when a 3D block has no test |
| A 3D game made only with blocks | MISSING | VERIFIED | `WholeGameTests.A3DGame_IsMadeFromTheMenus_WithBlocksOnly_SavedReopenedAndPlayed`, `CrystalYardTests.TheGame_CanBeWon_AndAgainAfterSavingAndReopening` |
| 3D objects in the "+" menu | MISSING | VERIFIED | The same `WholeGameTests` test |
| Many 3D bodies | PARTIAL | VERIFIED up to 5,000 mixed objects | `LargeSceneTests`; `dotnet run -c Release --project tests/Tessera.Benchmarks -- 3D` |
| Undo with 1,000 objects | PARTIAL, seconds | VERIFIED | `LargeSceneEditorTests`: 0.05 s in a release build for the list alone |
| Opening 1,000 objects | PARTIAL | PARTIAL (F3) | About 3 s |
| Turned boxes, turning bodies, capsules and mesh shapes in 3D | PARTIAL, MISSING | VERIFIED since 2026-12-25 (F4), except mesh shapes | `RigidWorld3DTests`, `BlockBehaviourTests` "3d turned box is a ramp" |
| A message for a missing sound | WORKING (was F9) | says which sound and which ones there are | `BlockBehaviourTests` "missing sound warns", `SoundNamesTests` |
| Animated models, animation states, mouse lock | MISSING | the same | No blocks were added, because the engine has nothing behind them. Animated models and the mouse lock exist since 2026-12-26 |
| Clicking through the new menus by hand in the real window | | UNVERIFIED | Tested with a simulated mouse. The real window was opened with 1,000 objects and closed again |

## Summary

- **2D with blocks works from start to finish.** Two games were opened or made in the real editor window, saved, reopened, played, exported and run without .NET.
- **3D is a good renderer without a workflow.** Blocks can't notice 3D collisions, the editor can't create a 3D object from a menu, and 3D physics ignores rotation.
- **One defect loses work.** A damaged block or object is dropped when a file opens, and the next save writes the file without it.
- **Big scenes are slow to edit.** Undo takes about 2.5 seconds with 1,000 objects.

## How it was checked

| Check | Result |
|---|---|
| `dotnet build` and all tests | 1,572 passed, 0 failed, 1 skipped (it stands for the 7 broken block checks) |
| `tests/Tessera.Editor.Tests/WholeGameTests.cs` (new) | Two whole workflows in the real window without a screen |
| `tests/Tessera.Engine.Tests/Audit/BlockBehaviourTests.cs` (new) | 46 blocks and block groups played in projects on disk; 7 more are listed as broken |
| Real player (`tessera run`, exported `.exe`) | Screenshots, scripted input, frame statistics |
| Timing | Release builds, one laptop with integrated AMD graphics |

Timing and some data-loss checks used throwaway programs that are not in the repository. Their steps are described with each result.

## 1. Project foundation

| Feature | State | Evidence |
|---|---|---|
| Solution structure, engine separate from editor and runtime | VERIFIED | `Tessera.Engine` references only Box2D.NET; about 62,000 lines, largest file 1,170; no "not implemented" stubs found |
| Create, save, close, reopen | VERIFIED | `WholeGameTests`, `ProjectTests` |
| Seven templates | VERIFIED | Each made, validated with no warnings, and played for 240 frames with scripted keys |
| Validation | VERIFIED | `tessera validate`; TS codes with file and place |
| Unreadable scene (cut off, empty, garbage, unknown version) | VERIFIED | Clear message (TS1001, TS1007), exit code 1, file untouched. The editor opens a new scene and saves it under another name |
| **Scene with one bad object** | **BROKEN (F1)** | Object with a damaged `id` field: the editor opens the rest and warns, then Ctrl+S removes the object from the file |
| **Script with one bad block** | **BROKEN (F1)** | Same, but the block page shows "0 errors". The only trace is a line in the console |
| Backups | WORKING | File > Restore a Backup lists older versions and deleted files and restores one. 10 versions per file: after ten more saves the last good one is gone |
| Autosave and recovery after a crash | VERIFIED | `ProjectTests.Recovery_*`, draft tests for blocks, drawings and effects |
| Packages (`.frankpack`) | VERIFIED | Packed and unpacked: identical files |
| Project version checks | PARTIAL (F12) | `formatVersion` stayed 1 while new blocks and fields were added, so an older editor reports errors instead of "made with a newer version" |
| CLI | VERIFIED | `CliTests`, and used throughout this audit |
| Continuous integration | MISSING (F11) | No `.github` folder. Tests run only when someone starts them |

## 2. Visual scripting

316 blocks. Before this audit about 115 were not named in any test, among them all 15 blocks for 3D movement.

| Feature | State | Evidence |
|---|---|---|
| Making scripts, dragging, connecting, editing values | VERIFIED | `TutorialTests` build a game with the mouse; `EditorUiTests`; `WholeGameTests` types into a block |
| Variables, start values, lists, dictionaries, vectors | VERIFIED | `BlockLanguageTests`, `BlockListTests`, `ObjectBlockTests` |
| Lists inside lists, structures | MISSING | By design so far |
| Custom blocks | PARTIAL | Parameters, results and recursion work. Each belongs to one script and can't take a vector or dictionary |
| Events, conditions, loops, messages, copies | VERIFIED | `VisualScriptingExecutionTests`, `BlockBehaviourTests` |
| Loops of pure maths | VERIFIED since 2026-12-25 (was F7) | At once in new projects, a setting in others; `TweenAndLoopTests`. Other loops take one turn per frame |
| 2D collisions, physics, joints, raycasts | VERIFIED | `BlockBehaviourTests`, `RotationJointTests`, `ShapesOneWayTests` |
| **3D: "when I bump into", "when I touch", "touching?"** | **BROKEN (F2)** | Never run, without a message. `VisualScript.cs` handles only the 2D callbacks |
| **Physics blocks on a 3D body** | **BROKEN (F2)** | Do nothing and ask for a Rigidbody2D |
| 3D movement, turning, jumping, distance blocks | VERIFIED | `BlockBehaviourTests` |
| "Move the camera to" in 3D | BROKEN (F2) | Ignores z |
| Costumes, sprite animation, UI blocks | VERIFIED | `DrawingTests`, `ScreenElementTests`, `MenuTests` |
| Sound blocks | WORKING | Sounds are chosen by name; pitch, music, volumes for groups; `SoundBlockTests`. "Play sound" was silent in games until 2026-12-25, which this audit missed |
| Runtime errors | PARTIAL | Recursion, endless instant loops, missing bodies and missing costumes are reported. Division by zero quietly gives 0 |
| Saving and reopening scripts | VERIFIED | 0.77 typed into a wait block of Crimson Circle: exactly one file changed |
| Debugger | VERIFIED | Breakpoint, step, live variables, continue and stop against a real game process |
| Many scripts | VERIFIED | 2,000 objects with a running script: 2.1 ms per frame |
| "Nearest" with many objects | PARTIAL (F8) | 100 objects asking each frame: 1.6 ms. 400: 20 ms |
| Script size | PARTIAL | About 17,000 blocks load in 2.2 s. Over 20,000 blocks the rest is ignored with an error |
| Copy and paste of blocks | VERIFIED since 2026-12-24 | `ClipTests`, `CopyPasteTests`, also between scripts |

**Blocks of the specification that don't exist:** blend animations, controller connected, vibration, remap
controls, apply shader, lighting, materials, log a warning or error, set a breakpoint from a block, and measure performance. (Pathfinding outside of tilemaps exists since 2026-12-26.)

## 3. Draw page (asset editor)

| Feature | State | Evidence (`DrawingPageTests`, `DrawingTests`) |
|---|---|---|
| Vector shapes, pen, combine | VERIFIED | Drawn with a simulated mouse |
| Bitmap brush, eraser, fill, pixel art | VERIFIED | Pixels compared |
| Selection, move, resize, layers, locking | VERIFIED | |
| Costumes, live preview, animation, playing | VERIFIED | |
| Save, reopen, recovery, damaged files | VERIFIED | Damaged drawings stay untouched |
| PNG, JPEG, SVG and sprite sheet export | VERIFIED | |
| SVG import | PARTIAL | No filters, masks, clip paths, patterns, style sheets or embedded pictures. The page says so |
| Pixels to shapes | PARTIAL | Good for few colors only |
| A drawing inside a running game | VERIFIED | `WholeGameTests` draws two costumes, a block switches them, and the exported game shows the same picture |
| Clip and layer masks, rulers, placed guides, own palettes, pen pressure, animated GIF | MISSING | |

## 4. 2D runtime

| Feature | State | Evidence |
|---|---|---|
| Sprites, layers, tint, opacity, effects | VERIFIED | Screenshots, `EffectAndColorTests` |
| Cameras, parallax, tilemaps | VERIFIED | `Phase2IntegrationTests`, PlatformerDemo |
| Physics, collisions, joints, one-way platforms | VERIFIED | Phase 2 tests |
| Many moving bodies | PARTIAL (F5) | 1,000 boxes: 14 ms per frame, also after 20 seconds at rest, because sleeping is turned off |
| Sprite animation | VERIFIED | `AnimationAnimatorTests`, `AnimationEditorTests` |
| Tweens | VERIFIED since 2026-12-25 | `BlockBehaviourTests`, `TweenAndLoopTests` |
| State machines, blending | MISSING | |
| Particles (on the processor) | VERIFIED | Phase 6 tests |
| Lights and shaders in 2D | MISSING | |
| Audio | WORKING | WAV and OGG; importing MP3 and FLAC is refused. A window edits sounds (`SoundWindowTests`). Nobody has listened to it in a test |
| UI and menus | VERIFIED | `ScreenElementTests`, `MenuTests` |
| Keyboard and mouse | VERIFIED | Scripted input in the real player |
| Real gamepad | UNVERIFIED | Only simulated |
| Several scenes, saving | VERIFIED | `SceneChangeTests`, `ObjectBlockTests` |
| Own fonts | VERIFIED since 2026-12-25 | .ttf and .otf; `FontTests` in the engine and the editor, and a screenshot of Crystal Yard |
| All of it in one game | VERIFIED | Crimson Circle with blocks |

## 5. 3D runtime

| Feature | State | Evidence |
|---|---|---|
| Rendering: meshes, lights, shadows, textures, materials | VERIFIED | Hello3D in the real player: 60 frames per second |
| Shadows | PARTIAL | From one directional light only |
| Model import (OBJ, glTF, GLB) | PARTIAL | Meshes and materials. No skins, animations or embedded textures |
| Making a 3D scene in the editor | PARTIAL (F6) | A 2D/3D switch. No 3D template, and the "+" menu has no cube, light or other 3D object: add an empty object, then components |
| Making materials | MISSING in the editor (F6) | `Materials/*.material.json` has to be written by hand |
| Editor view | PARTIAL | Selecting and handles are tested with a simulated mouse. No textures or shadows. Orbiting UNVERIFIED by hand |
| 3D physics | PARTIAL (F4), fixed 2026-12-25 for new projects | Before: upright boxes and spheres. Falling, pushing, triggers and rays work. A box on a 35° ramp doesn't slide |
| Capsule and mesh colliders, turning bodies, 3D joints | MISSING (F4) | Capsules and turning bodies since 2026-12-25. Mesh shapes for things that stand still since 2026-12-26 (`ModelCollider3D`). 3D joints are missing |
| Many bodies | PARTIAL (F4) | 500 boxes: 9 ms and 16 MB of garbage per frame. Every pair is compared |
| C# callbacks for 3D collisions | VERIFIED | `Physics3DTests` |
| Blocks for 3D collisions | BROKEN (F2) | See part 2 |
| Skeletal animation | MISSING | |
| Sprites in 3D scenes, 3D particles | MISSING | |
| Saving 3D scenes | VERIFIED | Phase 5 tests |
| Export | VERIFIED | Hello3D exported with the editor's own files and started without .NET |

**Verdict:** a 3D scene can be shown and walked through. A 3D game can't be made with blocks yet.

## 6. Editor

| Feature | State | Evidence |
|---|---|---|
| Selecting, dragging, turning, resizing | VERIFIED | `SelectionTests` |
| Undo and redo | PARTIAL (F3) | Correct, but slow: see part 8 |
| Shortcuts | VERIFIED since 2026-12-24 | Ctrl+X, Ctrl+C and Ctrl+V work for objects and blocks: `CopyPasteTests` |
| Hierarchy, Inspector, asset browser, prefabs | VERIFIED | `SelectionTests`, `PrefabEditorTests` |
| Scene menu, UI Designer, animations, effects | VERIFIED | Their own test classes |
| Panels | PARTIAL | Resize, hide, three layouts. No docking |
| Locking objects, hiding them in the editor only | MISSING | |
| Slice, input map and physics windows | UNVERIFIED | They open, but were never used from start to end in a test |
| Profiler | VERIFIED | Time per script and effect, and per moving 3D body, measured in five real games, one of them with 5,000 objects. No time per 2D body or for the graphics card |

**Editing files by hand is still needed for:** 3D materials.

## 7. Real games

| Step | Crimson Circle Blocks (a copy) | Second game (made in the editor) |
|---|---|---|
| Open or make | 380 objects, all scripts opened | Two costumes drawn, hero, floor, label |
| Edit | One wait block, by click and typing | Costumes, label and attaching the script through the window; physics parts through the editor's session; the script from text |
| Save, close, reopen | Value kept, one file changed | Kept |
| Play | 43 minutes of game time without a window, and in a window | Falls, lands, costume and text change, jumps, lands again |
| Export and run without .NET | Ran until it was stopped | Ran until it was stopped; its project data gives the same picture |

- The first save of a hand-written scene writes out default values, so the file changes although nothing was edited. The content is the same.
- The original example was not changed.
- **Size (was F9):** a tiny game is 61 MB. It was 121 to 128 MB, because an export copied the whole editor.
- **Not checked:** a computer other than this one.

## 8. Speed and reliability

| Measured | Result |
|---|---|
| Crimson Circle in a window | 59 to 60 frames per second with 1,161 sprites |
| 5,000 sprites, no scripts | 2.9 ms per update |
| 5,000 sprites with scripts | 6.9 ms per update, 2.1 MB of garbage per frame |
| Instant custom block, 50,000 turns per frame | 1.2 ms |
| Crimson Circle, 43 minutes of game time | Memory stays at 7.3 MB: no leak seen |
| PlatformerDemo, 80 minutes of game time | 2.4 MB |

| Objects in the scene | Open project | Move an object | **Undo** | Start game (load only) |
|---|---|---|---|---|
| 100 | 0.8 s | 0.2 s | 0.8 s | |
| 1,000 | 2.3 s | 0.2 s | **2.2 to 3.0 s** | 0.4 s |
| 2,000 | 5.5 s | 0.3 s | **5.5 to 7.5 s** | 1.1 s (with scripts) |
| 5,000 | | | | 4.4 s |

The editor was measured without a screen, so the times are a guide, not exact.

**The bottlenecks that matter:**
1. `SceneSerializer.CheckHierarchy` searches the whole file once for every object, so reading time grows with the square of the object count.
2. Every undo reads the whole scene again and rebuilds every row of the hierarchy, also those that can't be seen (25,000 controls for 2,000 objects).
3. 2D bodies never sleep. 3D physics compares every pair.

## Could not be checked here

These are limits of this check, not known faults: a clean Windows computer, Linux and macOS, other graphics cards, a real gamepad, listening to sound,
long use by hand, and Android and iOS (there is no exporter for them).

## Where the documents were wrong

Corrected with this audit:

| Document | It said | True |
|---|---|---|
| KNOWN_ISSUES | "Bugs: None open" | See F1 to F3 |
| KNOWN_ISSUES, ROADMAP | "No 3D block categories yet" | There are 15 blocks for 3D movement. Collisions are what's missing |
| KNOWN_ISSUES | Builds need .NET | Only those from a development build or the CLI |
| KNOWN_ISSUES | Separate pictures need a paint program | The Draw page does it |
| KNOWN_ISSUES | Few automated editor tests | 196 |
| ROADMAP | "3D: done except skeletal animation" | Rendering is done. Editing, physics and blocks are not |
| ROADMAP | Windows export without .NET is still to do | Done for the installed editor |
| README | 2D scene view only; C# next to blocks | The editor has a 3D view, and makes games with blocks only |
| ARCHITECTURE | Engine depends on "BCL only" | It also uses Box2D.NET |
