# Architecture

Frankenstein Engine (internal name: Tessera, see [ADR 0002](docs/decisions/0002-product-name-and-internal-names.md)) is split into independent assemblies with one-way dependencies. The editor never contains engine logic, and
the runtime never references the editor.

```
                 ┌──────────────────────┐
                 │   Tessera.Engine     │  core types, ECS, scenes, serialization,
                 │   (no graphics deps) │  assets, projects, validation, plugins
                 └─────────┬────────────┘
             ┌─────────────┼──────────────────────┐
             ▼             │                      │
   ┌──────────────────┐    │                      │
   │ Tessera.Rendering│    │                      │
   │ (Silk.NET OpenGL)│    │                      │
   └────────┬─────────┘    │                      │
            ▼              ▼                      │
   ┌───────────────────────────────┐              │
   │ Tessera.Runtime               │              │
   │ window, game loop, scene      │              │
   │ runner, build system          │              │
   └───────┬───────────────┬───────┘              │
           ▼               ▼                      ▼
  ┌────────────────┐  ┌─────────────────────────────┐
  │ Tessera.Cli    │  │ Tessera.Editor (Avalonia)   │
  │ `tessera`      │  │ runs the game as a child    │
  └────────────────┘  │ process (`--run-game`)      │
                      └─────────────────────────────┘
```

| Assembly | Folders (spec module names) | Depends on |
|---|---|---|
| Tessera.Engine | Core, EntityComponentSystem, SceneManagement, Serialization, AssetManagement, Projects, Validation, Debugging, Extensibility | Box2D.NET, Jitter2 |
| Tessera.Rendering | Rendering, Rendering2D, Rendering3D | Engine, Silk.NET.OpenGL, StbImageSharp, StbImageWriteSharp |
| Tessera.Runtime | GameLoop, SceneRuntime, GameWindow, BuildSystem | Engine, Rendering, Silk.NET.Windowing/Input |
| Tessera.Cli | ProjectCommands, Validation, BuildCommands, RunCommands | Engine, Runtime |
| Tessera.Editor | MainWindow, SceneEditor, Hierarchy, Inspector, ProjectManager, Debugger | Engine, Runtime, Avalonia |

New modules are added as folders or assemblies in their phases; see [ROADMAP.md](ROADMAP.md). Major choices are recorded in
[docs/decisions/](docs/decisions/README.md).

**Main technical risks**

| Risk | Plan |
|---|---|
| 2D physics shapes | `PhysicsWorld2D` runs on Box2D with turning bodies, joints (`PhysicsWorld2D.Joints.cs`), capsules, polygons and one-way platforms (`PhysicsWorld2D.Shapes.cs`) since 2026-12-21; tilemap slopes would be the next shape (Phase 6) |
| 3D physics shapes | `RigidWorld3D` runs on Jitter2 (pinned to 2.15.1) behind `IPhysicsWorld3D`; projects from before 0.17 keep `PhysicsWorld3D` (`physics.realistic3D`). Mesh shapes and joints would be next |
| Exports need .NET and are only tried on Windows | Self-contained builds first, other platforms only once they have been run (Phase 9) |
| Menus need a mouse | Screen elements (`Tessera.UI`) share one layout (`UiLayout`) for drawing, mouse and editor; moving between them with keys or a gamepad comes next |
| Mobile support of this stack is unproven | Trial on a device before planning on it |
| C# scripts are not sandboxed | They run only in projects the user trusts; blocks are the safe default |
| Little of the editor UI is tested automatically | `Tessera.Editor.Tests` runs the real views without a screen; extend it with each editor change |

---

## Subsystems (Phase 1)

Each subsystem lists purpose, integration, dependencies, data, API and tests, per the development discipline in
[CONTRIBUTING.md](CONTRIBUTING.md).

