# Hello3D

A small 3D courtyard written by hand (JSON scene and materials, a small glTF and an OBJ). It shows:

- **Primitives:** a Plane ground, Cube crates, Cylinder pillars and a pedestal, a Sphere, and a Capsule player.
- **Models:** `Assets/Models/crystal.obj` (with an MTL color) and `Assets/Models/ramp.gltf` (embedded buffer, its own material color).
- **Materials:** `Materials/*.material.json`: grass, stone, metallic gold, an emissive crystal.
- **Lights:** a shadow-casting directional sun, an ambient sky light and a cyan point light by the crystal.
- **Physics:** a stack of three crates and a bouncy gold ball (`Rigidbody3D` + box/sphere colliders); static colliders for the ground, pillars, pedestal and ramp.
- **Player and camera:** `CharacterController3D` on the player (WASD/arrows walk relative to the camera, Space jumps) and `CameraFollow3D` on the camera.

```bash
tessera validate examples/Hello3D
tessera run examples/Hello3D
tessera run examples/Hello3D --frames 150 --input "Up@10-80; Right@60-120; Space@70-75" --screenshot shot.png
```
