# Input

Game code reads input through `Game.Input` (`IInput`, namespace `Tessera.Input`). It offers raw device queries and
named **actions** (buttons such as "Jump") and **axes** (analog values such as "MoveX") defined in
`Settings/input.json`. Prefer actions and axes: they work with keyboard, mouse and gamepad, and players can rebind them.

```csharp
public override void OnUpdate(float dt)
{
    var input = Game?.Input;              // null in the editor: always guard
    if (input is null) return;
    var move = new Vector2(input.GetAxis("MoveX"), input.GetAxis("MoveY"));
    if (input.WasActionPressed("Jump")) Jump();
    if (input.IsActionDown("Fire")) Shoot();
    if (input.WasKeyPressed(Key.F5)) QuickSave();   // raw key
}
```

Rules:

- `IsXDown` is true while held. `WasXPressed` / `WasXReleased` are true only during the frame of the change.
  A tap that starts and ends inside one frame reports both pressed and released (and not down).
- Read one-frame events (`WasActionPressed`) in `OnUpdate`, not in `OnFixedUpdate`: a frame can run zero or several
  fixed steps.
- Action held = any binding held. Pressing a second binding while the first is held does not fire `WasActionPressed`
  again; the action is released when the last binding is released.
- Axis = keyboard (-1, 0 or +1) combined with the gamepad axis; the larger magnitude wins. Gamepad values inside the
  dead zone are 0, the rest is rescaled to 0..1. `invert` negates the result. Result is always in -1..1.
- Unknown action or axis names return `false` / `0` and log one warning per name (`input` category). They never throw.
- Names are case-insensitive (`"jump"` = `"Jump"`).
- Gamepads: actions and axes use any connected gamepad by default (`ActionInput.Gamepad = -1`). Raw queries take a
  gamepad index (0-3). Stick Y is positive **up**; triggers are 0..1.
- Mouse position is in window pixels with origin top-left; convert with `Game.ScreenToWorld(scene, pos)`.
  `MouseScroll` is this frame's wheel movement (positive = up).

## Settings/input.json

Optional. Without it the default map below is used. New projects get it written out.

```json
{
  "formatVersion": 1,
  "actions": {
    "Jump": { "keys": ["Space", "Z"], "mouseButtons": [], "gamepadButtons": ["A"] }
  },
  "axes": {
    "MoveX": { "negativeKeys": ["A", "Left"], "positiveKeys": ["D", "Right"], "gamepadAxis": "LeftX", "deadZone": 0.2, "invert": false }
  }
}
```

| Field | Type | Default | Notes |
|---|---|---|---|
| `formatVersion` | 1 | 1 | Missing → warning TS1008 |
| `actions.<Name>.keys` | key names | `[]` | max 32 per list |
| `actions.<Name>.mouseButtons` | `Left`, `Right`, `Middle` | `[]` | |
| `actions.<Name>.gamepadButtons` | gamepad button names | `[]` | |
| `axes.<Name>.negativeKeys` / `positiveKeys` | key names | `[]` | |
| `axes.<Name>.gamepadAxis` | gamepad axis name or `null` | `null` | |
| `axes.<Name>.deadZone` | number 0..0.95 | 0.2 | |
| `axes.<Name>.invert` | bool | false | |

Names: 1-64 letters, digits, `_`, `-`, `.`; at most 256 actions and 256 axes. Keys starting with `_` are ignored
(use them for notes). Schema: `docs/schemas/input.schema.json`. The engine writes the file deterministically (sorted
names, canonical spelling).

### Default map

| Name | Kind | Keyboard | Mouse | Gamepad |
|---|---|---|---|---|
| MoveX | axis | A / Left = −1, D / Right = +1 | | LeftX |
| MoveY | axis | S / Down = −1, W / Up = +1 | | LeftY (up = +1) |
| Jump | action | Space, Z | | A |
| Fire | action | J, X | Left | X |
| Dash | action | LeftShift, K | | B |
| Interact | action | E | | Y |
| Pause | action | Escape, P | | Start |

### Key names

`A`-`Z`, `D0`-`D9` (top-row digits), `F1`-`F12`, `Space`, `Enter`, `Escape`, `Tab`, `Backspace`, `Delete`, `Insert`,
`Home`, `End`, `PageUp`, `PageDown`, `Left`, `Right`, `Up`, `Down`, `LeftShift`, `RightShift`, `LeftControl`,
`RightControl`, `LeftAlt`, `RightAlt`, `Minus`, `Equal`, `LeftBracket`, `RightBracket`, `Semicolon`, `Apostrophe`,
`Comma`, `Period`, `Slash`, `Backslash`, `GraveAccent`, `Keypad0`-`Keypad9`.

Common mistakes get a "did you mean" hint: `Shift` → `LeftShift`, `Ctrl` → `LeftControl`, `Esc` → `Escape`,
`Return` → `Enter`, `1` → `D1`.

Gamepad buttons (Xbox names): `A`, `B`, `X`, `Y`, `LeftBumper`, `RightBumper`, `Back`, `Start`, `LeftStick`,
`RightStick`, `DPadUp`, `DPadDown`, `DPadLeft`, `DPadRight`.
Gamepad axes: `LeftX`, `LeftY`, `RightX`, `RightY`, `LeftTrigger`, `RightTrigger`.