### Core (`Tessera.Core`)
- **Purpose:** shared primitives: `Color`, `Ids`, `AssetRef`, `EntityRef`, `SafeFile`, `ProjectPaths`, `EngineInfo`.
- **Integration:** used by every other module.
- **Data:** ids are strings matching `^[A-Za-z0-9_.-]{1,64}$`: GUID hex from the editor, readable ids allowed for hand-written/AI files.
- **API:** `SafeFile.WriteAllText(path, content, backupDir)` writes atomically (temp file + flush + `File.Replace`) and keeps rolling backups. `ProjectBackups` finds those and deleted files, matches them to the project by id, and restores one. `ProjectPaths.ResolveInside` rejects paths that escape the project.
- **Tests:** `ProjectTests.SafeFile_*`, `ProjectTests.ProjectPaths_RejectEscapes`.

### Entity–component system (`Tessera.EntityComponentSystem`)
- **Purpose:** `GameObject` (entity) holds `Component`s; components hold serialized data and optional lifecycle behaviour (`OnStart/OnUpdate/OnDestroy`).
- **Design:** a classic entity–component model (like Unity/Godot nodes), not archetype ECS. It suits editors and visual scripting. A data-oriented storage layer can be added under it later without changing the file format.
- **Registry:** `ComponentRegistry` reflects `[ComponentInfo]`/`[Property]` metadata once. Serialization, validation, the inspector, `tessera components` and documentation all read the same metadata. Custom and plugin components therefore get JSON support, validation and an inspector with no extra code.
- **Property kinds:** Float, Int, Bool, String, Vector2, Vector3, Color, Asset (id), Entity (id), Enum.
- **Built-ins (Phase 1):** `Transform` (required, exactly one), `SpriteRenderer`, `Camera`.
- **Tests:** `ComponentRegistryTests`.

### Scenes (`Tessera.SceneManagement`)
- **Data:** `Scene` = id, name, dimension (2D/3D), ordered flat list of objects with `parent` ids. A flat list keeps diffs small and is easy for AI agents to edit, because nesting depth never changes when objects are re-parented.
- **API:** `CreateObject`, `Add`, `Remove` (removes descendants), `SetParent` (cycle-checked), `GetChildren`, `GetWorldMatrix`, `IsActiveInHierarchy`. `CameraMath` gives projection, sprite corners and draw order. Editor and runtime share it, so the scene view matches the game.

### Serialization (`Tessera.Serialization`)
- **Purpose:** read/write JSON for scenes, project settings and asset meta.
- **Rules:**
  - Loading never throws on bad data. Every problem becomes a `ValidationIssue` with a JSON path, and as much data as possible is still loaded.
  - Unknown keys are errors with "did you mean" hints.
  - Keys starting with `_` are comments.
  - Comments and trailing commas are accepted.
  - Output is deterministic: stable key order, vectors on one line, LF endings, trailing newline.
- **Versioning:** every document has `formatVersion`. `FormatMigrations` upgrades older documents step by step before reading and rejects newer ones.
  `NewerFiles` checks all files before a project is opened, so a project with a newer file is refused as a whole and nothing in it is written.
  **When to raise it:** when an older version would misread the file or play the game differently without saying so. Add a migration from the old
  number in the same change. A new block, component or field that an older version just doesn't know needs no new number: it is kept in the file,
  and `engineVersion` (the newest version that saved the project) makes the older editor say so.
- **Security:** files over 64 MB and nesting deeper than 64 levels are rejected. Ids are pattern-checked. Asset paths can't escape the project.

### Assets (`Tessera.AssetManagement`)
- **Data:** every file under `Assets/` has a sidecar `<file>.meta` holding its stable `id`, `type` and import settings. References use the id, so moving or renaming a file together with its `.meta` keeps them valid.
- **API:** `AssetDatabase.Refresh(issues, createMissingMeta)`, `Import(file, subfolder)`, `Get(id)`. Importers are a registry (`RegisterImporter`) that plugins can extend.
- **Detection:**
  - missing files (orphan meta)
  - files without meta
  - duplicate ids
  - type mismatches
  - references to missing assets
- **Caching:** the runtime `TextureCache` loads each texture once and remembers failures. The editor caches bitmaps.

