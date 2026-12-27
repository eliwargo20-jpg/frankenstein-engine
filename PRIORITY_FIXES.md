# Priority fixes

From the [audit of 2026-12-22](FUNCTIONALITY_AUDIT.md). In the recommended order. Size: S is under a day, M a few days, L more than a week.

| # | Problem | Severity | Who notices | Needs first | Size |
|---|---|---|---|---|---|
| F1 | ~~Damaged blocks and objects are lost on save~~ **Fixed 2026-12-22** | Critical | Few people, but they lose work | | S |
| F2 | ~~Blocks can't notice 3D collisions~~ **Fixed 2026-12-23** | High | Everyone making a 3D game | | S to M |
| F3 | ~~Undo and opening are slow in big scenes.~~ **Fixed 2026-12-23,** edits with thousands of objects 2026-12-24 | Medium | Everyone above a thousand objects | | M |
| F11 | ~~No automatic test runs~~ **Done 2026-12-23** | High | Us | | S |
| F13 | ~~.NET 8 gets no security updates since 2026-11-10~~ **Done 2026-12-23** | High | Everyone, also players of exported games | | M |
| F9 | **Done:** exports were large; missing sounds were silent; MP3 is refused at import | Medium | Everyone who shares a game | | M |
| F10 | ~~No copy and paste for objects and blocks~~ **Done 2026-12-24** | Medium | Everyone, daily | | M |
| F5 | ~~2D bodies never sleep~~ **Fixed 2026-12-27** | Medium | Games with 500 bodies or more | | M |
| F8 | ~~"Nearest" is slow with many objects~~ **Fixed 2026-12-27** | Medium | Games with crowds | | S |
| F7 | ~~Loops of pure maths take a frame per turn~~ **Fixed 2026-12-25** for new projects, a setting for others | Medium | People coming from Scratch | | M |
| F12 | ~~Older editors can't tell that a project is newer~~ **Fixed 2026-12-23** | Medium | Friends with an old version | | S |
| F4 | ~~3D physics ignores rotation~~ **Fixed 2026-12-25** | High for 3D | 3D games | F2, a decision | L |
| F6 | ~~3D scenes and materials can't be made comfortably~~ **Fixed 2026-12-25** | Medium for 3D | 3D games | F2 | L |

## Details

**F1. Lost blocks and objects. Fixed 2026-12-22.** `KeptJson` holds what can't be read and the writers put it back; tests: `DamagedFilesTests` and `DamagedFilesEditorTests`. Before: `BlockWorkspace.Attach` puts load errors only into the console, and `SaveAll` writes what was read.
`MainWindow.OpenProjectAsync` warns for scenes and then saves "only the valid data".
Do: keep the unreadable part and write it back as it was. Until then, open such a file read-only, or ask before the first save and keep a copy that doesn't rotate away.
Done when: a test damages one block and one object, edits something else, saves, and the damaged text is still in the file.

**F2. 3D events. Fixed 2026-12-23.** Events, "touching?", physics and camera blocks work in 3D, with new blocks for what was missing. Tests: `Blocks3DTests`, `CrystalYardTests`. Before: `VisualScript` overrides `OnCollisionEnter2D` and `OnTriggerEnter2D` only. The 3D callbacks exist and work for C#.
Do: handle them too, let "touching?" ask the 3D world, let the physics blocks move a Rigidbody3D or say clearly that they are for 2D, and keep z in "move the camera to".
Done when: the names are removed from `Broken` in `BlockBehaviourTests.cs` and the tests pass. The turned ramp was taken out with F4.

**F3. Undo and opening.** Undo is done: the list keeps its rows (`HierarchyPanel.Arrange`), 1,000 objects follow in 0.05 s in a release build, the whole window in about 0.3 s in a debug build (`LargeSceneEditorTests`, TESTING.md). Opening is done too: the list is flat and only makes the rows that can be seen (`HierarchyRow.cs`), so opening is about ten times faster (TESTING.md). Edits are done since 2026-12-24: `SceneRecorder` only writes and puts back the objects that changed, so with 5,000 objects a move takes 0.12 s and an undo 0.17 s in the whole window.
Done when: undo with 1,000 objects takes under 0.2 seconds.

**F11. Automatic test runs. Done 2026-12-23.** `.github/workflows/tests.yml`, described in [TESTING.md](TESTING.md).

