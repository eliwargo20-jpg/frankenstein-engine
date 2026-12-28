# Known issues and limitations (v0.23.0)

## Phase 1 (application shell)
- **Not every editor window has an automated test.** 289 tests cover the editor; the slice, input map and physics windows have none. See [TESTING.md](TESTING.md).
- **What only a person can judge or do** was not checked by the tests of the real window: the picture inside a running game window (its content was checked with `tessera run --screenshot`), sound, a gamepad, pen pressure, and dragging files in from the Explorer.
- **Panels can't be docked or detached.** They resize, hide and have three layout presets.
- **Samples need an `examples` folder.** The installer brings one; a folder made with `dotnet publish` alone doesn't, so the section is hidden there.
- **JetBrains Mono is not bundled.** Without it, code uses Cascadia Mono or Consolas.
- **Recovery of C# scripts** is built and its storage is tested, but it has not been clicked through in the editor.
- **The tutorial** is one game, in English only. It follows its own way of building the blocks: another solution that also works can leave a step
  unfinished. Its frames don't point inside open menus and windows, such as the "+" list or the New Project window; the text says what to choose there.
- **The program icon's source and license** are not recorded; see [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md).

## Crimson Circle (example game)
- **Balance** was tuned with a simple bot and short runs by hand, not with many players.
- **Debug builds** of the player reach only about 20 to 30 frames per second; release builds 60 on the same laptop with integrated graphics.
- **A saved run** keeps map, player, weapons, enemies and items, but not shots, zones and status effects such as burning.
- **No music**, and no gamepad aiming: the gamepad walks and fires, the mouse aims.

## Crimson Circle made with blocks
- **A saved run** doesn't keep enemies or things on the ground. The C# version's menus need the mouse, except for the three cards; the one made with blocks also takes keys and a gamepad.
- **Balance** was compared with the C# version in short runs with a bot, not played for hours.

## Blocks for many objects
- **No structures, enums or color type.** Colors are texts such as `#FF7A2A`; dictionaries and lists don't nest.
- **Custom blocks still belong to one script.** Scripts share work through messages and variables of other objects.
- **Changing scenes** stops all sounds except the music of the block "play music", and takes no objects along: use game variables for what the next scene needs to know.
  Scenes are read when the game goes to them, without a loading screen, so a very large one can make the picture stand still for a moment.
- **Projects with the new 3D blocks need 0.10.0.** Version 0.9.2 reports errors for them. The files are not changed.
- **Projects with the scene blocks need 0.9.0.** Version 0.8.0 reports errors for them. The files are not changed.
- **Projects with keyboard and gamepad menus need 0.7.0.** Version 0.6.0 reports errors for them. The files are not changed.
- **Projects with start values or the new blocks need 0.6.0.** Version 0.5.0 reports errors for them. The files are not changed.
- **Hundreds of objects with long scripts** cost time: about 340 enemies of Crimson Circle took 10 ms per frame on a laptop (measured in 0.6.0). Short scripts are cheap: a scene of 5,000 objects with 1,000 scripts takes 4 ms.

## Assets and prefabs
- **No prefabs inside prefabs.** A copy inside a prefab is saved as ordinary objects.
- **Other scenes change when opened.** Applying to a prefab updates the open scene at once; other scenes are updated when they are opened, run or checked.
- **Undo after renaming, duplicating or deleting an asset** is not possible from the editor's undo. Deleted assets go to `.tessera/trash/` and can be moved back by hand.
- **"Used by"** finds uses in scenes, prefabs, effects, clips, block scripts and settings, not in C# scripts that load assets by name.
- **Dragging a prefab** works into the 2D scene view only. In 3D, use **Place in Scene**.
- **No folders** in the asset browser: it lists every asset with its folder and can search by folder name.

## Drawings
- **Not made yet:** clip masks and layer masks, rulers and guides you place yourself (moved shapes do snap to the canvas and to other shapes), own color palettes, brush pictures and pen pressure, export as
  animated GIF or of a single layer, and saving several arrangements of the page (it remembers one).
- **One origin for all costumes** of a drawing, and one size.
- **Durations of single frames, ping-pong and events** are in the Animation workspace, not on the Draw page. The preview there plays all costumes at one speed.
- **Text uses the fonts of your computer.** The game shows the picture, so it looks the same for players, but another computer without the font shows
  the text differently when the drawing is opened and saved there. "Turn into shape" avoids that.
