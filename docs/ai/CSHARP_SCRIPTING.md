# C# scripting

C# scripts are `.cs` files in `Scripts/` (subfolders allowed). Tessera compiles all of them together with Roslyn into
one assembly. A script can define:

- **components**: classes you add to objects like built-in components
- **C# blocks**: static methods that appear in the block palette
- plain helper classes used by either

Block scripts (`VisualScripts/*.blocks.json`) and C# work together. Blocks can call C# blocks, and C# can call a block
script's custom blocks, read and set its variables, and broadcast messages.

## Trust: C# scripts only run in trusted projects

C# scripts are programs. They have the same access to the computer as Tessera itself: files, network and other programs.
So Tessera **compiles** any project's scripts, which is safe and shows errors, but it **runs** them only when the project
is trusted:

| Where | How to trust |
|---|---|
| CLI, permanently | `tessera trust <project>` (undo: `tessera trust <project> --revoke`) |
| CLI, one run | `tessera run <project> --trust-scripts` |
| Editor | Answer "Trust and Run Scripts" when opening the project, or press "Trust this project…" in the Code workspace |

Projects created in the editor are trusted automatically. `tessera new` does not trust a project. Trust is stored per user
in `%APPDATA%/Tessera/trusted-projects.json`; the `TESSERA_TRUST_FILE` environment variable points it elsewhere.

When a project is not trusted, or its scripts don't compile:

- `tessera run` stops with **TS1903** (not trusted) or **TS1901** (compiler error).
- Scenes still load. Script components are kept unchanged as placeholders, with warning **TS1907**, so saving never loses their data.
- C# blocks inside block scripts are skipped, with warning **TS1801**.

A built game (`tessera build`) contains the scripts precompiled as `game/GameScripts.dll` and runs them without asking.
Whoever built the game chose to run them.

## Components

```csharp
[ComponentInfo("Bob", Category = "Gameplay", Description = "Moves the object up and down smoothly.")]
public class Bob : Component
{
    [Property("How far up and down it moves, in units.")]
    public float Height { get; set; } = 0.2f;

    [Property("Up-and-down cycles per second.")]
    public float Speed { get; set; } = 1f;

    private float _time;
    private Vector3 _start;

    public override void OnStart() => _start = GameObject!.Transform!.Position;

    public override void OnUpdate(float deltaTime)
    {
        _time += deltaTime;
        GameObject!.Transform!.Position = _start + new Vector3(0, MathF.Sin(_time * Speed * MathF.Tau) * Height, 0);
    }
}
```

In a scene file the component looks like any other one. Property names are camelCase:
`{ "type": "Bob", "id": "coin-1.bob", "height": 0.15, "speed": 1 }`.

Rules (each one breaks a script component when ignored):
- The class must be `public`, non-abstract, have a public parameterless constructor and `[ComponentInfo("Name")]`. The name
  must not clash with a built-in component (TS1906).
- Only properties marked `[Property("description")]` are saved. They need a public get/set and one of these types:
  `float`, `int`, `bool`, `string`, `Vector2`, `Vector3`, `Color`, `AssetRef`, `EntityRef`, enums or `int[]`.
- Lifecycle methods you can override: `OnStart`, `OnUpdate(float)`, `OnFixedUpdate(float)` (before each physics step),
  `OnLateUpdate(float)`, `OnDestroy`, `OnCollisionEnter2D/Exit2D(Collision2D)` and `OnTriggerEnter2D/Exit2D(Collision2D)`.
- `Game` (null in the editor) gives the services: `Game.Input`, `Game.Time`, `Game.Physics2D`, `Game.Assets`.
  `GameObject.Scene` is the scene, so you can call `Find`, `CreateObject` and `Objects`.

These namespaces are imported automatically, so no `using` lines are needed: `System`, `System.Collections.Generic`,
`System.Linq`, `System.Numerics`, `Tessera.Core`, `Tessera.Debugging` (`Log`), `Tessera.EntityComponentSystem`,
`Tessera.Input`, `Tessera.Physics2D`, `Tessera.SceneManagement`, `Tessera.Scripting` and `Tessera.VisualScripting`.

## C# blocks

```csharp
public static class CoinRules
{
    [Block("coin message for {coins}", Description = "The text shown when a coin is collected.")]
    public static string Message(float coins) => coins >= 3 ? "All coins!" : $"Coin {coins} of 3";

    [Block("celebrate {coins}")]
    public static void Celebrate(GameObject self, float coins) { /* ... */ }
}
```

- The block id is `code.<Class>.<Method>`, for example `code.CoinRules.Message`. `[Block(..., Id = "x")]` replaces the
  method part. These blocks are in the "C# Blocks" palette category.
- Every parameter appears in the label as `{name}`. Parameter types:

  | C# type | Block input |
  |---|---|
  | `float`, `double`, `int` | number |
  | `string` | text |
  | `bool` | true/false |
  | `GameObject` | object (a name or an object value) |

- A first parameter `GameObject self` receives the object running the block script. It is not an input.
- The return type sets the block's shape:

  | Return type | Block shape |
  |---|---|
  | `void` | stack block |
  | `bool` | boolean block |
  | number, `string` or `GameObject` | reporter block |

- An exception thrown by the method stops only the block script that called it. The error is logged.
- Invalid signatures are reported as TS1905 and the method is skipped.

Use them in a block script like any block:
`{ "block": "code.CoinRules.Message", "inputs": { "coins": { "var": "coins collected" } } }`.

## Calling block scripts from C#

```csharp
var blocks = GameObject!.GetComponent<VisualScript>()!;
double total = blocks.Call("add", 2, 3.5)?.AsNumber() ?? 0; // custom block that reports a value: runs now
blocks.Call("jump around");                                   // other custom blocks start like a script (may wait)
blocks.SetVariable("health", BlockValue.Number(80));
var hp = blocks.GetVariable("health").AsNumber();
blocks.Broadcast("level complete");                           // "when I receive" in every block script
```

## Commands

```
tessera compile <project> [--json]       compile only (never runs code): errors with file, line and column
tessera trust <project> [--revoke]
tessera run <project> --trust-scripts
tessera blocks --project <project>       include the C# blocks (trusted projects only)
FrankensteinEngine --render-code <project> --file Scripts/Bob.cs --out code.png    picture of the code view with errors
```

Compiler problems are **TS1901** (error) and **TS1902** (warning). Their location is written as `line N, column M`; in
`tessera compile --json` it is in `line` and `column`. The message starts with the C# code, e.g. `CS0103: The name
'Velocity' does not exist`. `tessera validate` reports them too.

## In the editor

The Code workspace lists `Scripts/`. It shows C# with syntax highlighting and checks your code as you type, drawing red
(error) and yellow (warning) underlines. Click a compiler message to jump to its line.

- **New Script** creates a component or blocks file from a template.
- **Save & Apply** (F7) saves, compiles and reloads the scripts. The scene, inspector and block palette update without
  reopening the project. If the scripts don't compile, the previous version stays loaded.
- The last entry in the file list, "(blocks) generated C#", shows the C# equivalent of the open block script (read-only).

## Example

`examples/ScriptedTessera` uses a `Bob` component on the coins and two C# blocks in `Coin.blocks.json`.