**F13. .NET 10. Done 2026-12-23.** The engine, the installed editor and exported games use .NET 10, supported until November 2028. Projects did not change. Games exported before keep the .NET they were exported with.

**F9. Export and sound. Done:** a tiny game is 61 MB instead of 128, a missing sound is named once per object and before exporting, and MP3 and FLAC are refused at import. It was: build a small player without the editor and copy that (the CLI's export is 33 MB, but needs .NET). Tell people when a sound is missing. Refuse MP3 and FLAC at import, or play them; playing them may need a new library, so ask first.

**F10. Copy and paste. Done 2026-12-24.** Ctrl+C, Ctrl+X and Ctrl+V for objects (also between scenes and projects) and blocks (also between scripts). `ObjectClip` and `BlockClip` in the engine hold the copies; tests: `ClipTests` and `CopyPasteTests`.

**F5. Sleeping bodies. Fixed 2026-12-27.** `PhysicsWorld2D.Sleep.cs`; `Physics2DSleepTests` has a test for each way to change a body, and compares games with and without sleeping. Numbers: [TESTING.md](TESTING.md). It was: `enableSleep = false` was chosen because scripts change things at any time. Do: allow sleep and wake a body whenever a script, a component or a neighbour changes it. Risky: needs tests for each way to change a body.

**F8. Nearest. Fixed 2026-12-27.** `NearbySearch.cs`: a grid for each tag that is asked for often, which follows what moves instead of being built every frame. `NearbySearchTests` compares it with looking at every object, also while things move, change tags and disappear.

**F7. Loops. Fixed 2026-12-25.** The project setting `fastLoops`, on for new projects, runs loops at once that only work with variables, lists and maths (`LoopSpeed`), up to 20,000 steps in a frame; then they go on in the next one. That limit takes about 0.5 ms here. Tests: `BlockBehaviourTests`, `TweenAndLoopTests`.

**F12. Versions. Fixed 2026-12-23.** `NewerFiles` looks at every file before a project is opened, and the editor says "Made with a newer version". When to raise `formatVersion` is in [ARCHITECTURE.md](ARCHITECTURE.md). Versions up to 0.9.1 don't have this check. Tests: `NewerVersionTests`, `NewerVersionEditorTests`.

**Fixed on 2026-12-25** with Jitter2 (MIT, 0.4 MB, chosen after a trial against Jolt) in `Physics3D/RigidWorld3D.cs`: turned shapes, tipping and rolling, capsules, sleeping, thin walls. It is on for new projects; older ones have a setting. Mesh shapes and joints are still missing.

**F4. 3D physics.** Rotation, capsules and mesh shapes are too much to add to the present solver. Decide between a library (ask first; license, size and Windows support have to be checked) and staying with simple shapes. The same `Physics3D` components can stay.

**F6. Making 3D scenes. Fixed 2026-12-25.** A 3D template, a material window, and materials with their pictures in the editor's view. Tests: `SurfaceTests`, `MaterialWindowTests`, `MaterialEditorTests`, `ProjectTemplateTests.Islands3D_…`. Before: Shapes, lights, a character, a coin and a camera are in the "+" menu, and switching a scene to 3D switches its camera (done 2026-12-23). Do: a 3D template, a material editor, then textures in the editor's view.

## Found on 2026-12-27 by testing the real window

All fixed the same day, tests in `RealWindowFindingsTests`, `InterruptedSaveTests` and `ExportedPlayerTests`:

| Problem | Now |
|---|---|
| A project with a damaged scene opened with an empty one. Only a line in the console said so | A message names the file and leads to its backups |
| Saving that empty scene made it the start scene of the game | The damaged scene stays the start scene |
| The Problems tab counted what was found while opening, but its list was empty | It lists them |
| A damaged autosave was dropped without a word | A message; the autosave stays |
| Interrupted saves left temporary files in the project for good | Removed when the project is opened again |
| A 2D scene switched to 3D had its camera in the middle, above everything new | It steps back and sees the middle |
| An exported game that a shop or shortcut starts with extra words didn't start | It starts |
| Many fields had no name for screen readers | Inspector, search and new-project fields have one |

## Not worth doing now

Docking panels, 3D particles, GPU particles, shader blocks, phones, plug-ins, and more Draw page tools. None of them helps as much as the list above.
