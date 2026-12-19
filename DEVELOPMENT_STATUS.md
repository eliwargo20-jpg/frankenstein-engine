# Development status

Updated 2026-12-18 · version 0.2.0 · phases follow the Frankenstein Engine specification.

| Phase | State | What is missing |
|---|---|---|
| 0 Architecture and planning | Done | |
| 1 Application shell | Done | Panels resize, hide and have presets, but can't be docked or detached |
| 2 Block editor | Mostly | **Lists.** Blockly is replaced by our own editor ([ADR 0001](docs/decisions/0001-extend-the-existing-engine.md)) |
| 3 Program runtime | Mostly | Lists |
| 4 Scene editor | Mostly | Multi-selection, rotate and scale gizmos |
| 5 Code mode | Partly | C# scripts work; two-way block and code editing does not exist |
| 6 2D engine | Mostly | On-screen text, rotating physics bodies |
| 7 Content tools | Started | Asset list only. No animation, UI or audio editors, no prefabs |
| 8 Debugging | Started | Console and problems list. No breakpoints, variable view or profiler |
| 9 Export | Started | Windows only, needs the .NET 8 runtime |
| 10 Polish and expansion | Started | 3D runtime and plugin components exist. No tutorials |

## Phase 1: where things are
| Feature | Location |
|---|---|
| Home screen | `src/Editor/Tessera.Editor/ProjectManager/HomeView.cs` |
| Navigation rail, modes, layouts, import and export, drafts | `src/Editor/Tessera.Editor/MainWindow/MainWindow.Workflow.cs` |
| Command palette | `src/Editor/Tessera.Editor/MainWindow/CommandPalette.cs` |
| Theme | `src/Editor/Tessera.Editor/Tokens.cs`, `App.axaml` |
| Templates, packages, drafts | `src/Engine/Tessera.Engine/Projects/` (`ProjectTemplates`, `ProjectPackage`, `DraftStore`) |

Templates: blank, starter, platformer, top-down, arcade, puzzle, shooter. RPG and visual novel templates wait for on-screen text.

## Next milestone
**Finish phases 2 and 3: lists and on-screen text.** Lists as variables with their blocks, validation and generated C#; a text
component plus "say" and "set text" blocks, so acceptance test 5 passes. Then two-way code mode (Phase 5).
