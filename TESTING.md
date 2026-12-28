# Testing

## Automated tests
```bash
dotnet test Tessera.sln
```
2293 tests pass on 2026-12-27 (Windows 11, .NET 10). One is always skipped: it stands for the list `Broken` in
`tests/Tessera.Engine.Tests/Audit/BlockBehaviourTests.cs`, for blocks that are known not to work. The list is empty since 2026-12-25.

| To run | Command |
|---|---|
| One class or test | `dotnet test tests/Tessera.Engine.Tests --filter "FullyQualifiedName~Blocks3DTests"` |
| The tests of whole workflows | `dotnet test tests/Tessera.Engine.Tests --filter "FullyQualifiedName~Workflows"` |
| The same, with the times that tests print | add `--logger "console;verbosity=detailed"` |

**When a test fails:** run it alone with the command for one test. Tests that play a project leave nothing behind, so to look at the game itself, write the project
to a folder you keep: `dotnet run -c Release --project tests/Tessera.Benchmarks -- 3D 1000 keep=C:\temp\scene` for a large scene, or open one of the `examples`.
Then `tessera validate <folder>` and `tessera run <folder> --frames 150 --input "W@10-60" --screenshot shot.png` show the same steps every time.
If a test only fails in the full run, the computer was probably busy: `Perf_2000BulletTriggers`, `ChangingAControlEveryFrame_IsFast` and `ABigLevel_StartsQuickly_AndCostsLittleWhilePlaying` measure time.

- `tests/Tessera.Engine.Tests/Workflows` (part of the next line): whole workflows on disk, through the same loader, validator and runner that a game uses. `WorkflowTests`: blocks
  made, edited, saved, reopened and played; missing objects and failing scripts; scenes changed, saved and played in 2D and 3D; changing between a 2D and a 3D scene; replacing a picture.
  `Blocks3DTests`: every block for 3D, also as a child of a turned object and with missing objects; one test fails when a 3D block has no test. It runs with both kinds of 3D physics. `CrystalYardTests` plays the
  example with keys and mouse until it is won. `MarbleRunTests` does the same with the marble template, at 30, 60 and 144 pictures per second, and `RobotYardTests` with the animated robot; `GhostHouseTests` plays the first-person template. `ModelColliderTests`: walking in and over models. `FirstPersonTests`: the camera, the blocks for the mouse, and letting go of it. `LargeSceneTests`: see "Performance".
