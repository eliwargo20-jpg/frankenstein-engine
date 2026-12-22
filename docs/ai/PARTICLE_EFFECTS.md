# Particle effects

An effect is a document, `Effects/<Name>.effect.json`. A `ParticleSystem2D` component plays it on an object, and VFX blocks control it.
Schema: [effect.schema.json](../schemas/effect.schema.json). Example: `examples/ParticleEffects`.

**In the editor:** the Effects workspace has the project's effects, 30 presets to copy, a live preview and a card for every module.
The same cards are in the Inspector of an object with a `ParticleSystem2D`, and a selected one plays in the scene view.
**Connect** shows an effect as pieces joined by wires. Files can also be written by hand.

## Smallest effect
```json
{ "formatVersion": 1, "id": "fx-fire", "name": "Fire" }
```
Every module and setting that is left out has its default value. Play it from a scene:
```json
{ "id": "campfire.fx", "type": "ParticleSystem2D", "effect": "fx-fire" }
```
The component also has `playOnStart`, `rateFactor`, `sizeFactor`, `speedFactor`, `lifetimeFactor`, `tint`, `removeWhenDone`, `layer`, `order`
and `controls` (see [Controls](#controls)).

## Modules
All are under `modules`. Each one except `whole`, `main` and `look` has `enabled`.

| Key | What it does |
|---|---|
| `whole` | Size, speed, amount, hue, color strength, brightness, opacity and tint of the effect **with everything it starts** |
| `main` | Duration, loop, start values (lifetime, speed, size, rotation, color), gravity, space, taking over the object's speed, most particles, seed |
| `emission` | Particles per second, per unit moved, and bursts |
| `shape` | Where particles appear and where they fly; circles, boxes, lines, cones, polygons, stars, spirals; at random or evenly in order |
| `look` | Built-in picture or own image, sprite-sheet animation, mixing (alpha, additive, screen, multiply), stretch, mirroring, shifted picture, glow, shadow or outline, order |
| `color`, `size`, `rotation`, `velocity`, `force` | Changes over the lifetime; flicker, pulse, size by speed, roll and wobble, speed limit, wind, magnet, whirl, turbulence, air resistance |
| `collision` | Hits scene colliders or a flat floor; bounce, rough surface, friction, lost life, broadcast a message |
| `trail` | A ribbon behind every particle, or one through all of them; waves, zigzag (lightning), soft edges, an image over its whole length, own mixing |
| `subEffects` | Other effects together with this one, at birth, death or hit, or left behind all the time (`WhileAlive`) |

The schema explains every setting. Every setting has a card in the editor, and a test checks that each one changes what is drawn.

## Finding and changing settings in the editor
- **Search settings** above the cards shows only what matches, such as "glow" or "bounce".
- **Drag the name of a number** left or right to change it (Shift: small steps). 100 pixels double it; a curve is scaled as a whole.
- **Right-click a name** to reset it, and use **⋯** on a card to copy its settings to the same card of another effect.
- Opening a layer keeps the whole effect playing while you change it. **In Whole Effect** switches that off, **Back** returns.

## Controls
A control is a number, color or switch that an effect shows to the outside. Settings are linked to it, so one control can change many of
them. All presets and makers come with **Color**, **Size** and **Speed**. **Add Color, Size and Speed** gives them to an older effect.
```json
"controls": [ { "id": "power", "name": "Power", "value": 1, "min": 0.1, "max": 5 } ],
"calculations": [ { "id": "sparks", "kind": "Multiply", "links": { "a": "power" }, "b": 3 } ],
"modules": {
  "main": { "links": { "size": "power" } },
  "force": { "enabled": true, "links": { "whirl": "sparks" } }
}
```
- `links` of a module, burst or calculation names the setting and the control or calculation it follows. The long form
  `{ "from": "color", "how": "Recolor" }` also says how: `Set` replaces the value, `Multiply` scales it (and keeps curves and random
  ranges), `Recolor` gives it another color but keeps light, dark and see-through parts. `enabled` of a module can be linked to a switch.
- `calculations` work out a value from others: Add, Subtract, Multiply, Divide, Smaller, Bigger, Between, Choose, MixColors, ChooseColor.
- **Every object has its own values:** `"controls": { "power": 2, "color": "#FF2020" }` on its `ParticleSystem2D`. What is not listed
  follows the effect. The Inspector shows them at the top of the component.
- An entry under `subEffects` can have `controls` too: a value, or `{ "from": "<id>" }` to follow a control of the outer effect.
- Blocks change them while the game runs, and particles that are already there stay. A new color or size of new particles shows only on
  particles made after the change.
- **Not linkable:** pictures, choices from a list, texts, positions with x and y, and whole numbers without a limit (such as a seed).
- At most 32 controls and 64 calculations.

## Connecting pieces
**Connect** in the Effects workspace opens a view below the preview. It edits the same effect as the cards; nothing is stored twice.
- Drag from a dot to a setting or a piece. Fitting pieces stay bright. Round dots are numbers, diamonds colors, squares switches, and
  triangles switch a piece on.
- Drop a wire on an empty place to make a new calculation, module or added effect there. Pull a wire off its end to remove it.
- Pulling the triangle wire off a module switches it off. It keeps its settings.
- The right-click menu does all of this without dragging. Arrow keys choose a piece, Ctrl+arrows move it, Enter shows its settings,
  Shift+F10 opens its menu, Delete removes it.
- `places` in the file remembers where pieces were put. It does not change the effect.

It arranges and connects the modules above. It is not a language for programming single particles.

## Values
A number setting can be a number, `{ "random": [0.5, 1.1] }`, a curve, or a random value between two curves. Curves have up to 32 keys
with smooth, straight or step shapes; gradients have up to 16 colors and 16 opacity stops.

## Makers (sliders)
"Make your own" in the Effects workspace lists Slash, Burst and Aura. A maker (`EffectMaker`, `EffectMakers.cs`) has a few simple settings
and builds a whole layered effect from them. The preview follows the sliders; **Add to Project** writes ordinary effect files, **Stack on …**
adds it as a layer. The files do not remember the maker, so an added effect is changed through its layers and cards, not the sliders.
The Magic Slash preset is the Slash maker with its start values. A new maker is one class: its `[EffectSetting]` properties become the
sliders (numbers need `Min` and `Max`), and it is listed in `EffectMaker.All`.

## Layers (stacking)
To play effects together, list them under `subEffects` with `when` set to `Together`:
```json
"subEffects": { "enabled": true, "effects": [
  { "when": "Together", "effect": "fx-smoke", "behind": true },
  { "when": "Together", "effect": "fx-sparks" }
] }
```
Effects with `behind` are drawn first, then the effect itself, then the others in list order. The editor shows them as the **Layers** card;
**Stack on …** and **Add Layer** add presets. A layer is an effect file of its own: changing it changes every effect that uses it.
A layer that does not loop plays once, when the whole effect starts.

An entry can also have `shown`, `delay`, `offset`, `turn`, `size`, `speed`, `hue` and `tint`. They change the layer only here, not its file. In the
editor they are the check box and **Adjust** in the Layers card. `whole` of the outer effect is applied on top of them.

## Limits
- The simulation runs on the **CPU**. There is no GPU simulation.
- Own shaders and materials do not exist. Pictures come from the built-in shapes or images, mixing from the four modes.
- Soft ribbon edges draw every ribbon six times. Glow and shadow each draw every particle once more.
- One effect has at most 20,000 particles. All effects of a game share one budget, so too many effects give fewer particles, not a freeze.
- Effects can start others at most 3 levels deep, and not in a circle (TS1685).
- A `seed` other than 0 gives the same picture every time.

## Unknown parts are kept
A module or setting that this version does not know gives a warning (TS1683) and is written back unchanged. An effect with an error is
not loaded, and its file is not touched.

## Blocks
The VFX category can play, stop, clear, pause, restart, burst and show an effect at a place; turn emission on and off; set rate, size,
speed, lifetime, color and position; set, change and read a control; show an effect with one control set (a red slash and a blue slash
from one design); wait until it is over; and read the particle count and whether it plays.
`tessera blocks --category VFX` lists them.

## The older `ParticleEmitter2D`
It keeps working, see [TILEMAPS_AND_PARTICLES.md](TILEMAPS_AND_PARTICLES.md). Use `ParticleSystem2D` for new effects.

## Validation
TS1680–TS1689, see [VALIDATION_CODES.md](VALIDATION_CODES.md).