- **Pixels to shapes** suits simple pictures with few colors. Photos give very many shapes.
- **SVG import** leaves out filters, masks, clip paths, patterns, style sheets (`<style>`) and pictures inside; the page says so.
- **Deleting a drawing** can't be undone with Ctrl+Z. File > Restore a Backup brings it back, and the picture stays.
- **Projects with costume blocks need 0.8.0.** Version 0.7.0 reports errors for them. The files are not changed.

## Particle effects
- **The scene view plays only selected effects**, and their particles don't hit other objects there. Press Play to see that.
- **Very heavy effects** run slower in the editor, and on computers without a graphics card only a part of their particles is drawn there. The preview says so, the scene view doesn't. Games draw all of them.
- **Removing a layer** keeps its effect in the project, so unused copies of presets can pile up. Delete them in the Effects list.
- **Deleting an effect** can't be undone with Ctrl+Z; File > Restore a Backup brings it back. Only the open scene is checked for objects that use it.
- **"Change to Particle System"** does not change blocks or scripts that use the old emitter.
- **CPU only.** There is no GPU simulation.
- **Connect works with modules, not single particles.** Pieces are the modules, controls, calculations and added effects. There are no pieces that program what one particle does, as in other engines' VFX graphs.
- **Some settings can't follow a control:** pictures, choices from a list, texts, x/y positions and whole numbers without a limit.
- **Changing a color or size while playing** can show only on new particles when the setting is a start value. Particles that are already there keep theirs.
- **Effects made before 0.5.0** have no controls until you press "Add Color, Size and Speed".
- **Projects with controls need 0.5.0.** Version 0.4.0 keeps controls inside effect files but ignores them, and it reports errors and does not run a game whose objects have their own control values or whose scripts use the new blocks. The files are not changed.
- **Overlapping additive particles** can lose their color and turn yellow or white in the middle, because the picture has no HDR.

## Lists and text
- **Fonts.** The built-in font has Latin, Greek and Cyrillic letters and common symbols. For others, import a font that has them. Letters stand one after the other: no kerning, no joined
  letters and no writing from right to left, so Arabic and Hebrew don't work. Color emoji fonts and variable .otf fonts can't be used; a variable .ttf shows its normal weight.
- **Text in 3D scenes** always faces the camera, keeps its size on screen and is drawn over objects in front of it.
- **"Make a List" splits the first items at commas,** so an item can't contain one there. Adding it with a block, or in the file, works.
- **Renaming a variable changes `{name}` only in the texts of the open scene** and in "set text" blocks. Other scenes, prefabs and C# scripts keep the old name.
- **Renaming in several scripts makes one undo step in each script,** plus one in the scene when texts changed.
- **Copies don't show their object variables on the screen** unless they run a "show variable" block. The boxes can't be moved.

## Scratch blocks: differences from Scratch
- **"Touching color" samples up to 48 × 48 points of the sprite,** so it can miss very small spots of color. It sees sprites, tilemaps and the
  camera's background, not particles or texts, and ignores the shape changes of fisheye, whirl, pixelate and mosaic.
- **Fisheye, whirl, pixelate and mosaic need a sprite with a picture.** A sprite with color or shape effects is a draw call of its own.
- **"Ask" types what the keyboard sends as characters.** Input methods that compose characters (Chinese, Japanese, Korean) and gamepads can't type an answer.

## Phase 2 status
- **Editor tools only partly clicked through.** Tile painting, palette selection and stroke undo were tested by hand. The slice-settings panel, input-map and physics dialogs, create-menu presets and inspector Add buttons build and open but have not been exercised interactively.
- **Fast bodies without `continuous`** can still pass through other dynamic bodies when they move more than their own size per step. Set `continuous: true` on bullets.
- **Undo stores whole-scene snapshots.** Tile strokes now cost two snapshots instead of three per mouse move, but very large maps (over about 256 × 256) still make each undo step big.
- **2D physics: tilemaps stay upright and have no slopes** (use a PolygonCollider2D for a slope). Only upright static boxes are merged into the smooth ground outline; turned boxes, capsules, polygons and one-way platforms are separate shapes, so a body can catch slightly where one meets the ground (a capsule player rides over these seams). A polygon has at most 256 corners and must not cross itself (TS1566). Like any surface, a one-way platform lets a fast faller sink about 0.15 units into it for a frame or two before pushing it out. Turned static boxes are not merged into the smooth ground outline, so a body can catch slightly where a turned box meets an upright one. A joint pinned to a static object stays where it was made if a script later moves that object.
- **Audio** plays `.wav` and `.ogg`. `.mp3` and `.flac` do not play: importing them is refused, and a project that already has them gets a warning.
  When the name of a sound is worked out while the game runs, renaming the sound file doesn't change it. The sound window edits one sound at a time: no mixing of tracks and no recording.