- `tests/Tessera.Engine.Tests` (1907): the engine, CLI, scripting, templates (each one is played with scripted input), packages,
  drafts, damaged project files, particle effects, prefabs, asset file actions, and the vector, dictionary and "for each" blocks with a
  small game made only of blocks, and the block debugger (breakpoints, stepping into custom blocks, stopping while paused, running
  scripts, variables, failed blocks, and its text channel to the editor), and 2D physics on Box2D (merging static boxes into
  outlines, sliding across tile seams, stacks, bounce, pushing, walls, removing the floor, and releasing Box2D worlds), turning bodies and
  turned colliders (toppling, rolling down a turned ramp, turned triggers and queries, torque, kinematic turning) and the four
  joints (pendulum, limits, motors, rope, glue, slider, breaking and repairing, letting go) in `Phase2/RotationJointTests.cs`,
  with the contact and joint blocks, and capsules, polygons and one-way platforms in `Phase2/ShapesOneWayTests.cs` (splitting outlines
  into pieces, bad outlines, capsules standing, lying and riding over a ledge, polygon ramps and L-shapes, rays and overlaps,
  jumping up through a platform, fast falls, walking through from the side, dropping through, upside-down and moving platforms,
  the checks TS1565–TS1567 and saving points in a scene file) with the two one-way blocks. A scene with all of them was run with `tessera run --debug-physics` and checked in screenshots. How effects look was checked in screenshots of the running game.
  Effect controls (links, calculations, layers, own values of objects, their blocks and checks, and every linkable setting of three presets turned into a control) are in `Phase6/EffectControlTests.cs`.
  Renaming variables, values shown on the screen, think, ask and answer, touching color and graphic effects are in `Phase3/ScratchBlockTests.cs`;
  a scene with all seven effects, the value boxes and a question was checked in screenshots, with text typed by scripted input and by key messages sent to the real window.
  Screen elements (layout on several screens, stretching, clicks, sliders, typing, grids, dialogue, their blocks and checks) are in `Phase3/ScreenElementTests.cs`,
  menus with keys and a simulated gamepad in `Phase3/MenuTests.cs`; they were also checked in screenshots, but not with a real gamepad.
  A project made in the UI Designer was run with a scripted click on its Play button, and the result was checked in a screenshot.
  Start values, objects as values, messages with values, tiles, camera and saving are in `Phase3/ObjectBlockTests.cs`. `Games/` plays the whole game made
  with blocks (58 tests, about a minute, one of them with only a gamepad); it was also run in a window by a bot with every weapon, both bosses and 340 enemies.
  Drawings (pixels, shapes, tracing, SVG, files, checks and the costume blocks) are in `Phase7/DrawingTests.cs`.
  The profiler (known times, adding up, names, removed objects, its messages, and its own cost with 3,000 scripts) is in `Phase7/FrameProfilerTests.cs`.
  Tweens and loops, sound blocks, edited sounds and fonts (among them 3,000 damaged font files) are in `Phase7/TweenAndLoopTests.cs`, `SoundBlockTests.cs`, `SoundEditTests.cs` and `FontTests.cs`.
  Games with several scenes (variables, fade, restart, broken and unknown scenes, unsaved scenes, file actions) are in `Phase7/SceneChangeTests.cs`; a game that
  goes from a 2D title to a 3D scene and back was run with the real player and checked in screenshots.
- `tests/Tessera.Editor.Tests` (289, among them three whole games opened or made, saved, reopened and played in `WholeGameTests.cs`, one of them 3D and made from the menus; a drawing changed while it is in a scene; and scenes of 1,000 and 5,000 objects in `LargeSceneEditorTests.cs`): the "make your first game" tutorial followed from start to end in the real window (the mouse only goes where its frames point), the license
  notices naming every shipped library, the real editor views without a screen, with simulated clicks and drags. They cover editing
  and choosing values on blocks, deleting a block, text in the scene view, the block-only editor (no Code workspace or code switch,
  Make a Dictionary, renaming, deleting and showing variables with their menu, dialogs and checkbox, old text drafts coming back as blocks), breakpoints on blocks (through edits, undo and redo), what the game
  reports drawn on the blocks, the Debugger and Profiler tabs, selecting several objects, the move, rotate and resize handles, shaping a polygon collider (moving, adding and removing corners, undo, Escape), prefabs (make, apply, revert, unlink, undo, the Inspector bar, the asset browser), update checking against a pretend GitHub CLI and a pretend public GitHub page (versions, release details, every problem message, the
  installer fingerprint check, how often it checks, skipped versions), and particle effects (store, module cards, makers, layers, curves, gradients, search, dragging numbers, copying cards, preview, undo, saving and recovery), effect controls and connecting pieces with the mouse in `EffectConnectTests.cs`, and animations (adding frames from the picture, moving and stretching them on the timeline, times and events, cutting pictures, the preview, files moved or deleted outside, putting them on objects in the whole window). The UI Designer (adding, dropping, moving, resizing, snapping, attaching, stretching, renaming variables, opening blocks) is in `UiDesignerTests.cs`. **The rest of the editor is checked by hand** with
  the list below.

  The Draw page is used through its canvas, buttons and keys in `DrawingPageTests.cs`: layout, every tool, shapes, brush and eraser, selections, layers,
  zoom, the live preview during a stroke, costumes, conversion, saving, recovery, import, export, a 2048 × 2048 canvas with 20 layers, and the way into a scene and an
  animation. The page was also checked in pictures of the whole window, and a drawing whose costume is switched by a block in the running game.

