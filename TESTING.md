# Testing

## Automated tests
```bash
dotnet test Tessera.sln
```
1737 tests pass on 2026-12-23 (Windows 11, .NET SDK 8.0.428). One is skipped on purpose: it stands for the 7 blocks in `Broken` in
`tests/Tessera.Engine.Tests/Audit/BlockBehaviourTests.cs` that don't work yet ([PRIORITY_FIXES.md](PRIORITY_FIXES.md)).

- `tests/Tessera.Engine.Tests` (1453): the engine, CLI, scripting, templates (each one is played with scripted input), packages,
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
  Games with several scenes (variables, fade, restart, broken and unknown scenes, unsaved scenes, file actions) are in `Phase7/SceneChangeTests.cs`; a game that
  goes from a 2D title to a 3D scene and back was run with the real player and checked in screenshots.
- `tests/Tessera.Editor.Tests` (208, among them two whole games opened or made, saved, reopened and played in `WholeGameTests.cs`): the "make your first game" tutorial followed from start to end in the real window (the mouse only goes where its frames point), the license
  notices naming every shipped library, the real editor views without a screen, with simulated clicks and drags. They cover editing
  and choosing values on blocks, deleting a block, text in the scene view, the block-only editor (no Code workspace or code switch,
  Make a Dictionary, renaming, deleting and showing variables with their menu, dialogs and checkbox, old text drafts coming back as blocks), breakpoints on blocks (through edits, undo and redo), what the game
  reports drawn on the blocks, the Debugger tab, selecting several objects, the move, rotate and resize handles, shaping a polygon collider (moving, adding and removing corners, undo, Escape), prefabs (make, apply, revert, unlink, undo, the Inspector bar, the asset browser), update checking against a pretend GitHub CLI and a pretend public GitHub page (versions, release details, every problem message, the
  installer fingerprint check, how often it checks, skipped versions), and particle effects (store, module cards, makers, layers, curves, gradients, search, dragging numbers, copying cards, preview, undo, saving and recovery), effect controls and connecting pieces with the mouse in `EffectConnectTests.cs`, and animations (adding frames from the picture, moving and stretching them on the timeline, times and events, cutting pictures, the preview, files moved or deleted outside, putting them on objects in the whole window). The UI Designer (adding, dropping, moving, resizing, snapping, attaching, stretching, renaming variables, opening blocks) is in `UiDesignerTests.cs`. **The rest of the editor is checked by hand** with
  the list below.

  The Draw page is used through its canvas, buttons and keys in `DrawingPageTests.cs`: layout, every tool, shapes, brush and eraser, selections, layers,
  zoom, the live preview during a stroke, costumes, conversion, saving, recovery, import, export, a 2048 × 2048 canvas with 20 layers, and the way into a scene and an
  animation. The page was also checked in pictures of the whole window, and a drawing whose costume is switched by a block in the running game.

- `tests/CrimsonCircle.Tests` (77): plays the example game through keys and mouse without a window: its 20 acceptance points, every
  weapon, enemy, boss, evolution and menu, saved runs, and a bot that plays a whole run.

`tools/check.ps1` builds and tests a private copy.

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
| 4 | Collision between two objects | Automated in 2D. In 3D blocks don't notice collisions |
| 5 | Variable: create, change, display | Automated (the text follows the variable), and seen in a running and an exported game |
| 6 | Broadcast received by another script | Automated |
| 7 | Clone lifecycle | Automated |
| 8 | Block and code mode stay in sync | Automated: every block, all examples and templates, 1,500 random programs, 2,400 damaged texts, and old text drafts in the editor (the editor no longer shows code) |
| 9 | Exported game runs without the editor | Passed on this computer (Windows). Games exported by a self-contained copy run without .NET; those from a development build need it. Not tried on a clean computer |
| 10 | Damaged project file | Automated: an unreadable file is kept, and a damaged part of a scene, script or prefab is still in the file after editing and saving (`DamagedFilesTests`, `DamagedFilesEditorTests`). The same for settings, controls, picture settings and materials (`KeptSettingsTests`), and projects of a newer version are left alone (`NewerVersionTests`, `NewerVersionEditorTests`) |
| 11 | Many objects and a profiler | **Not done:** frame statistics exist, a profiler does not |
| 12 | Package imported elsewhere | Passed in another folder through the CLI, and automated. Not tried on a second computer |
