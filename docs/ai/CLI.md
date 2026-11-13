# CLI reference: `tessera`

`<project>` = a project folder or its `.gameproj` file (defaults to the current directory).
Exit codes: `0` success · `1` validation/IO error · `2` usage error · `3` runtime error.

| Command | Description |
|---|---|
| `tessera new <Name> [--path <dir>] [--json]` | Create `<dir>/<Name>/` with standard folders, project file and a starter scene. Refuses non-empty folders. |
| `tessera validate <project> [--json]` | Check every file without modifying anything. JSON: `{ valid, errors, warnings, scenes, objects, assets, issues[] }`. |
| `tessera inspect <project> [--json]` | Project summary: scenes, object tree with components and ids, assets with ids. |
| `tessera run <project> [--scene <id>] [--frames <n>] [--screenshot <png>]` | Validate, then open the game window. `--frames n` quits after n frames. `--screenshot` saves the last frame (after 30 frames unless `--frames` is set) and quits. |
| `tessera build <project> [--output <dir>]` | Validate, then package `Builds/<Name>/<Name>.exe` plus `game/` data. Only replaces folders that are previous Tessera builds. |
| `tessera import <file> [--project <dir>] [--folder <sub>] [--type <T>] [--json]` | Copy a file into `Assets/[sub]/`, create its `.meta`, print the asset id. Never overwrites existing files. |
| `tessera components [--json]` | Component types, properties, types, defaults, ranges and descriptions from the live registry. |
| `tessera version` | Engine version. |

Advanced `run` options used by the editor: `--scene-file <file>` (play a scene file instead of the startup scene),
`--control-stdin` (accept `pause`, `resume`, `stop` lines on standard input).

While a game runs, it prints `[info] stats: ...` lines every 5 seconds (fps, frame times, managed heap, sprites,
draw calls). F3 prints them on demand.