- `tests/CrimsonCircle.Tests` (77): plays the example game through keys and mouse without a window: its 20 acceptance points, every
  weapon, enemy, boss, evolution and menu, saved runs, and a bot that plays a whole run.

`tools/check.ps1` builds and tests a private copy.

## Automatic runs on GitHub

[`.github/workflows/tests.yml`](.github/workflows/tests.yml) runs for every push and every pull request, on GitHub's Windows computers: one part builds everything in
Release, three parts build and run one test project each. The result is a green tick or a red cross next to the commit, and under **Actions** on the GitHub page.

- **When a part fails,** its log names the test, and the full results can be downloaded from the run for 7 days. Repeat it here with the command for one test above.
- **A new test that measures time** belongs in the group `MeasuresTime`, which runs alone after the others. Otherwise it fails when the computer is busy.
- **A test that only fails there** has often met a slower computer. `$env:DOTNET_PROCESSOR_COUNT=4` before `dotnet test` comes closer to it.
- **Rights:** the workflow can only read the code. It has no secrets, because pull requests from strangers run too. The actions it uses are fixed to exact versions.
- **Not covered:** the installer, exported games, real windows, graphics cards, sound and gamepads. Those are still checked by hand before a release.

## Performance

**Repeat it:** `dotnet run -c Release --project tests/Tessera.Benchmarks`, or only a part: `-- 3D 1000,5000 mixed`. Kinds: `mixed`, `still`, `scripts`, `bodies`, `animated`, `resting`, `search`.
`blocks` lists how much memory each block throws away each time it runs, and `game=<folder> input=<scripted input>` does so for each frame of a whole game.
`keep=<folder>` keeps the projects; `tessera run <folder>/large-3D-1000/Large --frames 150` then prints what drawing costs in a real window.

### Garbage of block scripts, after 0.23.0 (2026-12-27)

Memory that is thrown away in each frame. Old and new were run right after each other, without drawing:

| Scene or game | Garbage per frame | Average frame |
|---|---|---|
| 2D, only scripts, 1,000 | 213 → 1 KB | 0.49 → 0.50 ms |
| 2D, only scripts, 5,000 | 1,061 → 1 KB | 3.74 → 2.69 ms |
| "Nearest" and "within", 1,000 | 528 → 4 KB | 1.41 → 1.40 ms |
| 2D mixed, 5,000 | 215 → 3 KB | 2.12 → 2.20 ms |
| 3D mixed, 5,000 | 517 → 235 KB | 3.62 → 3.62 ms |
| Crimson Circle, made with blocks | 112 → 102 KB | |
| Templates first person, character, marble run | 2.6 → 2.2, 4.1 → 3.1, 5.6 → 4.9 KB | |

Only the scene with 5,000 scripts became faster, and that was measured once; the rest is noise. What is left in Crimson Circle comes from placing the screen elements. Where the rest of the 3D garbage comes from was not looked into.
Of 333 blocks 191 throw nothing away, before it was 52. 35 blocks can't be measured this way.

**The same game as before:** six games (Crimson Circle, Crystal Yard, the platformer and three templates) were played for 1,000 to 2,400 frames with the same keys by 0.23.0 and the new version.
The place, turn and size of every object and every variable of its scripts were the same in every 20th frame. `ScriptGarbageTests` guards the memory, custom blocks that call themselves or wait, and vectors.

### 0.22.0 → 0.23.0 (2026-12-27)

Same computer as below, on battery and with other programs open; .NET 10, Release, `TieredCompilation=0`. Old and new were run right after each other. Without drawing, one frame:

