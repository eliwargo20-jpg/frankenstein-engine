# Block debugger

Find out what block scripts do while the game plays: pause right before a block runs, go on one block or one frame at a time,
and look at variables.

## In the editor

| What | How |
|---|---|
| Set or remove a breakpoint | Right-click a block → "Pause here when the game runs", or select it and press **F9**. A red dot marks it. |
| Play | **F5**. The game stops right before a block with a breakpoint runs. The editor comes to the front, shows the block (outlined in yellow, "Paused here") and opens the **Debugger** tab. |
| Next block | **F10**. Runs the block and pauses before the next block of the same script. It goes into custom blocks. |
| Next frame | **Shift+F10**. Runs one frame and pauses. At a breakpoint, it finishes the frame first. |
| Continue | **F8**, or the pause button (**F6**). |
| Stop | **Shift+F5**, also while paused at a block. The paused script just ends; nothing is reported as an error. |
| Remove all breakpoints | Right-click empty canvas → "Remove all breakpoints". |

While the game runs, the blocks running now are outlined in green. A block that fails (for example "More than 200000 blocks ran in
one frame") is outlined in red with the message, and is listed under "Blocks that failed". Click it there to see the block.

The **Debugger** tab shows:

- **Variables** of the object chosen in the list (or of the paused object): its own variables, then scene and game variables.
  Lists, dictionaries and vectors show as text.
- **Running scripts**: every running script stack, and whether it is waiting. Click one to see its block.
- **Blocks that failed**.

Breakpoints stay on their block when blocks are moved, deleted around them, undone or redone. They are not saved in the file.

## Engine

`Tessera.VisualScripting.BlockDebugger` (register it in `GameServices` before the scene starts). Without one, blocks run with no
checks. Every block sequence calls it before each statement. A breakpoint is a script id and a block path (`scripts[0].body[2]`,
`functions[1].body[0].branches.body[0]`), the same paths validation uses.

Pausing happens inside the frame: `WhilePaused` is called again and again on the game thread until `Continue` or `Step`; the
window host uses it to keep reading commands, handle window events and redraw the frozen scene. When it returns false (the game is
stopping), the paused script ends quietly.

## Protocol between editor and game

The editor runs the game as a separate process with `--control-stdin` and `--breakpoints-file <file>` (a JSON array of
`["scriptId", "path"]` pairs, read before the first frame). One command per line on standard input:

| Command | Meaning |
|---|---|
| `pause`, `resume`, `stop` | Pause, resume or close the game. |
| `frame` | While paused: run exactly one frame. |
| `debug-breakpoints [["id","path"], ...]` | Replace every breakpoint. Malformed entries are skipped. |
| `debug-continue` | Go on after a pause at a block. |
| `debug-step` | Run the paused block and pause before the next block of the same script stack. |
| `debug-watch <objectId>` | Report this object's variables (empty: none). |

The game writes lines `[debug] {json}` on standard output (other lines are the log):

| `type` | Fields |
|---|---|
| `paused` | `reason` (`breakpoint` or `step`), `object`, `objectName`, `script`, `scriptName`, `path`, `variables` |
| `resumed` | none |
| `threads` | `threads`: `object`, `objectName`, `script`, `stack`, `at` (last block run, or null), `waiting` |
| `watch` | `object`, `objectName`, `exists`, `variables` |
| `error` | `object`, `objectName`, `script`, `path`, `message` |

A variable is `name`, `scope` (`object`, `scene`, `global`), `kind` (`number`, `text`, `boolean`, `object`, `list`,
`dictionary`, `vector`, `none`) and `value` (text, at most 300 characters). `threads` and `watch` are sent at most 5 times a second
and only when they changed.

Try it without the editor:

```
tessera run <project> --control-stdin --breakpoints-file bp.json
```
