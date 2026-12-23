# Crystal Yard

A small 3D game made only with blocks: 36 objects, 10 block scripts, 8 materials, no C#. Collect the five crystals.

| Do | With |
|---|---|
| Walk | W, A, S, D or the arrow keys |
| Jump | Space |
| Use the red button when you stand in front of it | E |
| Throw a ball to where the mouse points | Left click |
| Zoom | Mouse wheel |
| See the yard from above | M |

Two crystals take more than walking: the button moves the lift to the high wall, and the gate opens when the golden ball lies on the green goal.
Push it there, or hit it with balls.

## What it shows

| Script | Blocks to look at |
|---|---|
| Player | walk, jump, "is on the ground?", rays from the player and from the mouse, a copy with a speed of its own |
| View | camera follows, field of view, a second camera |
| Ball, Goal, Gate | 3D touches, mass, speed, messages |
| Button, Lift | 3D collisions, a message with a wait, a moving platform that carries the player |
| Crystal | turning, "when I touch", a variable of the whole game |
| Small Ball, Game | copies that remove themselves, text on the screen, a win |

```bash
tessera validate examples/CrystalYard
tessera run examples/CrystalYard
```

`CrystalYardTests` plays it with simulated keys and mouse until it is won, saves it, opens it again and wins again.