| Scene | Average | Middle | 95 % below | Processor |
|---|---|---|---|---|
| 2D at rest, 1,000 | 8.05 → 1.38 ms | 7.99 → 1.19 ms | 10.34 → 2.05 ms | 7.86 → 1.35 ms |
| 2D at rest, 5,000 | 45.75 → 13.96 ms | 41.01 → 11.46 ms | 68.60 → 28.21 ms | 44.39 → 13.77 ms |
| "Nearest" and "within", 100 | 0.53 → 0.21 ms | 0.46 → 0.18 ms | 0.79 → 0.33 ms | 0.52 → 0.21 ms |
| "Nearest" and "within", 500 | 9.60 → 1.20 ms | 9.12 → 1.09 ms | 12.87 → 1.68 ms | 9.48 → 1.20 ms |
| "Nearest" and "within", 1,000 | 36.64 → 2.54 ms | 35.69 → 2.28 ms | 44.85 → 3.77 ms | 36.22 → 2.55 ms |
| "Nearest" and "within", 5,000 | 1,018 → 22.2 ms | 1,016 → 23.1 ms | 1,064 → 28.0 ms | 1,004 → 21.9 ms |
| 2D mixed, 100 | 0.09 → 0.07 ms | 0.07 → 0.07 ms | 0.11 → 0.10 ms | 0.10 → 0.05 ms |
| 2D mixed, 500 | 0.68 → 0.32 ms | 0.59 → 0.28 ms | 0.96 → 0.48 ms | 0.68 → 0.31 ms |
| 2D mixed, 1,000 | 1.46 → 0.63 ms | 1.26 → 0.55 ms | 2.11 → 0.98 ms | 1.41 → 0.68 ms |
| 2D mixed, 5,000 | 8.53 → 3.64 ms | 8.00 → 3.24 ms | 11.62 → 6.26 ms | 8.33 → 3.59 ms |
| 3D mixed, 1,000 | 0.98 → 1.12 ms | 0.85 → 0.94 ms | 1.44 → 1.94 ms | 0.99 → 1.09 ms |
| 3D mixed, 5,000 | 9.31 → 7.67 ms | 8.54 → 6.84 ms | 16.68 → 12.64 ms | 9.11 → 7.71 ms |

Nothing in the 3D mixed scenes was changed, so their differences show how much two runs vary. Loading, saving and memory did not get better; with 5,000 searched objects the grid takes 23 MB more (15 → 38 MB).

**Drawing in 3D, the graphics chip included** (hidden window, middle of the frames, two runs of each):

| Objects that stand still, with shadows | Until everything is handed over | Until the picture is done | Draw calls for the picture |
|---|---|---|---|
| 1,000 | 3.8 → 0.8 to 0.9 ms | 6.7 to 6.9 → 3.1 to 3.4 ms | 1,001 → 2 |
| 5,000 | 19.0 to 19.1 → 5.4 to 5.8 ms | 25.8 to 28.2 → 11.4 to 11.9 ms | 5,001 → 2 |

These scenes have few different shapes, which is the best case. 200 robots, which are made of several parts: 1,644 → 12 draw calls. Pictures of eight projects and templates were the same as before in every pixel; in random scenes with every kind of surface at most 3 of 921,600 pixels differed.

### The real window

On 2026-12-27 the Windows program was operated by a script (through the accessibility interface of Windows, mouse and key messages), with its own settings file:
projects (create, open, save, close, reopen, import, export a package and a game), objects (add, move, turn, resize, components, duplicate, undo), blocks (add, connect, change, disconnect, delete, run),
the Draw page (shapes, pixels, layers, import and export of a PNG, into the scene), a 3D scene (floor, box, ball, lights, material, play), four games, projects with a missing picture and damaged files, and
the program killed with unsaved changes, which came back. What it found is in [PRIORITY_FIXES.md](PRIORITY_FIXES.md). Still by hand: the list at the end of this file.

**Killing saves:** a program that saves a scene of 1,000 objects, the settings and the autosave without a pause was killed 80 times at random moments, 38 times in the middle of a write. No file and no backup was damaged.

### Older measurements

**The scenes** (`tests/Tessera.Benchmarks/LargeScenes.cs`) are the same every time. Of 10 objects 4 stand still, 2 are moved by a component, 2 run a block script,
1 is animated and 1 is a physics body. Every tenth object is a child. They are saved to disk and loaded again before they are played.

