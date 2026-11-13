# HelloTessera

A small 2D scene written entirely by hand, with no editor, to show the format an AI agent produces:

- readable ids (`player`, `player.sprite`, `tex-hero`)
- pixel-art textures with `Point` filtering (`Assets/Sprites/*.png` + `.meta`)
- a parent object (`coins`) grouping child coins
- rotation, tint, `flipX`, translucency and sorting layers
- a playable character: `Rigidbody2D` + `BoxCollider2D` + `PlatformerController2D` on the player, box colliders on
  the ground and platforms, trigger circles on the coins, `CameraFollow2D` on the camera and a `Parallax2D` backdrop
- `Settings/input.json`: the input actions and axes (A/D or arrow keys move, Space jumps)

```bash
tessera validate examples/HelloTessera
```

```bash
tessera run examples/HelloTessera                   # play: A/D or arrows, Space; F2 shows colliders
```

Automated check (no keyboard needed): the same input, frame count and project always give the same picture.

```bash
tessera run examples/HelloTessera --frames 150 --input "Right@30-120; Space@60-80" --screenshot shot.png --debug-physics
```
