# Block scripting (Scratch-style)

Game logic without C#: block scripts live in `VisualScripts/<Name>.blocks.json` and run on objects through the
`VisualScript` component. Schema: [../schemas/blocks.schema.json](../schemas/blocks.schema.json). The full, live block
list (ids, inputs, types, defaults, dropdown options) is `tessera blocks --json`.

## Attach a script

```json
{ "type": "VisualScript", "id": "player.script", "script": "player-controls" }
```

`script` is the `id` inside the `.blocks.json` file. An object can have several `VisualScript` components, and one script
can run on many objects (each object gets its own `object` variables).

## File shape

```json
{
  "formatVersion": 1,
  "id": "player-controls",
  "name": "Player Controls",
  "variables": [
    { "name": "health", "default": 100 },
    { "name": "score", "scope": "scene", "default": 0 }
  ],
  "functions": [
    { "name": "Take Damage", "params": [ { "name": "amount", "type": "number" } ],
      "body": [ { "block": "variables.change", "inputs": { "variable": "health", "amount": { "block": "math.multiply", "inputs": { "a": { "param": "amount" }, "b": -1 } } } } ] }
  ],
  "scripts": [
    { "id": "start", "position": [40, 40],
      "event": { "block": "events.whenGameStarts" },
      "body": [
        { "block": "logic.forever", "branches": { "body": [
          { "block": "logic.if", "inputs": { "condition": { "block": "input.keyHeld", "inputs": { "key": "Right" } } },
            "branches": { "then": [ { "block": "movement.changeX", "inputs": { "dx": 0.1 } } ] } }
        ] } }
      ] }
  ]
}
```

- **Scripts** are independent stacks: one `event` hat plus a `body` of statements, run top to bottom.
- **Blocks** are `{ "block": "<id>", "inputs": { ... }, "branches": { ... } }`. C-blocks (`logic.if`, `logic.repeat`,
  `logic.forever`...) hold nested stacks in `branches` (`then`, `else`, `body`).
- **Input values** are one of:
  - a literal: `10`, `"hello"`, `true`
  - a variable: `{ "var": "health" }`
  - a custom-block parameter: `{ "param": "amount" }`
  - a nested value block: `{ "block": "math.add", "inputs": { "a": 1, "b": 2 } }`

  Missing inputs use the block's default.
- **Variables** (`scope`):
  - `object` (default): one value per object.
  - `scene`: shared by all scripts in the scene.
  - `global`: shared by the whole game, and kept when the game goes to another scene. The first scene that has it sets its start value.

  Names ignore case.
- **Showing a value:** `"show": true` on a variable, list or dictionary shows it in a box on the screen from the start of the game.
  `variables.show`, `variables.hide`, `lists.show`, `lists.hide`, `dictionaries.show` and `dictionaries.hide` switch it while the game
  runs. Local variables of a custom block can't be shown (TS1803). Copies start with their object variables hidden.
- **Lists** are variables whose `default` is an array: `{ "name": "bag", "default": ["key", 3] }`, or `[]` for an empty one.
  - List blocks name the list as plain text: `{ "block": "lists.add", "inputs": { "item": "coin", "list": "bag" } }`.
  - The first item is number 1. Reading an item that doesn't exist gives empty text; replacing or deleting one does nothing.
  - Items are numbers, texts or booleans. Lists don't nest: a list added to a list becomes one text.
  - Anywhere else a list is used as its text, so `{ "var": "bag" }` in a "say" block shows its items.
  - `variables.set` and `variables.change` don't accept a list (error TS1803). Use `lists.clear`, `lists.add` and `lists.replace`.
  - A list holds at most 200,000 items.
  - `lists.forEach` ("for each item in list") sets a plain variable to every item in turn and runs its `body` branch:
    `{ "block": "lists.forEach", "inputs": { "variable": "item", "list": "bag" }, "branches": { "body": [ ... ] } }`.
    It walks a copy of the list taken when it starts, so changing the list inside the loop can't make it skip items or never end.
    Like `repeat`, each turn waits one frame unless it is inside an instant custom block. `logic.stop` ends it.
- **Dictionaries** are variables whose `default` is an object: `{ "name": "inventory", "default": { "sword": 1, "coins": 50 } }`, or `{}`.
  - Dictionary blocks name the dictionary as plain text: `{ "block": "dictionaries.set", "inputs": { "key": "coins", "value": 75, "dictionary": "inventory" } }`.
  - Keys are text and ignore case ("Coins" and "coins" are one key); keys stay in the order they were added.
  - Reading a key that isn't there gives empty text. `dictionaries.change` treats a missing key as 0.
  - Values are numbers, texts or booleans. Dictionaries don't nest: a list or dictionary stored in one becomes text.
  - `dictionaries.keys` puts the keys into a list, so `lists.forEach` can visit every key.
  - `variables.set` and `variables.change` don't accept a dictionary (error TS1803). A dictionary holds at most 200,000 keys.
