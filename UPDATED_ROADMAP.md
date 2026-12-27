# Roadmap after the audit

2026-12-22. Reliability comes before new features. The F numbers are explained in [PRIORITY_FIXES.md](PRIORITY_FIXES.md).
This replaces the phase table that was in [ROADMAP.md](ROADMAP.md); that file keeps the history.

A step is finished when its test is in the repository and it works in a real game project.

| Step | Work | Finished when |
|---|---|---|
| **1. Nothing gets lost** | F1 damaged parts are kept (**done**), F12 newer projects are recognized (**done**), F11 tests run on every push (**done**), F13 .NET 10 (**done**) | A damaged block and object survive a save |
| **2. Blocks work in 3D** (**done** 2026-12-23) | F2 collision and touch events, physics and camera blocks | The 3D entries in `BlockBehaviourTests` pass, except the turned ramp |
| **3. Big scenes** (**done** 2026-12-27) | F3 undo, opening and edits, F8 "nearest", F5 sleeping bodies, 3D shapes drawn together | Undo under 0.2 s with 1,000 objects; 1,000 boxes at rest cost almost nothing |
| **4. Everyday comfort** | F10 copy and paste, restoring a backup, deleting and renaming scripts, F9 smaller exports and messages for missing sounds (**all done**) | None of these needs a file manager |
| **5. A profiler** (**done** 2026-12-25) | What each script, effect and moving 3D body costs; physics as a whole, except in older 3D projects | Acceptance test 11 passes |
| **6. Sounds, tweens** (**done** 2026-12-25) | Audio tools, glide and tween blocks, own fonts, F7 faster loops | Each used in an example game (Crystal Yard, Crimson Circle with blocks) |
| **7. 3D that can be made** | F6 menu, template, materials, F4 physics (**all done** 2026-12-25) | A small 3D game made with blocks only (**done**: `examples/CrystalYard`), and one with a ramp and rolling things (**done** 2026-12-25: the template 3D Marble Run) |
| **8. Later** | Linux and macOS, skeletal animation (**done** 2026-12-26: animated models, holding things, animations on one body part, template 3D Robot Yard), finding a way around things (**done** 2026-12-26, without jumps and ladders), 3D levels and first-person games (**done** 2026-12-26: models that are solid as they look, mouse lock, see-through shapes, template 3D Ghost House), state machines, more lessons, plug-ins, phones | |

**Postponed on purpose:** docking panels, GPU particles, shaders, consoles, phones.

**Decisions to make along the way:**
- 3D physics: decided, Jitter2, on for new projects (step 7).
- Loops: decided, a project setting that is on for new projects (step 6).