### Projects (`Tessera.Projects`)
- `ProjectCreator.Create` makes the standard layout and a starter scene, and cleans up if it fails part-way.
- `ProjectLoader.Open` accepts a folder or a `.gameproj` file.
- `GameProject.SaveScene` / `SaveSettings` write atomically with backups to `.tessera/backups/`.
- `RecoveryStore` handles autosave and crash recovery of scenes in `.tessera/autosave/`; `DraftStore` does the same for block and C# scripts.
- `ProjectTemplates` holds the playable templates. Each is built from engine objects and block scripts, so it can't drift from the file format.
- `ProjectPackage` exports and imports `.frankpack` files ([ADR 0003](docs/decisions/0003-portable-packages-and-recovery.md)).
- **Tests:** `ProjectManagementTests`.

### Validation (`Tessera.Validation`)
- `ProjectValidator.Validate(path)` uses the same loaders as the runtime and never writes to disk.
- Issues carry a stable code (`TS1xxx`), file, JSON path, message and fix hint. The full list is in [docs/ai/VALIDATION_CODES.md](docs/ai/VALIDATION_CODES.md).

### Profiler (`Tessera.Debugging`)
- `FrameProfiler` is a service of the running game. `SceneRunner` tells it how long every component call took, `RenderQueue2D` the drawing of effects,
  `PhysicsWorld3D` each moving body, and `GameWindowHost` the drawing. It groups them by script, effect, object or component type.
- While it is off, the places that report only check that. It is on while the editor's Profiler tab is open.
- `ProfileChannel` is the line protocol: the editor sends `profile on` or `profile off`, and the game answers with `[profile] {json}` twice a second.
  `PlayController` passes that on to `ProfilerView`.
- **Tests:** `FrameProfilerTests`, `ProfilerEditorTests`.

### Rendering (`Tessera.Rendering`)
- `SpriteBatch` transforms quads on the CPU into a dynamic VBO (4096 quads per batch) and issues one draw call per texture change.
- `SceneRenderer2D` sorts sprites by layer, order, then hierarchy order, and draws through the primary camera.
- **Particles:** `ParticleSystem2D` compiles its effect file into a `ParticleProgram` and runs it in a pooled, fixed-step `ParticleSimulation`
  on the CPU. Particles become quads in the same `RenderQueue2D`, with a mixing mode, and those outside the view are skipped.
  Controls are worked out before compiling: `EffectControls` puts the values of an object or layer into a copy of the effect, so the
  simulation knows nothing about them. The Connect view (`Tessera.Editor/Effects/EffectPieces`) is made from the same file.
- **Text:** `TextRenderer` lays its text out with `TextLayout` and adds one sprite per letter to the same `RenderQueue2D`, so the game and
  the editor show the same thing. The letters come from a distance-field image, which stays sharp at any size. Text fixed to the screen
  is drawn last, in units where the screen is 10 high.
- `FrameCapture` saves a PNG for automated visual checks (`tessera run --screenshot`).
- OpenGL 3.3 core profile.

### Runtime (`Tessera.Runtime`)
- `GameLauncher.Prepare` validates the whole project before a window opens, so agents get errors and not a crash.
- `GameWindowHost` (Silk.NET/GLFW) runs the loop:
  - update and render
  - `GameSession` owns the running game. Between two frames it goes to another scene when `SceneChanger` was asked to: the old scene is shut
    down, the next one is read, checked and gets new physics worlds. If it has errors, the old scene goes on. Services that implement
    `ISceneService` belong to one scene and are made again; all others last for the whole game (`GameServices.ForNextScene`).
  - `SceneRunner` runs one scene and calls component lifecycle methods
  - pause/resume/stop commands on stdin
  - frame-time and memory stats (`FrameStats`)
- `NativeLibraries` works around Windows' 260-character path limit for native DLLs.
- `GameBuilder` packages engine and game data into a folder with a renamed host exe and a `game.manifest.json`.