## Phase 5 status
- **Editor 3D view not clicked through.** Picking, box selection and the handles are tested with a simulated mouse, the rest with `--render-scene` snapshots. Orbiting has not been exercised by hand.
- **The editor's 3D view has no shadows,** and calculates light at the corners of a shape, so highlights on large flat surfaces can differ from the game. The material window has no shadows either. Very large meshes (hundreds of thousands of triangles) make the editor view slow.
- **The Animation workspace makes frame animations only.** There are no state machines or bones, and all frames of an animation come from one picture: separate pictures can be put together on the Draw page.
- **Backups keep 10 versions of each file name.** Two files with the same name in different folders share those ten. Older copies of pictures with the same name can't be told apart, so the restore window leaves them out and says how many.
- **Restoring keeps today's name** of a scene, script or effect, because blocks find them by name. Deleting and restoring are not part of undo; restore the other version to go back.
- **Cutting a picture is not part of undo.** It changes the picture's `.meta` file at once (the old one goes to the backup folder). The question before cutting names animations and objects of the open scene; other scenes are not checked.
- **Animated 3D models have limits.** Shape keys (often used for faces) are skipped with a message, and so are bumps and shine pictures. An animation can't send events in the middle, and the feet and hands don't reach for things by themselves. A walk in the file doesn't move the object; use the walk blocks. Animations are made in another program, such as Blender.
- **Models were tested with 10 free files from other places** (two game characters with 76 animations each and the official glTF samples), not with files from every program. If one looks wrong, its import messages in the Console tab help to find out why.
- **Only models with animations have body parts** to attach things to. For others, use the object's position inside its parent.
- **Animations on one body part always play at normal speed.** The animator's Speed only counts for the whole body.
- **The preview of an animation plays in the scene view.** In very big scenes it shows fewer pictures per second, so that the editor still answers.
- **Projects that attach things to body parts, hide model parts or play an animation on one body part need 0.20.0.** That includes new projects from the template 3D Robot Yard. Other animated 3D models need 0.19.0. Older versions report errors for them. The files are not changed.
- **Finding a way has limits.** Characters don't jump, climb ladders or drop from an edge on their way, and they don't plan around each other. Openings should be about a fifth wider than the character. 2D games seen from the side only get left and right. See [docs/ai/NAVIGATION.md](docs/ai/NAVIGATION.md).
- **Projects with the walking blocks or a PathWalker need 0.21.0.** That includes new projects from the template 3D Robot Yard. Older versions report errors for them. The files are not changed.
- **Older projects keep the old 3D physics** (upright boxes and balls, nothing turns) until "3D physics" is turned on in the project settings. Things then move a little differently, so play the game afterwards.
- **Only things that stand still, or are moved by blocks, collide by the surface of their model** (ModelCollider3D). Something that falls uses the box around its model, and so do triggers and older projects without the new 3D physics. Animations don't change the shape. A model can have 200,000 triangles; bigger ones are a box. A level with 100,000 triangles takes one to two seconds longer to start.
- **There are no joints in 3D and no cylinder or cone shapes:** a cylinder tips and rolls like the box around it, or stands still with a ModelCollider3D.
- **3D bodies without friction slide down slopes,** except those that walk: with the "walk toward" block, a CharacterController3D or a PathWalker. Nobody can stand on slopes steeper than about 53 degrees.
- **Children don't make one body in 3D.** A child's collider moves with its parent, but doesn't add to the parent's shape or weight.
- **Rays and "what is near" in 3D first check every collider for changes.** With 5,000 colliders a ray takes 0.2 to 0.5 ms, about 1.7 times as long as with the old physics, so hundreds of rays per frame will be slow.
- **Shadows** come from one directional light. The shadow map covers everything drawn, so very large scenes get blurry shadows. Point and spot lights cast none.
- **First-person games:** there are no hands or tools in front of the camera that never touch a wall; attach things to the player and turn on Show Target, or put them inside the camera. The mouse is only locked in a running game window, not in the editor's scene view.
- **See-through 3D shapes are drawn one after the other, the farthest first.** Where two of them go through each other, one can look wrong. Glass doesn't bend or color light: it has a full shadow, or none when it is less than half solid. See-through dots in a picture are not used in 3D.
- **A game window can stay white for a while.** Seen once, on 2026-12-26, for some minutes on an AMD laptop on battery, with every game, 0.21.0 included. Games without "wait for the screen" (VSync in the project settings) showed their picture in that time. It went away by itself; the cause is not known.
- **Thin bright lines in the corners of rooms:** shadows are least exact where two surfaces meet.
- **Projects with a Rigidbody2D that were saved with 0.23.0 need 0.23.0.** Older versions report an error for the new setting "canSleep". They keep it in the file, and nothing is lost.
- **Projects with a ModelCollider3D, a FirstPersonCamera or the new mouse blocks need 0.22.0.** That includes new projects from the template 3D Ghost House. Older versions report errors for them. The files are not changed.
- **A material has one picture.** There are no pictures for bumps, metal or roughness.
- **Projects with a hidden 3D shape need 0.16.0.** Older ones don't know the setting.
- **3D projects made with 0.17.0 need 0.17.0.** Older versions don't know the capsule shape or the physics with turning.
- **Projects with the blocks for turning in 3D need 0.18.0.** That includes the template 3D Marble Run. Version 0.17.0 reports errors for them. The files are not changed.
- **Sprites in 3D scenes are not drawn.** Each scene is either 2D or 3D.

