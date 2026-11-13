# Changelog

## Unreleased: Phase 2, 2D game development

### Added
- **Input:** keyboard, mouse and gamepad state with per-frame edges; named actions and axes in `Settings/input.json`; scripted input for automated runs (`tessera run --input`).
- **2D physics:** `Rigidbody2D` (dynamic, kinematic, static), `BoxCollider2D`, `CircleCollider2D`, triggers, collision and trigger callbacks, raycasts, overlap queries, grounded detection, moving-platform carry. Gravity and fixed timestep are project settings.
- **Sprite sheets and animation:** `slice` settings in texture `.meta`, `SpriteRenderer.frame`, animation clips in `Animations/*.anim.json`, `SpriteAnimator`.
- **Tilemaps and particles:** `Tilemap` with merged static colliders; pooled `ParticleEmitter2D`.
- **Gameplay components:** `PlatformerController2D`, `TopDownController2D`, `CameraFollow2D`, `Parallax2D`, `MovingPlatform2D`.
- **Runtime:** fixed-step loop (`OnFixedUpdate`, `OnLateUpdate`), deterministic scripted runs, collider overlay (F2 or `--debug-physics`).
- **Shared render queue:** the game renderer and the editor scene view draw sprites, tilemaps and particles from the same list.
- **Validation, schemas and docs** for every new format and component.
- **Tests:** 436 automated tests (was 61), including a CLI test that runs in a separate process.

### Changed
- `examples/HelloTessera` is now playable (A/D or arrows to move, Space to jump).

- **Editor tooling:**
  - collider outlines with a "Show All Colliders" toggle
  - tile painting with a palette (one undo step per stroke)
  - create-menu presets (Physics Box, Static Platform, Tilemap, Particle Emitter, Player)
  - texture import and slice settings with thumbnails
  - input-map and physics settings dialogs
  - inspector warnings with Add buttons
- **`examples/PlatformerDemo`:** an original platformer built only from files.

### Fixed (from the Phase 2 code review)
- **Animation clips in a fresh process:** `tessera validate` and `tessera run` rejected every animation clip reference, because the clip indexer was registered only after the project had opened.
- **Duplicate JSON keys:** files with a duplicate key crashed the validator and loaders. They are now reported as TS1010 with the path.
- **OnStart order:** components activated during a fixed step or physics callback got OnFixedUpdate before OnStart.
- **Physics:**
  - fast bodies skipped triggers
  - triggers on a child of a body missed static colliders
  - `continuous` bodies tunnelled through dynamic bodies
  - callback order depended on hash codes
- **Validation paths:** paths pointed at the wrong component when the loader skipped an entry.
- **Out-of-range values:**
  - overflowing gravity passed validation
  - a `.meta` could claim the AnimationClip type
  - frame counts could overflow
- **Rendering:** sprite-sheet frames bled into their neighbours under linear filtering.
- **Input:**
  - scripted axis input depended on entry order
  - the gamepad state was stale after focus loss
- **Editor:**
  - painting serialized the whole scene several times per mouse move
  - a lost pointer capture left paint mode stuck on
  - tinted textures previewed untinted
  - large tile arrays froze the inspector
  - Create > Tilemap picked a non-tileset texture
- **Missing hints:** several validation issues had no fix hint, and the Phase 2 codes were missing from VALIDATION_CODES.md.

## 0.1.0: Phase 1 Foundation (2026-11-11)

### Added
- **Engine core:**
  - entity–component model with a metadata registry and plugin registration
  - built-in `Transform`, `SpriteRenderer` and `Camera` components
- **Native project format:**
  - `.gameproj`, `*.scene.json` and `.meta`
  - stable ids
  - `formatVersion` with a migration pipeline
  - JSON schemas in `docs/schemas/`
- **Validation:** stable `TS1xxx` issue codes with file, JSON path and fix hint. The validator never modifies projects.
- **Safe saving:** atomic writes with rolling backups, autosave, crash recovery.
- **OpenGL 2D renderer:** batched sprites, textures (PNG/JPG/BMP/TGA), point/linear filtering, layers and ordering, PNG frame capture.
- **Runtime:**
  - validates before launch
  - game loop with component lifecycle
  - pause/resume/stop control over stdin
  - frame-time and memory statistics
  - long-path native DLL workaround
- **Build system:** packages a runnable game folder.
- **CLI `tessera`:** `new`, `validate`, `inspect`, `run` (with `--frames`, `--screenshot`), `build`, `import`, `components`. All support `--json` where relevant.
- **Avalonia editor:**
  - welcome screen with recent projects
  - hierarchy: search, create, context menu, drag-and-drop re-parenting
  - inspector generated from component metadata
  - 2D scene viewport: select, move gizmo, snapping, pan/zoom, camera frame
  - workspace tabs
  - Console, Problems, Assets and Build Output panels
  - play/pause/stop/restart in a separate process
  - undo/redo, project settings, persistent panel layout
- **Example project:** `examples/HelloTessera`.
- **Tests:** 61 automated tests (serialization, validation, projects, assets, plugins, recovery, runtime loading, build, CLI).