**Computer:** AMD Ryzen 7 8840HS (8 cores), Radeon 780M graphics, 16 GB, Windows 11 Home, .NET 8.0.34, Release build, compiled fully from the start (`TieredCompilation=false`).

**Before → after** (0.9.2 → 0.10.0), one frame of a mixed scene without drawing it:

| Scene | Frame, average | Slowest | Components (with scripts) | Physics | Collect drawing | Garbage per frame | Load | Save | Memory |
|---|---|---|---|---|---|---|---|---|---|
| 2D, 100 | 0.19 → 0.04 ms | 0.8 → 0.1 ms | 0.11 → 0.01 ms | 0.05 → 0.02 ms | 0.04 → 0.01 ms | 27 → 6 KB | 13 → 8 ms | 4 → 3 ms | 3 MB |
| 2D, 500 | 1.23 → 0.34 ms | 3.2 → 1.2 ms | 0.62 → 0.06 ms | 0.41 → 0.21 ms | 0.20 → 0.07 ms | 125 → 23 KB | 50 → 33 ms | 26 → 20 ms | 7 MB |
| 2D, 1,000 | 2.39 → 0.70 ms | 8.5 → 2.3 ms | 1.22 → 0.11 ms | 0.79 → 0.45 ms | 0.38 → 0.14 ms | 248 → 44 KB | 111 → 83 ms | 46 → 45 ms | 11 MB |
| 2D, 5,000 | 9.04 → 3.69 ms | 20.9 → 6.9 ms | 4.96 → 0.65 ms | 2.81 → 2.38 ms | 1.27 → 0.65 ms | 1,230 → 214 KB | 417 → 468 ms | 191 → 199 ms | 45 MB |
| 3D, 100 | 0.16 → 0.05 ms | 0.7 → 0.2 ms | 0.07 → 0.01 ms | 0.07 → 0.02 ms | 0.03 → 0.02 ms | 89 → 9 KB | 6 → 5 ms | 1 ms | 24 MB |
| 3D, 500 | 1.13 → 0.24 ms | 2.5 → 0.7 ms | 0.34 → 0.04 ms | 0.66 → 0.10 ms | 0.13 → 0.09 ms | 1,184 → 44 KB | 26 → 24 ms | 9 → 8 ms | 25 MB |
| 3D, 1,000 | 3.21 → 0.52 ms | 5.0 → 1.8 ms | 0.76 → 0.10 ms | 2.18 → 0.23 ms | 0.27 → 0.19 ms | 4,241 → 88 KB | 53 → 55 ms | 22 → 23 ms | 26 MB |
| 3D, 5,000 | 63.37 → 3.16 ms | 94.7 → 7.8 ms | 9.11 → 0.61 ms | 52.37 → 1.51 ms | 1.88 → 1.03 ms | 96,185 → 439 KB | 327 → 330 ms | 163 → 128 ms | 32 → 33 MB |

**.NET 10** (2026-12-23): measured right after .NET 8 on the same computer, no scene was clearly faster or slower. After 600 frames every object of four scenes of 500 was in
the same place, bit for bit.

Loading, saving and memory were not worked on; their differences are noise. Physics gives the same results as before, bit for bit (12 random scenes, 240 frames each).

**With drawing,** in a real window (1,280 × 720, normal compilation; times vary by about a fifth between runs):

| Scene | Components | Physics | Drawing | Draw calls |
|---|---|---|---|---|
| 3D, 1,000 | 1.66 → 0.57 ms | 4.31 → 1.37 ms | 1.99 → 2.14 ms | |
| 3D, 5,000, all in the picture | 9.32 → 1.58 ms | 56.76 → 3.74 ms | 5.63 → 6.07 ms | 10,002 |
| 3D, 5,000, most behind the camera | | | 5.47 → 4.19 ms | 10,002 → 6,362 |

In 2D the short window runs were too uneven to compare: components were faster every time, physics and drawing were not.

**The editor** with 1,000 objects (the list alone, without a screen):