## Phase 4 status
- **No C# editor any more (2026-12-20).** Games are made with blocks only. C# files in `Scripts/` still load, compile and run in trusted projects, but are edited outside the editor. The trust question is asked when such a project opens; there is no other place to trust a project yet. An unsaved C# draft from an older editor is left in `.tessera/autosave/files` and the console says so.
- **No code completion or C# debugger** (breakpoints, stepping). Errors show while you type; debugging is Phase 8.

## Block debugger
- **Breakpoints are not saved.** They last until the project is closed.
- **Editing a script while the game runs** moves the editor's blocks but not the running game's: highlights and new breakpoints
  point at the blocks as they were when the game started. Stop and play again after editing.
- **Only statement blocks** can have a breakpoint (not event hats or value blocks).
- **"Next Block" follows one script stack.** While the game is paused, nothing runs. Between two steps the rest of the game goes on
  normally, so when the stepped block waits (for example "wait 1 seconds"), the game plays on until that script runs again.
- **Variables show as text**, cut after 300 characters; lists and dictionaries are not expandable yet.
- **C# extension code is not stepped through.** A C# block counts as one block.
- **Trust is all or nothing per project folder.** Moving a project to another folder asks again. There is no sandbox: trusted scripts can do anything Tessera can.
- **Unloading old script versions:** each Save & Apply loads a new assembly. Old ones are released when nothing references them, so memory can grow a little in a long session.
- **Built games include the Roslyn compiler DLLs** (about 15 MB), although they run precompiled scripts.
- **C# blocks cannot wait** (no coroutines) and accept only number, text, boolean and object inputs.

## Profiler
- **Single bodies are only timed in older 3D projects.** Box2D (2D) and Jitter2 (3D) work on all bodies together and can't tell what one costs. The tab lists the objects that touch the most others instead.
- **"Waiting" can't be split up.** It is the time outside the game's own work: the screen, the graphics card, the window and other programs. The graphics card itself is not measured.
- **C# code that runs on a collision** counts as physics. Block scripts don't: a collision only starts them, and they run with the scripts.
- **Only games started from the editor** can be measured, not exported ones. Frames that load a scene or stop at a breakpoint are left out.

## Phase 3 status
- **Block editor only partly clicked through.** Dragging a block from the palette, making a list, saving and recovery were tested by hand; editing and choosing values, undo and deleting by drag are automated. Snapping has not been checked on its own.
- **Text form (command line only):** indentation and empty lines are not kept. Renaming something and moving it in the same edit can give it a new id and place on the canvas. A script
  with value blocks that hold nested steps (none of the built-in blocks do) can only be edited as blocks.
- **Dropdown for long lists** (key names) is a plain scrolling list without search.
- **Vectors and dictionaries (new):** custom block parameters can't be vectors or dictionaries yet, and lists and dictionaries hold
  values only (no lists inside lists). Dictionary keys ignore case. The vector and dictionary blocks are in Advanced Mode.
  The new blocks were checked by automated tests and an editor snapshot, not yet clicked through by hand.
- **Block undo is per script and separate from scene undo.** Ctrl+Z acts on whichever workspace is showing.