### Validation codes (TS1501-TS1549)

| Code | Severity | Meaning |
|---|---|---|
| TS1501 | error | Unknown key name (hint suggests the closest) |
| TS1502 | error | Unknown mouse button |
| TS1503 | error | Unknown gamepad button |
| TS1504 | error | Unknown gamepad axis |
| TS1505 | error | Invalid action/axis name |
| TS1506 | error | Two actions (or two axes) whose names differ only in case |
| TS1507 | warning | Same binding twice in one list |
| TS1508 | warning | Key in both `negativeKeys` and `positiveKeys` |
| TS1509 | error | `deadZone` outside 0..0.95 |
| TS1510 | warning | Action/axis without any binding |
| TS1511 | error | Too many actions/axes/bindings (rest ignored) |
| TS1512 | error | input.json too large (> 1 MB) or unreadable; defaults used |
| TS1513 | error | Invalid simulated input script (`run --input`) |

Generic problems use the shared codes: TS1001 invalid JSON, TS1004 wrong type, TS1005 unknown field, TS1007 newer
format, TS1008 missing formatVersion. Every issue has file `Settings/input.json`, a JSON path such as
`actions.Jump.keys[1]` and a hint. Invalid entries are skipped; if the file is unusable (invalid JSON, newer format,
too large) the default map is used so the game still runs.

## Simulated input (automated runs)

`tessera run <project> --input "<script>"` plays scripted input, e.g. to test a level without a human:

```
Right@0-90; Space@20-24, 60; MouseLeft@30; GamepadA@100-110; GamepadLeftX=-1@120-180
```

- Entries are separated by `;` (or new lines). Each is `<input>@<frames>`.
- `<frames>`: a frame number (`30`) or an inclusive range (`0-90`); several separated by `,`. Frame 0 is the first
  frame of the game. Use `--frames <n>` to quit after the script.
- `<input>`: a key name (`Space`), `MouseLeft` / `MouseRight` / `MouseMiddle`, `Gamepad<Button>` (gamepad 0, e.g.
  `GamepadStart`), `Gamepad<Axis>=<value>` (e.g. `GamepadLeftY=1`, sticks −1..1 with Y up, triggers 0..1), or
  `MouseAt=<x>x<y>` (e.g. `MouseAt=900x200`): the mouse pointer in window pixels from the top-left corner. It stays
  there when the range ends.
  `MouseMove=<x>x<y>` (e.g. `MouseMove=10x0@30-60`): moves the mouse by so many pixels in every frame, to the right and down, for looking around in
  first-person games. While a script plays, movements of the real mouse don't count and the real pointer is never locked.
  `Type=<text>` types a text from that frame on, one character per frame (e.g. `Type=hello@30; Enter@40`), for "ask" boxes. The
  text can't contain `;` or `@`.
  Names are case-insensitive. Repeated inputs are merged.
- The input is pressed in the first frame of a range (so `WasPressed` fires) and released in the frame after it ends.
  Real devices keep working alongside the script.
- Errors name the entry and the problem, e.g.
  `Input script entry 2 ('Spcae@20'): unknown input 'Spcae'. Did you mean 'Space'? ...`

In C#: `SimulatedInputScript.TryParse(text, out var script, out var error)`, then `script.Apply(state, frame)` once per
frame before the game update (`state.NextFrame()` after it).

## Engine API (for tools and tests)

| Type | Purpose |
|---|---|
| `InputState` | Raw device state with edge detection. `SetKey`, `SetMouseButton`, `SetMousePosition`, `AddScroll`, `SetGamepadButton(pad, ...)`, `SetGamepadAxis(pad, ...)`, `DisconnectGamepad`, `ReleaseAll`, `NextFrame()` (end of frame). Implements the raw half of `IInput`. |
| `InputMap` | Actions/axes. `CreateDefault()`, `Serialize()`, `Deserialize(text, issues)`, `LoadForProject(root, issues)` (default when missing/unusable), `ValidateProject(root, issues)` (read-only), `SaveForProject(root, backupDir)`, `SetAction/SetAxis/RemoveAction/RemoveAxis/TryGetAction/TryGetAxis`, `FileRelativePath = "Settings/input.json"`. |
| `ActionInput` | `IInput` = `InputState` + `InputMap`. `Gamepad` (-1 any), `Map` (replaceable), `ApplyDeadZone(v, dz)`. |
| `SimulatedInputScript` | Parse/apply scripted input. |
| `InputNames` | Case-insensitive name parsing and "did you mean" suggestions. |
| `InputIssueCodes` | TS1501-TS1513. |
| `Tessera.Runtime.SilkInputAdapter` | Feeds an `InputState` from Silk.NET (keyboard/mouse events, gamepads polled). Host calls `BeginFrame()` before and `EndFrame()` after `SceneRunner.Update`. |

Headless test example:

```csharp
var state = new InputState();
var services = new GameServices(new ActionInput(state, InputMap.CreateDefault()));
var runner = new SceneRunner(scene, services);
state.SetKey(Key.Space, true);
runner.Update(1f / 60f);   // components see WasActionPressed("Jump") == true
state.NextFrame();
```
