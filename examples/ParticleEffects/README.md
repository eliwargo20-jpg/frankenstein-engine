# ParticleEffects

A campfire with smoke and fireflies, plus two effects that blocks start.

```bash
tessera run examples/ParticleEffects
```

Space shows an explosion, M a magical explosion (made of several effects), and F turns the fire on and off.
The effects are in `Effects/`, the blocks in `VisualScripts/EffectsDemo.blocks.json`.

Automated check:

```bash
tessera run examples/ParticleEffects --frames 100 --input "Space@78-80; M@84-86" --screenshot shot.png
```