| | Debug, before → after | Release, after |
|---|---|---|
| Show the objects | 3,900 → 2,667 ms | 1,137 ms |
| Move one | 212 → 191 ms | 108 ms |
| Undo, redo | 2,501, 2,867 → 185, 114 ms | 50, 141 ms |
| Delete, undo it | 2,770, 2,092 → 155, 179 ms | 81, 77 ms |

The complete window takes about 0.3 s for an undo in a debug build. The release build opened the 1,000-object 3D project in 3.3 s, counted from the start of the program, and kept answering.

**Opening** (2026-12-23, after 0.10.1; .NET 10, Release). The list of objects made a row for every object, now only for those that can be seen:

| | 1,000 objects | 5,000 objects |
|---|---|---|
| Open the project, complete window, warmed up | 1,617 → 157 ms | 6,332 → 630 ms |
| Of that, the list of objects | 936 → 14 ms | 6,782 → 24 ms |
| Select all | 109 → 71 ms | 914 → 275 ms |
| Move one | 112 → 83 ms | 344 → 404 ms |
| Undo | 149 → 195 ms | 395 → 345 ms |
| The real program started with the project (2D, mixed) until it is ready | 6.5 → 4.5 s | 11.4 → 5.4 s |
| Its memory | 264 → 188 MB | 682 → 278 MB |

The numbers are the middle of three runs; moving and undoing were not worked on, and their differences are noise. The program alone needs about 3 s to start.

**Edits** (2026-12-24, after 0.11.0; Release, complete window, drawing included). Undo steps used to hold two texts of the whole scene, and each edit wrote it three times. `SceneRecorder` only writes and puts back objects that changed:

| | 1,000 objects | 5,000 objects |
|---|---|---|
| Move one | 376 → 188 ms | 538 → 115 ms |
| Undo | 269 → 161 ms | 513 → 168 ms |
| Redo | 254 → 132 ms | 567 → 188 ms |
| Duplicate | 214 → 114 ms | 693 → 146 ms |
| Memory of 20 steps | 23 → 0.1 MB | 117 → 0.4 MB |
| Move one, without a window | 92 → 14 ms | 500 → 19 ms |
| Undo, without a window | 67 → 7 ms | 420 → 17 ms |

Each is the middle of nine or ten runs. The window ran with 1,000 objects first, before its code was warm, so that column is too high in both versions.

**Pasting** 5,000 objects next to themselves takes 1.5 seconds in the whole window, duplicating them 1.2 to 1.4 (the first time after a start up to 4). `ClipTests` checks what copies contain and that other texts do no harm; `CopyPasteTests` uses keys and menus in the window, with a stand-in for the clipboard. The real Windows clipboard was tried by hand on 2026-12-24.

**Backups:** `ProjectBackupsTests` restores older versions, deleted things, damaged files and the oldest copy, and checks that a damaged copy changes nothing. `BackupEditorTests` uses the menu, the restore window and the Logic page: unsaved changes, deleting and renaming scripts, and drawings with their pictures.

**What guards it:** `SceneRecorderTests` changes every property of every component and makes random changes, and compares each snapshot with writing and reading the whole scene. `SessionHistoryTests` does the same through undo and redo, and fails when an edit with 5,000 objects makes more than 20 MB of garbage or a hundred steps keep more than 30 MB. `LargeSceneEditorTests` counts the rows that have controls with 5,000 objects. `LargeSceneTests` plays scenes of 1,000 and 5,000 objects and fails above a limit of garbage per frame, which is the same on every computer, and above a
generous time. It also checks that nothing stays in memory after thousands of copies, that saving and loading keeps everything, that the collision grid finds what comparing
every pair finds, and that culling never hides something visible. `LargeSceneEditorTests` checks that the list stays right through edits, undo and search.

**The next bottlenecks,** in this order: placing the screen elements (100 KB of garbage per frame in Crimson Circle); collecting what to draw in 3D (2 to 4 ms with 5,000 objects); 2D bodies that rest, still 12 ms with 5,000;
removing objects, 0.1 ms each with 5,000; rays that look at every collider; unique names when copying; loading, about 0.1 ms for each object.