- **Vectors** are x, y, z values for positions, directions and speeds (z is 0 in 2D games).
  - Make one with `vectors.make`, or write it as text: `"3, 4"` or `"(3, 4, 0)"`. An object in a vector input means its position.
  - Blocks: `vectors.make`, `vectors.part` (x, y or z), `vectors.add`, `vectors.subtract`, `vectors.scale`, `vectors.length`,
    `vectors.normalize` (direction), `vectors.distance`, `vectors.angle`, `vectors.fromAngle`, `vectors.positionOf`,
    `vectors.myPosition`, `vectors.goTo` and `vectors.moveBy`.
  - A variable keeps a vector as a vector. A vector shows as text like `(3, 4)`.
  - A vector block in a number or true/false input, or a number block in a vector input, is an error (TS1803): take a number out with
    `vectors.part` or `vectors.length`.
- **Start values:** a `VisualScript` component can give the script's object variables other start values, so one script serves many objects:
  `{ "type": "VisualScript", "script": "enemy", "startValues": { "health": 50, "drops": ["coin", "heart"] } }`.
  Only variables with the scope `object`; anything else is the warning TS1824. Numbers, texts, true/false, flat lists and flat dictionaries.
- **Objects as values:** `objects.named`, `objects.me`, `objects.nearest`, `objects.touched`, `objects.lastCopy` and `events.messageSender` give an
  object that a variable or list can keep. Every object input takes one. "Exists?" is only true for objects that are switched on.
- **Custom blocks** (`functions`) take typed `params`.
  - Call one as a step with `{ "block": "functions.call", "function": "Take Damage", "inputs": { "amount": 5 } }`, or as a value when it has `"returns": "number" | "text" | "boolean" | "any"`.
  - `functions.return` ends it. `locals` are variables private to one call.
- **Comments**: `"comments": [{ "text": "...", "position": [x, y], "attachedTo": "<script id>" }]`, or a `"comment"` on any block.
- `position` and `collapsed` only affect the editor canvas.

## How scripts run

- **Waiting:** `logic.wait`, `logic.waitUntil`, `text.sayFor`, `text.thinkFor` and `input.ask` pause only this script; the game keeps running.
- **Loops:** `logic.repeat`, `logic.repeatUntil` and `logic.forever` take **one frame per repeat**, like Scratch. A `forever` loop that moves an object animates it smoothly.
  - With `"fastLoops": true` in the project file (new projects have it), `logic.repeat`, `logic.repeatUntil` and `lists.forEach` do all turns **at once** when they only work with variables, lists,
    dictionaries, vectors and maths. A `repeatUntil` must also change what it asks for. After 20,000 steps in a frame they go on in the next frame.
- **Finding a way:** `walking.walkTo` (`place`, `speed`, `then`), `walking.follow` (`object`, `speed`, `distance`), `walking.stop`, `walking.isWalking`, `walking.canReach`, `walking.wayLength`, `walking.whenArrived`, `walking.whenNoWay`. See [NAVIGATION.md](NAVIGATION.md).
- **First-person games:** `camera.firstPerson` (`object`, `height`), `input.lockMouse` (`what`: `lock` or `free`), `input.mouseLocked`, `input.mouseMove` (`direction`: `right` or `up`). See [3D.md](3D.md).
- **Changes over time:** `movement.glideTo` (`x`, `y`), `movement.glideToObject` (`object`), `motion3d.glideTo` (`x`, `y`, `z`), `transform.turnBy` and `transform.turnTo` (`degrees`), `motion3d.turnBy`,
  `transform.scaleTo` (`scale`), `graphics.fadeTo` (`percent`) and `graphics.colorTo` (`color`). Each also takes `seconds`, `easing` (`smoothly`, `evenly`, `speeding up`, `slowing down`,
  `past it and back`, `with a bounce`, `like a spring`) and `then` (`and wait` or `and go on`). A new change of the same kind replaces the old one. `movement.stopChanges` ends all; `movement.isChanging` asks.
- **Instant custom blocks:** custom blocks marked `"instant": true`, and every custom block that returns a value, run instantly: their loops don't wait between repeats. In exchange they cannot contain `wait` or `forever`, or call a custom block that waits (error TS1810).
- **Runaway protection:** a script that runs more than 200,000 blocks in one frame without waiting, or recurses more than 256 levels deep, is stopped with an error. The game keeps running.
- **Errors:** a runtime error stops only that script. The console shows the object, the script and the block's JSON path.
- **Re-triggering:** a script started by an event doesn't start a second copy while it is still running, except "when I receive" scripts, which restart.

