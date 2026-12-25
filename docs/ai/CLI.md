# CLI reference: `tessera`

`<project>` = a project folder or its `.gameproj` file (defaults to the current directory).
Exit codes: `0` success · `1` validation/IO error · `2` usage error · `3` runtime error.

| Command | Description |
|---|---|
| `tessera new <Name> [--path <dir>] [--template <id>] [--json]` | Create `<dir>/<Name>/` from a template (default `starter`). Refuses non-empty folders. |
| `tessera templates [--json]` | Template ids: `blank`, `starter`, `platformer`, `top-down`, `arcade`, `puzzle`, `shooter`, `3d`. |
| `tessera pack <project> [--output <file>]` | Save the editable project as one `.frankpack` file (without `.tessera` and builds). |
| `tessera unpack <file> [--path <dir>]` | Import a package into a new folder. Never overwrites; adds a number to the name instead. C# scripts stay untrusted. |
| `tessera validate <project> [--json]` | Check every file without modifying anything. JSON: `{ valid, errors, warnings, scenes, objects, assets, issues[] }`. |
| `tessera inspect <project> [--json]` | Project summary: scenes, object tree with components and ids, assets with ids. |
| `tessera run <project> [--scene <id>] [--frames <n>] [--screenshot <png>]` | Validate, then open the game window. `--frames n` quits after n frames. `--screenshot` saves the last frame (after 30 frames unless `--frames` is set) and quits. |
| `tessera build <project> [--output <dir>]` | Validate, then package `Builds/<Name>/<Name>.exe` plus `game/` data. Only replaces folders that are previous Tessera builds. |
| `tessera import <file> [--project <dir>] [--folder <sub>] [--type <T>] [--json]` | Copy a file into `Assets/[sub]/`, create its `.meta`, print the asset id. Never overwrites existing files. |
| `tessera components [--json]` | Component types, properties, types, defaults, ranges and descriptions from the live registry. |
| `tessera blocks [--json] [--category <name>]` | Block catalog: ids, shapes, labels, typed inputs with defaults and options, branches, result types. |
| `tessera code <project> --script <id>` | The C# a block script corresponds to (read-only view). `--language blocks` prints the editable block code instead. |
| `tessera code <project> --script <id> --from <file>` | Read block code ([CODE_MODE.md](CODE_MODE.md)) into the script. With errors, lists them and writes nothing (exit code 1). |
| `tessera version` | Engine version. |

Advanced `run` options used by the editor: `--scene-file <file>` (play a scene file instead of the startup scene; with `--scene` the game starts there and uses the file when it goes to that scene),
`--control-stdin` (accept `pause`, `resume`, `frame` and `stop` lines on standard input, plus the block debugger commands in
[BLOCK_DEBUGGER.md](BLOCK_DEBUGGER.md)), `--breakpoints-file <file>` (block breakpoints to set before the first frame).

While a game runs, it prints `[info] stats: ...` lines every 5 seconds (fps, frame times, managed heap, sprites,
draw calls). F3 prints them on demand.

## Editor snapshot of a block script

```
FrankensteinEngine --render-blocks <project> --script <script-id> --out blocks.png
```

Opens the Visual Scripts workspace for one script, renders it (palette, canvas, error highlights, problems list) to a PNG and exits (exit code 0, or 1 when the project or script id is unknown). Use it to check how a script you wrote looks to a person. Needs a desktop session; it briefly shows a window.

## C# scripts

```
tessera compile <project> [--json]
tessera trust <project> [--revoke]
tessera run <project> --trust-scripts ...
tessera blocks --project <project>
```

- `compile` compiles `Scripts/**/*.cs` and prints the errors. It never runs project code. Exit code 1 means there are
  compile errors. The `--json` output has `success`, `files`, `components`, `trusted` and `issues` (`severity`, `code`,
  `file`, `line`, `column`, `message`, `hint`).
- `trust` lets this project's C# scripts run for the current user; `--revoke` takes that back. C# scripts have full
  access to the computer, so only trust code you wrote or reviewed.
- `run --trust-scripts` runs the scripts once without adding the project to the trusted list. Without trust, `run` stops
  with TS1903 when the project has scripts.
- `blocks --project` adds the project's `[Block]` methods (category "Extension Blocks") when the project is trusted.

See [CSHARP_SCRIPTING.md](CSHARP_SCRIPTING.md).

## Editor snapshots

```
FrankensteinEngine --render-scene <project> [--select "<object name or id>"] --out scene.png
FrankensteinEngine --render-blocks <project> [--script <id>] --out blocks.png
```

Draws one editor view of the project's startup scene to a PNG and exits. The 2D or 3D scene view shows the
selection and its gizmo when `--select` is given. Use it to check how the editor shows what you wrote; `tessera run
--screenshot` shows what the game shows.