**Not measured:** other computers and graphics cards, sound, particle effects together with large scenes, and hours of play.

## Testing the editor without touching your own settings
Set `FRANKENSTEIN_SETTINGS` to another file, then start the editor:
```powershell
$env:FRANKENSTEIN_SETTINGS = "$env:TEMP\frank-test.json"
```

## Editor checklist
1. Create a project from a template, change an object, save, close, reopen from Recent projects.
2. Type a value in the Inspector and press Ctrl+S without Enter: the new value must be in the saved file.
3. Change a scene and a script, wait 60 seconds, end the process in Task Manager, reopen: both recoveries are offered.
4. Close with unsaved changes: Save, Don't Save and Cancel each do what they say.
5. Open a `.gameproj` with broken JSON: a message says where the problem is, and the file is unchanged.
6. Ctrl+K palette, F11, layouts, Advanced Mode, every entry of the navigation rail.
7. Text: add a Score Text, drag it, type two lines in the Inspector, make a list and pick it in a block.
8. Logic ▸ Code: change a step, switch to Blocks and back, undo once, type a mistake and save: the mistake stays on screen and the saved script still works.
9. Scene: drag a box around objects, turn and resize them (E, R), undo once, change one field for all in the Inspector, drag them onto a parent in the hierarchy.
10. Effects: add a preset, stack two others on it, move one behind, change a curve and a color, undo, drag the preview, put it into the scene, save, reopen. Delete a curve point with the Delete key: no object may disappear. Press Connect: pull a wire off, connect it again, drop one on an empty place, undo. Give two objects different colors in the Inspector and play.
11. Play, pause, stop. Export a Windows game and start it without the editor. Export a package and import it.

## Installer
Build it with `tools/build-installer.ps1`, then:
1. Install, open a sample from the home screen, open a `.gameproj` from Explorer.
2. Install again over it while the editor is open: setup asks to close it, and a changed project can still be saved.
3. Uninstall: shortcuts and program are gone, projects and settings are still there.

Checked on 2026-12-19 with silent installs into a test folder: install, start with no .NET on the path, install over it, uninstall. The
shortcuts, the sample list, opening from Explorer, an "all users" install and a second computer have not been tried.

## Acceptance tests from the specification
| # | Workflow | State on 2026-12-19 |
|---|---|---|
| 1 | Create, save, close, reopen | Passed by hand in the editor, and automated |
| 2 | Sprite: create, position, save, reload | Saved by hand in the editor; reload automated |
| 3 | Start event, forever, move | Automated (block execution tests) |
| 4 | Collision between two objects | Automated in 2D and in 3D (`Blocks3DTests`, `CrystalYardTests`) |
| 5 | Variable: create, change, display | Automated (the text follows the variable), and seen in a running and an exported game |
| 6 | Broadcast received by another script | Automated |
| 7 | Clone lifecycle | Automated |
| 8 | Block and code mode stay in sync | Automated: every block, all examples and templates, 1,500 random programs, 2,400 damaged texts, and old text drafts in the editor (the editor no longer shows code) |
| 9 | Exported game runs without the editor | Passed on this computer (Windows). Games exported by a self-contained copy run without .NET; those from a development build need it. Not tried on a clean computer |
| 10 | Damaged project file | Automated: an unreadable file is kept, and a damaged part of a scene, script or prefab is still in the file after editing and saving (`DamagedFilesTests`, `DamagedFilesEditorTests`). The same for settings, controls, picture settings and materials (`KeptSettingsTests`), and projects of a newer version are left alone (`NewerVersionTests`, `NewerVersionEditorTests`) |
| 11 | Many objects and a profiler | **Passes:** with a game of 5,000 objects running and the Profiler tab open, 95% of the real editor's answers came within 0.7 ms and the slowest took 32 ms. `FrameProfilerTests` and `ProfilerEditorTests` check the measuring and the tab |
| 12 | Package imported elsewhere | Passed in another folder through the CLI, and automated. Not tried on a second computer |
