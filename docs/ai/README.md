# AI documentation

Start with [../../AI_DEVELOPMENT_GUIDE.md](../../AI_DEVELOPMENT_GUIDE.md).

| File | Contents |
|---|---|
| [PROJECT_FORMAT.md](PROJECT_FORMAT.md) | Every file, field, id rule and limit |
| [COMPONENTS.md](COMPONENTS.md) | Component definitions with types and defaults |
| [VISUAL_SCRIPTING.md](VISUAL_SCRIPTING.md) | Block scripts: file format, events, run semantics, validation codes |
| [UI.md](UI.md) | Buttons, bars, menus and other screen elements: placing, variables, blocks, UI Designer |
| [DRAWINGS.md](DRAWINGS.md) | The Draw page: drawings, costumes, their files and blocks |
| [CODE_MODE.md](CODE_MODE.md) | Block scripts as text: the block language, its grammar, reading it back |
| [BLOCK_DEBUGGER.md](BLOCK_DEBUGGER.md) | Block debugger: breakpoints, stepping, live variables, the editor–game protocol |
| [PREFABS.md](PREFABS.md) | Prefabs: reusable objects, copies, overrides, file format |
| [3D.md](3D.md) | 3D scenes: meshes, models, materials, lights, 3D physics, character controller |
| [NAVIGATION.md](NAVIGATION.md) | Characters that find their own way: blocks, `PathWalker`, what counts as solid, limits |
| [CSHARP_SCRIPTING.md](CSHARP_SCRIPTING.md) | C# scripts: components, `[Block]` methods, calling blocks from C#, trust |
| [CLI.md](CLI.md) | Commands, options, exit codes |
| [VALIDATION_CODES.md](VALIDATION_CODES.md) | Every validation code and its fix |
| [../schemas/](../schemas/) | JSON Schemas for every project file type |
| [../../API_DOCUMENTATION.md](../../API_DOCUMENTATION.md) | C# engine API |
| [../../examples/HelloTessera](../../examples/HelloTessera) | Working example project (hand-written, readable ids) |

`tessera blocks --json` lists every block. `tessera code <project> --script <id>` shows the C# generated from a block script, and with `--language blocks` its editable code.
