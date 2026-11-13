# Known issues and limitations (v0.1.0)

## Phase 2 status
- **Editor tools only partly clicked through.** Tile painting, palette selection and stroke undo were tested by hand. The slice-settings panel, input-map and physics dialogs, create-menu presets and inspector Add buttons build and open but have not been exercised interactively.
- **Fast bodies without `continuous`** can still pass through other dynamic bodies when they move more than their own size per step. Set `continuous: true` on bullets.
- **Undo stores whole-scene snapshots.** Tile strokes now cost two snapshots instead of three per mouse move, but very large maps (over about 256 × 256) still make each undo step big.
- **Physics ignores rotation.** Colliders are axis-aligned boxes and circles; bodies don't rotate. There are no capsule colliders.
- **No audio.**

## Phase 5 status
- **Editor 3D view not clicked through.** Rendering, grid, markers, selection bounds and the gizmo were checked with `--render-scene` snapshots. Orbiting, picking and gizmo dragging build but have not been exercised by hand.
- **The editor's 3D view is software-rendered:** no textures, no shadows, per-vertex lighting. The game looks better. Very large meshes (hundreds of thousands of triangles) make the editor view slow.
- **No skeletal animation.** glTF skins, animations, morph targets and embedded textures are reported (TS2002) and skipped.
- **3D physics is simple:** axis-aligned boxes and spheres, no rotation, and every pair of shapes is checked every step (fine for hundreds of colliders, not thousands). Fast, thin objects can still tunnel.
- **Shadows** come from one directional light. The shadow map covers everything drawn, so very large scenes get blurry shadows. Point and spot lights cast none.
- **Only a move gizmo**, no rotate or scale gizmos (use the inspector). No 3D block categories yet.
- **Sprites in 3D scenes are not drawn.** Each scene is either 2D or 3D.

## Phase 4 status
- **Code workspace not clicked through.** Highlighting, error underlines, compiler messages and the trust banner were checked with `--render-code` snapshots. Typing, Save & Apply, New Script and the trust prompt shown when opening a project build but have not been exercised by hand.
- **No code completion or C# debugger** (breakpoints, stepping). Errors show while you type; completion and debugging are Phase 7.
- **Trust is all or nothing per project folder.** Moving a project to another folder asks again. There is no sandbox: trusted scripts can do anything Tessera can.
- **Unloading old script versions:** each Save & Apply loads a new assembly. Old ones are released when nothing references them, so memory can grow a little in a long session.
- **Built games include the Roslyn compiler DLLs** (about 15 MB), although they run precompiled scripts.
- **C# blocks cannot wait** (no coroutines) and accept only number, text, boolean and object inputs.

## Phase 3 status
- **Block editor interactions not yet clicked through.** Rendering, palette, error highlighting and the problems list were checked with `--render-blocks` snapshots. Dragging, snapping, inline editing, menus, undo and saving build but have not been exercised by hand.
- **No block-script delete or file rename from the editor.** Delete or rename the `.blocks.json` file in `VisualScripts/` while the editor is closed.
- **Dropdown for long lists** (key names) is a plain scrolling list without search.
- **Block undo is per script and separate from scene undo.** Ctrl+Z acts on whichever workspace is showing.

## By design
- **Animation / UI / Materials tabs** show what is planned (materials are edited as files for now; see docs/ai/3D.md) and in which phase. They don't contain placeholder editors.

## Limitations
- **Builds are framework-dependent:** they need the .NET 8 runtime installed. A build made from the editor also contains the editor's Avalonia DLLs (about 30 MB extra). CLI builds are smaller. Self-contained players come in Phase 8.
- **Panels** can be resized and shown/hidden (View menu), and sizes persist. They can't be docked or rearranged yet (Phase 6).
- **Undo** stores whole-scene snapshots. That's fine for scenes up to a few thousand objects; a command-based diff undo is planned before large-scene work.
- **Editor viewport** draws with Avalonia's 2D renderer, not the game's OpenGL renderer. Both use the same `CameraMath`, so layout matches, but texture filtering can differ slightly.
- **Only one scene is open at a time** in the editor. Scene switching is in File ▸ Open Scene.
- **Multi-selection** in the hierarchy and viewport isn't implemented yet.
- **Native DLL loading in long paths:** Windows can't load native DLLs from paths over 260 characters. `NativeLibraries` copies them to `%TEMP%\tessera-native` when needed. If that folder isn't writable, the window can't open.
- **User-local .NET installs:** apphost `.exe` files need `DOTNET_ROOT` set to the install folder (e.g. `%USERPROFILE%\.dotnet`).

## Bugs
- None open. Report issues with the output of `tessera validate --json` and the editor console.