### Editor (`Tessera.Editor`)
- **`EditorSession`:** active scene, selection, dirty tracking. All edits go through `Execute(description, action)`, which records a before/after `SceneSnapshot`. `SceneRecorder` (engine, `Serialization/`) takes them: snapshots share the text of every object that did not change, and going back only reads the objects that differ, so the others stay the same `GameObject`s in a new `Scene`. The result is always what writing and reading the whole scene gives; scenes with damaged parts are still handled as a whole. Undo and redo are always consistent, and rapid edits (typing) merge into one step; a drag is one batch. It holds the set of selected objects; `Selected` is the last one, for views that show a single object.
- **Copy and paste:** `ObjectClip` and `BlockClip` (engine) write and read what is on the clipboard, as marked text with the same checks as a project file. `MainWindow.Copying.cs` decides by the open workspace what Ctrl+C means, and runs copies and pastes one after another. Objects cut and pasted in the same scene get their ids back, so links to them still work.
- **`PlayController`:** launches the editor exe with `--run-game --scene-file <temp> --control-stdin`. The game runs in its own process, so a crash can't take the editor down, and unsaved edits can be played without touching scene files.
- **The tutorial** (`Tutorial/`) never changes a project. `FirstGameTutorial` is a list of steps, each a check of the project and a hint;
  the current step is the first one that isn't done, so undo, reopening and skipping ahead need no extra code. `MainWindow.Tutorial.cs` gathers
  the state a few times a second and turns a hint's spots into places in the window; `TutorialBar` and `TutorialHighlight` only draw.
  Having played, collected and exported can't be read from the project, so those are kept in the editor settings.
- **Drawings** (`Drawings/`, documents in `Tessera.Engine/Drawings`): the source of a picture and the picture itself are two files. The game knows only the
  picture, a normal sprite sheet, so it needs no code for shapes or layers. `DrawingRenderer` draws a costume the same way for canvas, live preview,
  thumbnails and the saved picture. See [docs/ai/DRAWINGS.md](docs/ai/DRAWINGS.md).
- **`HomeView`** only raises events; `MainWindow` does the work. Going Home keeps the project open.
- **`MainWindow.Workflow.cs`:** navigation rail, Advanced Mode, layouts, command palette, import and export, script drafts.
- **`Tokens`:** the only source of editor colors and fonts ([ADR 0004](docs/decisions/0004-design-tokens-and-modes.md)).
- **Panels:**
  - Hierarchy: tree, search, create menu, context menu, drag-and-drop re-parent.
  - Inspector: generated from registry metadata, with a color picker, asset and entity dropdowns.
  - Scene viewport: grid, sprites, camera frame, pan and zoom, box selection, and handles to move, rotate and resize. `TransformDrag` does the maths for the 2D and the 3D view.
  - Bottom panel: Console, Problems, Assets, Build Output.
- **Safety:**
  - autosave of scenes and scripts every 60 s to `.tessera/autosave/`
  - text still being typed in the Inspector is applied before saving, playing, building or closing
  - recovery prompt on open
  - unsaved-changes prompts
  - unhandled UI exceptions are logged and trigger an autosave instead of crashing

---

## 3D (Phase 5)

The engine-side code has no graphics dependency:
- **`Rendering3D`:**
  - `Mesh`, `MeshPrimitives`, `ModelImporter` (glTF/GLB/OBJ)
  - `Material` and `MaterialLibrary` (documents indexed as `AssetType.Material`), `MeshLibrary` (model cache)
  - `MeshRenderer` and `Light`
  - `RenderQueue3D`, which resolves meshes, materials and lights from a scene
  - `SoftwareRenderer3D`, a CPU rasterizer used by the editor view and the tests
- **`Physics3D`:** `PhysicsWorld3D` (AABB/sphere push-out solver, stepped by `SceneRunner` after 2D physics), bodies and
  colliders, `CharacterController3D`, `CameraFollow3D`. `ShapeGrid3D` finds the shapes near each other. It gives them in the order of the full
  list, so results are bit for bit those of comparing every pair.
- **Blocks for 3D:** `VisualScripting/BuiltIn3DBlocks.cs`. Shared maths (directions, moving in the world, walking as seen by the camera) is in
  `SceneManagement/Space3D.cs`, used by the blocks and the 3D components.

