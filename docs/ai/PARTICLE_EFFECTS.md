# Particle effects

An effect is a document, `Effects/<Name>.effect.json`. A `ParticleSystem2D` component plays it on an object, and VFX blocks control it.
Schema: [effect.schema.json](../schemas/effect.schema.json). Example: `examples/ParticleEffects`.

**In the editor:** the Effects workspace has the project's effects, 30 presets to copy, a live preview and a card for every module.
The same cards are in the Inspector of an object with a `ParticleSystem2D`, and a selected one plays in the scene view.
Files can also be written by hand. The node-based VFX Graph does not exist yet.

## Smallest effect
```json
{ "formatVersion": 1, "id": "fx-fire", "name": "Fire" }
```
Every module and setting that is left out has its default value. Play it from a scene:
```json
{ "id": "campfire.fx", "type": "ParticleSystem2D", "effect": "fx-fire" }
```
The component also has `playOnStart`, `rateFactor`, `sizeFactor`, `speedFactor`, `lifetimeFactor`, `tint`, `removeWhenDone`, `layer` and `order`.

## Modules
All are under `modules`. Each one except `main` and `look` has `enabled`.

| Key | What it does |
|---|---|
| `main` | Duration, loop, start values (lifetime, speed, size, rotation, color), gravity, space, most particles, seed |
| `emission` | Particles per second, per unit moved, and bursts |
| `shape` | Where particles appear and where they fly |
| `look` | Built-in picture or own image, sprite-sheet animation, mixing (alpha, additive, multiply), stretch, order |
| `color`, `size`, `rotation`, `velocity`, `force` | Changes over the lifetime; wind, magnet, turbulence, air resistance |
| `collision` | Hits scene colliders or a flat floor; bounce, friction, lost life, broadcast a message |
| `trail` | A ribbon behind every particle |
| `subEffects` | Other effects together with this one, or at birth, death or hit |

The schema explains every setting.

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

## Limits
- The simulation runs on the **CPU**. There is no GPU simulation.
- One effect has at most 20,000 particles. All effects of a game share one budget, so too many effects give fewer particles, not a freeze.
- Effects can start others at most 3 levels deep, and not in a circle (TS1685).
- A `seed` other than 0 gives the same picture every time.

## Unknown parts are kept
A module or setting that this version does not know gives a warning (TS1683) and is written back unchanged. An effect with an error is
not loaded, and its file is not touched.

## Blocks
The VFX category can play, stop, clear, pause, restart, burst and show an effect at a place; turn emission on and off; set rate, size,
speed, lifetime, color and position; wait until it is over; and read the particle count and whether it plays.
`tessera blocks --category VFX` lists them.

## The older `ParticleEmitter2D`
It keeps working, see [TILEMAPS_AND_PARTICLES.md](TILEMAPS_AND_PARTICLES.md). Use `ParticleSystem2D` for new effects.

## Validation
TS1680–TS1687, see [VALIDATION_CODES.md](VALIDATION_CODES.md).