## By design
- **The navigation rail lists only tools that work.** There is no Audio workspace yet; sounds and materials open from Assets.

## Limitations
- **Screen elements (new):** the keys of a menu are fixed (arrows, Enter, Space, Escape; stick or cross, A, B), and a gamepad can't type in a text box. Menu keys also reach the game behind the menu. Panels don't scroll or cut off what is inside them, there are
  no pictures with stretched middles (nine-slice) and no click sounds, and long dialogue gets smaller instead of going to a next page.
  A click on an element also counts for the block "mouse down?"; use "mouse over any screen element?" to tell them apart. When sprites
  overlap, "when … is clicked" runs for all of them. Renaming an object doesn't change its name in blocks.
- **The installer is not signed.** Windows SmartScreen can warn about an unknown publisher; signing needs a code-signing certificate.
- **Updates from 0.2.0 and 0.3.0 need the GitHub CLI**, signed in, so most people have to install 0.4.0 by hand once. From 0.4.0 on no
  account is needed while the GitHub page is public. An update is offered, never installed by itself, and is a Windows installer only.
- **Moving static colliders is slow in 2D.** Each change to a static collider (no Rigidbody2D) rebuilds the merged outline of all static
  boxes. Use a Kinematic body for anything that moves.
- **Games exported from a development build or the CLI need the .NET 10 runtime.** Those from the installed editor don't.
- **An exported game is about 60 MB even when it is tiny** (77 MB with C# scripts, which may use any part of .NET). Most of that is .NET itself. Exports made with the CLI still contain the whole CLI.
- **An edit in a scene of 5,000 objects still takes 0.1 to 0.2 seconds,** most of it for drawing the panels again. In a scene with damaged parts every edit writes the whole scene, which takes longer.
- **Drawing big 3D scenes:** equal shapes are drawn together, but deciding what to draw takes 2 to 4 ms with 5,000 objects, shadows are drawn for everything, also for what is outside the picture, and see-through shapes are still one draw call each.
- **Two surfaces at exactly the same depth** may show the other one than in 0.22.0 (3 of 921,600 pixels in a random test scene).
- **Some blocks still make a little garbage each time they run:** those that join text, make something new, and a loop or branch with a "wait" in it when it starts. `Tessera.Benchmarks blocks` lists them.
- **Games with many screen elements make garbage in every frame,** because all places on the screen are worked out anew: about 100 KB in Crimson Circle, which has most of its menus hidden.
- **Removing an object takes about 0.1 ms when there are 5,000.**
- **Two scenes with the same id:** the second is not opened, and the editor says so when the project opens.
- **Making many copies at once gets slower the more objects there are:** each new name is compared with all others.
- **Editor viewport** draws with Avalonia's 2D renderer, not the game's OpenGL renderer. Both use the same `CameraMath`, so layout matches, but texture filtering can differ slightly.
- **Only one scene is open at a time** in the editor. Switch with the scene menu above the objects. Renaming, copying or deleting a scene asks to save first and can't be undone with Ctrl+Z;
  changed files are kept in the backup folder and deleted scenes in the trash.
- **Copies in another project** bring no files: pictures, sounds, scripts and prefabs must be imported there. The editor says how many are missing.
- **An object copied out of a turned or resized parent** into another scene keeps its place, but not the parent's turn and size.
- **Copied frames, effects and drawings** don't use the clipboard of the computer; drawings have their own copy and paste.
- **Objects can't be locked** in the scene view or hidden only in the editor.
- **Native DLL loading in long paths:** Windows can't load native DLLs from paths over 260 characters. `NativeLibraries` copies them to `%TEMP%\tessera-native` when needed. If that folder isn't writable, the window can't open.
- **User-local .NET installs:** apphost `.exe` files need `DOTNET_ROOT` set to the install folder (e.g. `%USERPROFILE%\.dotnet`).

## Bugs
- **Version 0.10.0 and older carry .NET 8,** which gets no security fixes since 2026-11-10, and so do games exported with them. Update the editor and export the game again.
- **An animation, drawing or effect with a damaged part doesn't open at all.** Its file is never changed, but the good parts can't be used until it is repaired or an older one is taken from `.tessera` inside the project, which has the last ten versions of a file.
- **Versions up to 0.9.1 don't recognize projects of newer versions.** Someone with an old version has to update once before the message can help them.
- All findings of the audit of 2026-12-22 are in [FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md). Report issues with the output of `tessera validate --json` and the editor console.
