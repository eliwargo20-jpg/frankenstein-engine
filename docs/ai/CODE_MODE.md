# Code mode: block scripts as text

> **The editor no longer shows this text form (2026-12-20).** Games are made with blocks only. The text form stays in the engine for
> the command line (`tessera code`) and AI tools, and an unsaved text draft from an older editor comes back as blocks when it still
> reads as a program. Dictionaries are written like `var inventory = {"sword": 1, "coins": 50}`.

A block script can be edited as blocks or as code. Both are views of the same file, `VisualScripts/<Name>.blocks.json`
([VISUAL_SCRIPTING.md](VISUAL_SCRIPTING.md)). The code itself is never stored: it is printed from the blocks, and what you type is read
back into them. Anything the code can't say correctly is an error; nothing is dropped.

This is the engine's own small language. It is **not** C#, JavaScript or Python, and code in those languages can't become blocks.
C# belongs in `Scripts/` ([CSHARP_SCRIPTING.md](CSHARP_SCRIPTING.md)).

```blocks
script "Player"
description "Moves, jumps and counts coins."

var speed = 5
var bag = ["key", 3]
scene var score = 0

define walk(direction: number) {
    movement.moveBy(dx: direction * speed * 0.02, dy: 0)
}

when gameStarts {
    forever {
        // Left and right
        if input.keyHeld("Left") {
            walk(-1)
        } else if input.keyHeld("Right") {
            walk(1)
        }
        wait 0.02
    }
}

when message("coin") {
    score += 1
    if score >= 10 and speed != 0 {
        text.say("Found " & score & " coins!")
    }
}
```

## Parts of a script

| Code | Meaning |
|---|---|
| `script "Name"`, `description "..."` | Name and description |
| `var x = 0` | Variable of each object. `scene var` is shared by the scene, `global var` by the whole game. `shown` at the end (`var x = 0 shown`) shows it on the screen |
| `var bag = ["key", 3]` | List |
| `when gameStarts { }` | Event. Inputs go in brackets: `when keyPressed("Space") { }` |
| `define walk(direction: number, why) { }` | Custom block. Types are `number`, `text`, `boolean` and `any` (when left out) |
| `define double(n: number) returns number instant { }` | `returns` gives a value back, `instant` can't wait. `var` lines at its top are its own variables |
| `note "..."` | Note on the canvas. Inside an event it belongs to that event |
| `loose { }` | Blocks on the canvas without an event. They never run |

## Steps
One step per line.

| Code | Block |
|---|---|
| `if a { } else if b { } else { }` | If, if/else |
| `repeat 10 { }`, `repeat until a { }`, `forever { }` | Loops |
| `wait 1`, `wait until a` | Waiting |
| `stop`, `return`, `return x` | Stop this script, leave a custom block |
| `x = 1`, `x += 1`, `x -= 1` | Set and change a variable |
| `walk(1)` | Custom block |
| `movement.moveBy(dx: 1, dy: 0)` | Any other block, by its id |

Inputs can be given by name or in order; the editor writes the names when there are several. An input that is left out, or written `_`,
keeps its default. `tessera blocks` lists every block; its `--json` output has a `code` field with the way to write each one.

## Values

`1.5`, `"text"`, `true`, `false`, a variable or input name, and any block that gives a value: `movement.x()`.
Texts can contain `\"`, `\\`, `\n`, `\t` and `\u0041`.

Operators, from the loosest to the tightest: `or` · `and` · `not` · `==` `!=` `<` `>` `<=` `>=` · `&` (joins texts) · `+` `-` ·
`*` `/` `%` · `^`. Use `( )` to group. `!=`, `<=` and `>=` become a "not" block around "=", ">" and "<".

A name with spaces, or one that is a word of the language, goes between backquotes: `` `my score` += 1 ``.
A block or event with an unusual id can be written `@"its id"`.

## Comments
`// ...` before or after a step is the comment of that block. `/* ... */` in front of a value belongs to that value's block. A comment that
stands on its own becomes a note on the canvas.

## What the code doesn't show
Where blocks are on the canvas, which ones are collapsed and their ids. These are kept when the code is read: each part is matched with the blocks that were there
before, and new ones are placed below. Indentation and empty lines are not stored; switching views or **Format** writes the standard
layout.

## In the editor
**Blocks** and **Code** in the Logic workspace switch the view. Code mode has coloring, suggestions (Ctrl+Space), explanations when
pointing at a block, folding, search (Ctrl+F) and Format. Mistakes are underlined and listed with a way to fix them.

- The blocks follow the code as soon as it can be read. While it can't, they stay as they were, and the typed code is kept.
- You can't go back to blocks with unreadable code: correct it, or choose **Go back to the working code**.
- Saving while the code is unreadable saves the last working blocks, says so in the console and keeps the typed code open.
- Back in blocks, one undo takes back the whole visit to code mode.

## On the command line
```
tessera code <project> --script <id> --language blocks > player.txt
tessera code <project> --script <id> --from player.txt
```
The second command writes nothing if there are errors; it lists them with line and column. The previous file goes to the project's
backups. Both fail, or say so, rather than lose something that code can't show.

## Grammar
```
program    = { script | description | note | variable | define | event } ;
script     = "script" TEXT ;
description= "description" TEXT ;
note       = "note" TEXT ;
variable   = [ "scene" | "global" ] "var" NAME [ "=" ( constant | "[" [ constant { "," constant } ] "]" ) ] ;
constant   = [ "-" ] NUMBER | TEXT | "true" | "false" ;
define     = "define" NAME "(" [ param { "," param } ] ")" { "returns" type | "instant" } body ;
param      = NAME [ ":" type ] ;
type       = "number" | "text" | "boolean" | "any" | "none" ;
event      = ( "when" ( NAME | BLOCK ) [ inputs ] | "loose" ) body ;
body       = "{" { note | variable | step } "}" ;        (* variables: only first, in a define *)
step       = "if" value body { "else" "if" value body } [ "else" body ]
           | "repeat" [ "until" ] value body | "forever" body
           | "wait" [ "until" ] value | "stop" | "return" [ value ]
           | NAME ( "=" | "+=" | "-=" ) value
           | call { NAME body } ;                        (* branches of other blocks *)
call       = NAME inputs | BLOCK [ inputs ] ;
inputs     = "(" [ input { "," input } ] ")" ;
input      = [ NAME ":" ] value ;                        (* named ones after the others *)
value      = and { "or" and } ;
and        = not { "and" not } ;
not        = "not" not | compare ;
compare    = join [ ( "==" | "!=" | "<" | ">" | "<=" | ">=" ) join ] ;
join       = sum { "&" sum } ;
sum        = product { ( "+" | "-" ) product } ;
product    = power { ( "*" | "/" | "%" ) power } ;
power      = "-" power | primary [ "^" power ] ;
primary    = NUMBER | TEXT | "true" | "false" | "_" | NAME | call | "(" value ")" ;

NAME       = letter or "_", then letters, digits, "_" ; or any text between ` ` ;
BLOCK      = NAME "." NAME { "." NAME } ; or @"any text" ;
```
Every step, variable and event starts on its own line.

Code: `BlockCodeLexer`, `BlockCodeParser` and `BlockCodePrinter` in `src/Engine/Tessera.Engine/VisualScripting/`. Errors in the writing
are TS1822, code of another language is TS1823; after that the code goes through the same checks as blocks
([VALIDATION_CODES.md](VALIDATION_CODES.md)).