`Tessera.Rendering/Rendering3D/SceneRenderer3D` draws the same `RenderQueue3D` with OpenGL. It runs a shadow pass
(an orthographic light camera fitted to the queue's bounds) and then one forward pass in which equal mesh parts are drawn together, with up to 8
lights. `GameWindowHost` picks the 2D or 3D renderer from the scene's dimension. `GameLauncher.CreateServices` adds a
`PhysicsWorld3D` for 3D scenes and registers the material and mesh libraries as services.

## Text and fonts

`TextLayout` places letters of a `TextFont`: the built-in one (a picture made beforehand) or a `FileFont` (a .ttf or .otf file of the project). Both keep letters as distances to
their edge at 48 pixels, so one letter looks sharp at every size. A `FileFont` makes a letter when it is first shown and puts it into an atlas that grows; `Version` tells the game's
texture and the editor that it changed. `ProjectFonts` reads each file once. Font files are untrusted: `FontReader` and `CffOutlines` check every position and limit sizes, depth and steps.

## Speed: what is kept between frames

- `Scene.Changes` goes up when objects or components appear, disappear, move in the hierarchy or are switched on or off. `SceneRunner` makes its
  lists of components again only then, and has one list for each pass with only the components that do something in it. **Code that changes any of
  this in a new way must call `Scene.CountChange()`**, or the game won't notice.
- `SceneRunner.ComponentsMs` and `PhysicsMs` say what the last frame cost. F3 in a running game, and the end of `tessera run --frames`, show them with the drawing time.
- **2D bodies at rest sleep** (`Physics2D/PhysicsWorld2D.Sleep.cs`). Box2D decides when; this file wakes a body for everything Box2D can't see: a new place, speed, mass or gravity, a removed wall. **A new way to change a body must wake it too.**
- **"Nearest" and "every ... within"** ask `SceneManagement/NearbySearch.cs`. Tags that are asked for often get a grid; a transform that changes reports itself (`Transform`, `GameObject`), so answers are the same as looking at every object.
- **Equal 3D shapes are drawn together** (`Rendering3D/InstanceBatches.cs`): one draw call for each mesh part and picture, with place, turn and color for each object. See-through shapes are still drawn one by one, the farthest first.
- `SceneRenderer3D` leaves out what is outside the picture (`BoundingBox.CanBeSeen`). The shadow pass still draws everything, because an object outside the picture can throw a shadow into it.
- Code that runs for every object in every frame uses `for`, not `foreach`, over `Scene.Objects` and `GameObject.Components`: `foreach` over an interface makes garbage each time.
- **Running blocks give their memory back** (`VisualScripting/BlockMemory.cs`): the inputs of a block, and the parameters and variables of a custom block, are used again. **A built-in block must not keep its array of inputs after it has run**; blocks that others register get an array of their own. A vector lies in the `BlockValue` itself. A statement that doesn't wait needs no iterator (`CStmt.Start`), and a loop uses one for all its turns.
- The editor's hierarchy keeps its rows and changes only what differs (`HierarchyPanel.Arrange`). All rows share one menu that is filled when it opens.

Measurements and how to repeat them: [TESTING.md](TESTING.md), "Performance".

## C# scripting (Phase 4)

`Tessera.Scripting` (references the engine and Roslyn) compiles `Scripts/**/*.cs` into one in-memory assembly. The
pieces:

- **`ScriptCompiler`**
  - compiles against the .NET runtime and Tessera.Engine, with automatic global usings
  - reports Roslyn diagnostics as TS1901/TS1902 issues
  - caches the last result by source hash
- **`ScriptHost`** loads the assembly into a collectible `AssemblyLoadContext`; engine types come from the default
  context, so script types derive from the real `Component`. It then registers:
  - script components in `ComponentRegistry.Default`
  - `[Block]` methods, as `BlockDefinition`s built by `CodeBlocks`, in `BlockLibrary.Default`

  Unloading unregisters both, so the editor can reload scripts while it is open (`EditorSession.ReloadTypes`
  re-reads the scene with the new types).
- **`ScriptTrust`** is the per-user list of projects whose scripts may run. Compiling and validating never need trust;
  loading does, because loading runs project code.
- **`ScriptingModule.Initialize`** adds compilation to `ProjectValidator.Extensions`.

The core engine has no Roslyn dependency. `ScriptDeclarations` finds `[ComponentInfo("X")]` names by text search, so
`SceneSerializer` can keep unknown script components as `MissingComponent` placeholders, holding their raw JSON with
warning TS1907, instead of dropping them.

The same holds for everything a reader can't use: `KeptJson` carries wrong values, unknown fields and skipped entries of scenes, prefabs,
block scripts, project settings, controls, `.meta` files and materials, and the writers put them back at their place (`BlockNode.IsDamaged` for whole blocks). A value somebody changes
replaces the kept one. Games and copies never get them: `SceneSerializer.LeaveOutDamage`.

Runtime and builds:
- `GameLauncher.Prepare` compiles and loads scripts (trusted or `--trust-scripts`) before reading scenes.
- `GameBuilder` writes `game/GameScripts.dll`, and a packaged game loads that instead of compiling.

## Block programming (Phase 3; the original plan below)

The visual programming system is **entirely block-based** (Scratch-style). There is no node-graph or wire-based mode.

### Block-script IR

Each visual script is a JSON file `VisualScripts/<Name>.blocks.json` holding a tree, not a graph:

```jsonc
{
  "formatVersion": 1,
  "id": "player-controls",
  "name": "Player Controls",
  "variables": [ { "id": "health", "name": "Health", "type": "number", "scope": "object", "default": 100 } ],
  "functions": [
    { "id": "sword-attack", "name": "Perform Sword Attack",
      "params": [ { "name": "damage", "type": "number" } ], "returns": "none",
      "body": [ /* statements */ ] }
  ],
  "scripts": [              // independent stacks; each starts with a hat block
    { "id": "s1", "position": [40, 60], "collapsed": false,
      "hat": { "block": "events.onGameStart" },
      "body": [
        { "block": "variables.set", "inputs": { "variable": { "var": "health" }, "value": { "number": 100 } } },
        { "block": "logic.if",
          "inputs": { "condition": { "block": "input.keyPressed", "inputs": { "key": { "text": "Space" } } } },
          "branches": { "then": [ { "block": "movement.jump", "inputs": { "force": { "number": 8 } } } ] } }
      ] }
  ],
  "comments": [ { "id": "c1", "text": "Startup", "attachedTo": "s1", "position": [40, 20] } ]
}
```

- **Shapes:**
  - hat: event entry point
  - stack: statement
  - C-block: `branches` with named statement lists
  - boolean and reporter: expressions nested in `inputs`
  - function definition: in `functions`
- **Typing:** each block definition declares input types (number, text, boolean, object, vector, any). The validator checks types and slot compatibility, so a reporter can't go into a statement slot and a boolean slot can't take a number.
- **Block definitions** are data: id, category, color, shape, inputs, C# API binding, tooltip, generated-code template. Built-in blocks, custom blocks (user functions) and **code-backed blocks** (C# methods marked `[Block]`) all use the same definition model.
- **Execution:** the IR is compiled into an expression tree or delegate tree once per script load, not interpreted per block per frame. Loops and `wait` run as resumable coroutines owned by `SceneRunner`. Visual scripts then cost about the same as equivalent C# that calls the same APIs.
- **Block-only editor (2026-12-20):** the editor shows blocks only. C# in `Scripts/` is an extension layer (components and `[Block]` methods) with no editor; it is never converted to blocks.
- **Code view (engine only):** IR → readable C# (e.g. `void OnGameStart() { Health = 100; ... }`). C# is never auto-converted back to blocks. The editable text form is the block language ([CODE_MODE.md](docs/ai/CODE_MODE.md)): `BlockCode.Print` writes the document and `BlockCode.Parse` reads it back, taking ids and positions from the previous version. The document stays the only source of truth; the code is never saved in it. Unsupported code stays a code-backed component.
- **Interop:** C# can call visual functions through generated partial classes, and blocks can call `[Block]`-annotated C# methods. Both sides use the same engine API surface.
- **Editor:** a virtualized canvas that only builds visuals for blocks in view, with block search, zoom/pan, multi-select, copy/paste, undo (via `EditorSession`), collapsible stacks, comments, and error highlighting from the validator.

### C# scripting (Phase 4)
Roslyn compiles `Scripts/*.cs` in a separate process or `AssemblyLoadContext`. Scripts are untrusted input: a project
that contains scripts asks for explicit user consent before compiling or running them the first time.
