# Known issues and limitations (v0.1.0)

## Phase 2 status
- **Editor tools only partly clicked through.** Tile painting, palette selection and stroke undo were tested by hand. The slice-settings panel, input-map and physics dialogs, create-menu presets and inspector Add buttons build and open but have not been exercised interactively.
- **Fast bodies without `continuous`** can still pass through other dynamic bodies when they move more than their own size per step. Set `continuous: true` on bullets.
- **Undo stores whole-scene snapshots.** Tile strokes now cost two snapshots instead of three per mouse move, but very large maps (over about 256 × 256) still make each undo step big.
- **Physics ignores rotation.** Colliders are axis-aligned boxes and circles; bodies don't rotate. There are no capsule colliders.
- **No audio.**

## By design
- **No custom gameplay logic yet.** Games are built from the built-in components. Block scripts and C# scripts arrive in Phases 3–4.
- **3D:** the 2D/3D toggle stores the scene's dimension. The 3D viewport and renderer are Phase 5; 3D scenes show the XY plane.
- **Visual Scripts / Code / Animation / UI / Materials tabs** show what is planned and in which phase. They don't contain placeholder editors.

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