## Events (hat blocks)

| Block | Starts when |
|---|---|
| `events.whenGameStarts` | the scene starts playing |
| `events.whenKeyPressed` (`key`) | the key is pressed (key names as in [INPUT.md](INPUT.md)) |
| `events.whenActionPressed` (`action`) | an input action from `Settings/input.json` is pressed |
| `events.whenCollision` (`tag`) | this object's solid collider starts touching an object with that tag (empty = any), in 2D and 3D |
| `events.whenTriggerEnter` (`tag`) | a trigger overlap with an object with that tag starts (pickups, hazards) |
| `events.whenMessage` (`message`) | any script runs `events.broadcast` with that message (case-insensitive), or sends it to this object with `events.send` |
| `ui.whenClicked`, `ui.whenChanged`, `ui.whenEntered` (`element`) | the player uses a screen element, see [UI.md](UI.md) |
| `events.whenCreatedAsCopy` | in a copy made by `scene.spawnCopy` (copies don't run "when game starts") |

`events.otherName` and `events.otherTag` report the object that caused a collision or touch event.
`events.broadcastValue` and `events.send` (`message`, `value`, `object`) give a message a value; inside "when I receive", `events.messageValue` and
`events.messageSender` read it.

## Many objects, tiles, camera and saving

- **Objects:** `objects.findAll`, `objects.findNear` (in the order of the scene, not by distance) and `objects.count` work with tags. `objects.getVariable`, `objects.setVariable` and
  `objects.changeVariable` reach the variables of another object, also of a copy that has just been made (`objects.lastCopy`) and of a switched-off one.
  A switched-off object is a handy template: its copies are switched on. `findAll` includes switched-off objects, `count` and `deleteAll` don't.
- **Tiles:** `tiles.*` read and change a `Tilemap` (columns and rows start at 0; -1 is empty). `tiles.wayTo` is the direction to walk to get around solid
  tiles, and `tiles.stepsTo` the distance; both share one search for all objects with the same target.
- **Costumes:** `costume.switch`, `costume.next`, `costume.previous` and `costume.current` choose the picture of a drawing or sprite sheet ([DRAWINGS.md](DRAWINGS.md)).
- **Camera:** `camera.shake`, `camera.setZoom`, `camera.follow`, `camera.goTo`, `camera.setLimits`. They change the camera that is in use, in 2D and 3D. The blocks for 3D are listed in [3D.md](3D.md).
- **Saving:** `saving.save`/`saving.load` (with a value to use when nothing is saved), and the same for lists and dictionaries. One file for each game, in
  `%LOCALAPPDATA%\Frankenstein Engine Games`, written at most once a second and at the end. `FRANKENSTEIN_SAVES` names another folder, for tests.
- **Game speed:** with `scene.setTimeScale` 0 the game stands still. `wait` blocks then don't end, but loops keep running, so menus still work.

## Several scenes

| Block | Inputs | |
|---|---|---|
| `scene.change` | `scene` | Starts another scene before the next frame |
| `scene.changeFade` | `scene`, `seconds` | Half the time to get dark, half to get bright again. The old scene goes on until it is dark |
| `scene.restart` | | Starts this scene from the beginning |
| `scene.current` | | Reports the scene's name |
| `scene.closeGame` | | Ends the game |

- `scene` is a scene's **name** (upper and lower case are the same) or id. An unknown name is the warning TS1825 and the block does nothing.
- **Sound:** `sound.play`, `sound.playAndWait`, `sound.playPitch` (`volume`, `pitch` in percent; 200 = an octave higher), `sound.stop`, `sound.isSoundPlaying`, `sound.playMusic` and `sound.stopMusic` (`seconds` to fade),
  `sound.setGroupVolume` and `sound.groupVolume` (`group`: `music`, `sound effects` or `whole game`; percent).
- `sound` is a sound's **file name**, with or without its ending, or its asset id. An unknown one is the warning TS1827 and nothing is played.
- They end their script, like `logic.stop`: no blocks go below them. Other scripts still finish the frame.
- `global` variables, saved values and the player's input stay. Object and scene variables, messages, physics, game speed and timer start again; sounds stop, but music of `sound.playMusic` goes on.
- `events.whenGameStarts` runs every time a scene starts. For something that happens once per game, check a `global` variable.
- Several wishes in one frame: the last one counts. A scene with errors is not started; the old one goes on and the console says why.

## Block categories

Events, Logic (if/else, loops, wait, and/or/not, comparisons), Movement, Transform, Physics, Input, 2D Graphics, Text,
Animation, VFX ([particle effects](PARTICLE_EFFECTS.md)), Sound, Variables, Lists, Dictionaries, Vectors, Objects, Camera, Tiles, Saving, Mathematics, Scene Management (spawn copy, delete, activate, game speed, timer, change and restart scenes, close the game), Functions
(custom blocks) and Debug (print). User Interface ([UI.md](UI.md)). Run `tessera blocks` to list them all.

Object inputs (e.g. `movement.goToObject`, `scene.setActive`) take an object's **name or id** as text.

## Showing text

- **Speech bubble:** `text.say` shows one above the object until it says something else (empty text removes it).
  `text.sayFor` shows it for some seconds and waits. `text.think` and `text.thinkFor` show a thought bubble. No component is needed.
- **Text in the scene:** add a `TextRenderer` component ([COMPONENTS.md](COMPONENTS.md)). `{name}` in its text shows a variable and
  follows it while the game runs, so a score display needs no blocks: `"Score: {score}"`.
- **Changing it:** `text.set`, `text.setSize` and `text.setColor` change this object's text; `text.setOf` another object's.
  `text.get` reads what an object shows. `graphics.show` and `graphics.hide` work on texts too.

## Asking the player

`input.ask` (`question`) opens a box at the bottom of the screen and waits until the player presses Enter; `input.answer` is what was
typed last, shared by the whole game. Several questions come one after the other. While a question is open, keys except Escape don't
reach the game's key blocks and actions.

## Graphic effects and colors

- `graphics.setEffect` and `graphics.changeEffect` (`effect`, `amount`): `color` (200 is a full turn), `fisheye`, `whirl` (degrees),
  `pixelate`, `mosaic`, `brightness` (-100 to 100) and `ghost` (100 is invisible). `graphics.clearEffects` turns all off. They need a
  `SpriteRenderer`, only change how it is drawn and are not saved with the scene. Copies start with the effects of the original.
- `graphics.isTouchingColor` (`color` as `"#RRGGBB"`): the sprite's picture is over that color of another sprite, a tilemap or the
  camera's background. It looks at pixels, so for walls and enemies colliders and tags are faster and more exact.

## Check and view

```
tessera validate <project>                     # all script errors with file, JSON path and hint (TS18xx)
tessera code <project> --script <id> --language blocks   # the script as editable block code
tessera code <project> --script <id> --from <file>       # block code back into the script
tessera code <project> --script <id>           # the C# the blocks correspond to (read-only view)
tessera run <project> --frames 120 --input "Right@0-60" --screenshot shot.png
```

Block scripts can be edited as blocks or in the block language: [CODE_MODE.md](CODE_MODE.md). The C# view is only generated; C# is
not converted into blocks.

## Validation codes

TS1801 unknown block · TS1802 block in the wrong kind of slot · TS1803 type mismatch · TS1804 unknown input ·
TS1805 unknown variable · TS1806 unknown custom block · TS1807 unknown parameter · TS1808 duplicate name ·
TS1809 return/parameter outside a custom block · TS1810 waiting inside an instant custom block · TS1811 script without an event ·
TS1812 unknown branch · TS1813 invalid dropdown value · TS1814 file too large / too deep · TS1815 misnamed file ·
TS1816 unreachable blocks after stop/return/delete · TS1817 event input is not a plain value · TS1818 invalid name ·
TS1819 duplicate script id · TS1820 file unreadable · TS1821 custom block used as a value but returns nothing ·
TS1822 block code can't be read · TS1823 code of another language ·
TS1824 start value that fits no variable · TS1825 unknown scene name · TS1826 damaged block, kept as it is · TS1827 unknown or unplayable sound.

Example scripts: `examples/HelloTessera/VisualScripts/` (coin pickup with a scene variable, enemy patrol with a custom
block).

## Editor

The Visual Scripts workspace edits these files: drag blocks from the palette, snap them under other blocks or into C-block slots, drop value blocks into inputs, and drop anything on the palette to delete it. Blocks with errors are outlined in red and listed under the canvas. To see a script as the editor shows it: `FrankensteinEngine --render-blocks <project> --script <id> --out file.png`.

While the game plays, blocks that run now are outlined in green, the block the game is paused at in yellow, and blocks that failed
in red with the message. Right-click a block → "Pause here" (or F9) sets a breakpoint. See [BLOCK_DEBUGGER.md](BLOCK_DEBUGGER.md).
