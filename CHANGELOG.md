# Changelog

## Not released yet

### Changed
- **Block scripts leave almost no garbage behind while a game runs.** With 5,000 scripts it was 1 MB in every frame, now it is 1 KB, so the game has to clean up its memory far less often. Games play the same as before.

## 0.23.0, Frankenstein Engine (2026-12-27)

### Changed
- **2D things that lie still cost much less.** They rest until something touches or changes them. A Rigidbody2D that must never rest has "Can Sleep" to turn off.
- **"Nearest" and "every ... within" are much faster** with many objects.
- **3D scenes with many equal shapes are drawn about twice as fast.**
- When a scene file is damaged, the editor says so, leaves the file alone and leads to its backups. Before, it opened an empty scene.
- Switching a 2D scene to 3D moves the camera back, so that it sees what you add.
- Fields in the Inspector, the searches and the New Project window have names for screen readers.

### Fixed
- The Problems tab showed how many problems opening a project had found, but not which ones.
- Restoring a damaged scene opened another scene.
- Saves that were cut off by a crash left temporary files in the project. They are removed when it is opened again.
- A damaged autosave was ignored without a word.
- An exported game didn't start when a shop or shortcut started it with extra words.
- The scroll bar of the material window covered the numbers.

## 0.22.0, Frankenstein Engine (2026-12-26)

### Added
- **3D levels made of models.** With the new component ModelCollider3D, a model is solid just as it looks: walk through the door of a house, into a cave or over a hill. "Place as Level" in Assets adds a model that way. Characters also find their way through its rooms and over its hills.
- **First-person games.** The component FirstPersonCamera and the block "look through the eyes of ..." look out of a character's eyes, with the mouse or the right stick of a gamepad.
- **Blocks for the mouse:** "lock/free the mouse pointer", "mouse pointer locked?" and "mouse movement right/up". Escape always frees the pointer, and a click into the game locks it again.
- **See-through 3D shapes,** such as glass and ghosts. Set "Solid" in the material window, or use "set opacity" and "fade to opacity", which now work for 3D shapes too.
- **A fourth 3D project template, 3D Ghost House.** Search a house and two hills for crystals, seen through your own eyes, while a ghost comes after you.

### Changed
- **3D characters stand still on slopes** they can stand on, and keep to the ground when they walk downhill.
- 3D models keep see-through materials when their file marks them so. A 3D shape whose color already had a see-through part was drawn solid before, and now shows it.
- Checking a project warns about model colliders and first-person cameras that can't work.

## 0.21.0, Frankenstein Engine (2026-12-26)

### Added
- **Characters find their own way,** in 3D and in 2D games seen from above: around walls, boxes and tiles, over ramps, up small steps, over and under bridges. When a door opens or a box moves, they notice.
- **Blocks:** "walk to", "follow", "stop walking", "walking?", "can I walk to ...?", "length of my way to ...", and the events "when I arrive" and "when I find no way".
- **The scene view marks the ground a character can reach.** Select an object with the new component PathWalker, which also has the settings for its size, steps and slopes.
- In 3D Robot Yard, the guard chases the robot around the boxes.

### Changed
- Checking a project warns about walkers that can't work: with gravity in 2D, with a static body, or together with another movement component.

## 0.20.0, Frankenstein Engine (2026-12-26)

### Added
- **3D characters hold things.** Put an object inside a character and choose a body part at "Attached to" in the Inspector, or use the blocks "hold ... with ...", "let go of ..." and "place of my ...". It moves with every animation and doesn't push the one who holds it.
- **A second animation on one body part,** such as waving while walking: "play animation ... on ...", "stop animation on ..." and "animation playing on ...?". "Preview on" in the Inspector shows it without starting the game.
- **Parts of a 3D model can be hidden.** Many characters come with all their weapons at once. Tick the parts to show in the Inspector, or use the block "show/hide model part".
- In 3D Robot Yard, the robot carries a lamp and waves with E, and the guard waves back.

### Changed
- "Place in Scene" gives very big and very tiny 3D models a useful size, and says so.
- Checking a project warns about body parts and model parts that don't exist.

## 0.19.0, Frankenstein Engine (2026-12-26)

### Added
- **Animated 3D characters.** Models in `.glb` and `.gltf` files bring their skeleton, animations and color pictures. They move in the game, with their shadows, and change smoothly from one animation to the next.
- **"Place in Scene" for 3D models** in Assets, which also lists a model's animations. In the Inspector, choose an animation by name and press Play beside Preview to see it in the scene without starting the game.
- **Blocks:** "play animation once", "animation progress in %" and "change 3D animations smoothly". The other animation blocks work for 3D models too, and offer the names of their animations.
- **A third 3D project template, 3D Robot Yard.** Walk and jump as an animated robot, collect the power cells and avoid the guard. Everything is made with blocks.
- **Model Turn** on MeshRenderer, for models that look the wrong way.

### Changed
- **Importing a `.gltf` or `.obj` also brings the files it needs,** such as its points and pictures, in a folder of its own. Before, only the one file was copied and the model could not be read.
- Checking a project warns when a model has no animations, or not the one it should start with.

## 0.18.0, Frankenstein Engine (2026-12-25)

### Added
- **A second 3D project template, 3D Marble Run.** Roll a marble down ramps, past moving gates and a turnstile, over a gap and ice, and break through a pyramid of crates. Everything is made with blocks.
- **Blocks for turning in 3D:** "set turning speed", "turning speed of" and "let bumps turn".
- **Friction, bounciness and turning drag as blocks,** in "set ... of 3D body". Friction and bounciness also work for floors and walls without a body.

### Fixed
- **"Apply force" and "twist" pushed harder on fast screens,** in 2D and 3D. In "forever", a screen with 144 pictures per second pushed 2.4 times as hard as one with 60, and a game at 30 only half as hard. Now it is the same everywhere. At 60 nothing changes. If you tuned such a game on a faster screen, make its forces bigger.

## 0.17.0, Frankenstein Engine (2026-12-25)

### Added
- **3D physics with turning,** on Jitter2 2.15.1 (MIT). Ramps, stairs and turned walls work. Crates tip over, balls roll, towers stand, and things at rest sleep. Fast things don't pass through thin walls, and lifts take along what stands on them.
- **It is on for new projects.** Older projects keep the 3D physics they were made with. To switch one, turn on "3D physics" in the project settings, then "Can Rotate" on the things that should roll, and play the game: some things move a little differently.
- **Rigidbody3D has "Can Rotate"**, a turning speed and turning drag. **CapsuleCollider3D** is a new shape for characters that glides over steps. The shapes and the character of the "+" menu use them.
- The profiler lists the 3D objects that touch the most others. How long one single body takes is only shown in older 3D projects.

### Changed
- A trigger in 3D notices things that sleep, start inside it or are deleted, and reports each only once.

## 0.16.0, Frankenstein Engine (2026-12-25)

### Added
- **A 3D project template,** 3D Islands: jump across floating islands, ride the lift, avoid the red ball and collect the gems. Everything is made with blocks.
- **A material window.** Make a surface for 3D shapes with its color, picture, shine and glow, and see it on a ball or a box while you change it. Open it with "New Material" in Assets or beside Material in the Inspector. It has undo, and saving keeps the old version as a backup. Assets shows each material as a small ball.
- **The editor's 3D view shows materials as the game does,** with their pictures and the same light. Shadows are still only in the game.

### Fixed
- "Hide", "show", "set color" and "change color" did nothing on 3D shapes. The fade block now says that 3D shapes can't be see-through.

## 0.15.0, Frankenstein Engine (2026-12-25)

### Added
- **Blocks that change things bit by bit:** glide to a place or an object, turn, grow or shrink, fade, and change color. Each has a time, seven kinds of movement (smoothly, evenly, speeding up, slowing down, past it and back, with a bounce, like a spring), and either waits or goes on. "Stop gliding and changing" and "gliding or changing?" go with them.
- **More sound blocks:** play a sound until it is done, play it higher or lower, stop one sound, "sound playing?", music that fades in and out and goes on in the next scene, and volumes for music, sound effects and the whole game.
- **A sound window.** In Assets you can listen to sounds, and "Edit Sound" cuts, fades, reverses them and makes them louder or quieter. Saving keeps a backup. An .ogg is saved as a .wav copy.
- **Your own fonts.** Import a .ttf or .otf file and choose it under Font in a text or a screen element. Assets shows what it looks like, and says so when the maker of the font forbids putting it into other files. Letters that a font doesn't have come from the built-in one.
- **Loops that only calculate run at once** in new projects, as in Scratch. "Repeat 1000" that adds numbers takes no time you can see instead of 17 seconds. Projects you already have stay as they are; Project Settings has a checkbox for it.
- Crystal Yard has music, sounds, gliding crystals and its own font. Crimson Circle made with blocks uses the faster loops.

### Fixed
- **"Play sound" was silent in games** since the volume it used was 0. Sounds of an AudioSource were not affected.
- Reading a .wav file no longer rounds every sample down.

## 0.14.0, Frankenstein Engine (2026-12-25)

### Added
- **A profiler** (the Profiler tab at the bottom). Play a game with the tab open to see where the time of a frame goes: scripts, physics, effects, drawing and the rest. A list names what costs most, with each script and effect, and in 3D each moving body. Click a name to open it. "Hold Numbers" stops the numbers so you can read them. The game only measures while the tab is open.

## 0.13.0, Frankenstein Engine (2026-12-24)

### Added
- **Restore a backup** (File menu). A window lists older versions of scenes, block scripts, pictures and other files, and what was deleted, with the date and what is in them. Restoring keeps the version you have now in the list, so you can go back.
- **Delete a block script** in Logic. The editor first lists the objects and files that use it. "Restore a Backup" brings it back with its last changes.

### Changed
- Renaming a block script in Logic also renames its file when you save. Objects that use it keep working.

### Fixed
- Logic follows scripts that are renamed or deleted in the asset list. It kept the old file, so saving could bring a deleted script back, or make a second file with the same id.
- Deleting two effects, animations or drawings with the same file name within one second keeps a copy of both.
- Backups of a picture no longer push each other out when its settings change often. Pictures and their settings each keep 10 versions.

## 0.12.0, Frankenstein Engine (2026-12-24)

### Added
- **Cut, copy and paste for objects** (Ctrl+X, Ctrl+C, Ctrl+V, the Edit menu and the right-click menu of the list), also into another scene, another project or another window of the editor. Copies bring everything inside them and keep their links to each other. "Paste Inside" puts them into the object you right-clicked.
- **Cut, copy and paste for blocks,** also into another script. The variables and custom blocks they use come along when the other script doesn't have them.

### Fixed
- Duplicate and Delete in the Edit menu act on what you see. In Logic, Draw, Effects and Animation they changed the scene behind it.
- Duplicating thousands of objects at once is quicker.

## 0.11.1, Frankenstein Engine (2026-12-24)

### Changed
- **Editing very big scenes is quick.** With 5,000 objects, moving one takes 0.12 seconds in the whole window instead of 0.54, and undoing it 0.17 instead of 0.51. Only objects that changed are written and put back.
- **Undo needs far less memory:** 20 steps in such a scene keep 0.4 MB instead of 117.

## 0.11.0, Frankenstein Engine (2026-12-24)

### Added
- **Sounds have names in blocks.** "Play sound" and the other sound blocks have a menu with the project's sounds. The id of a sound still works, and renaming a sound also changes the blocks that name it.
- **A sound that can't be played says why,** once for each object: which sound, and which ones there are. Validating and exporting warn about it before anyone plays the game.

### Changed
- **Exported games are half the size:** a tiny game is 61 MB instead of 128, and one with C# scripts 77. They get a small player instead of the whole editor, and only the parts of .NET they use.
- Importing .mp3 and .flac is refused, because the game can't play them. Projects that already have such files still open, with a warning.
- Build Output shows the warnings of an exported game, and its size.

### Fixed
- **Exported games contain the project's prefabs.** They were left out, so a block that places a prefab did nothing in the finished game.

## 0.10.2, Frankenstein Engine (2026-12-24)

### Changed
- **Projects with big scenes open much faster.** With 5,000 objects, starting the editor with the project takes 5.4 seconds instead of 11.4, of which 3 are the editor itself.
  In an editor that has been running for a while, opening takes 0.6 seconds instead of 6.3. The list of objects now only makes the rows that can be seen,
  so the editor also needs less memory: 280 MB instead of 680.

## 0.10.1, Frankenstein Engine (2026-12-23)

### Added
- Every push to GitHub builds the engine and runs all tests by itself.

### Changed
- **The engine uses .NET 10,** because .NET 8 gets no security fixes any more. The installed editor and the games it exports bring it along, so nobody has to install anything.
  Projects stay the same. To give a finished game the new .NET, export it again.
- To build the engine yourself you now need the .NET 10 SDK.
- C# scripts are compiled as C# 13 (was 12), by Microsoft.CodeAnalysis 5.13.0 (was 4.11.0).

### Security
- Tmds.DBus.Protocol 0.21.3 instead of 0.20.0, which has a known security hole (GHSA-xrw6-gwf8-vvr9). The editor only uses it on Linux.

### Fixed
- **Saving, renaming or deleting no longer fails while the asset browser searches for uses** or makes its small pictures. It could say that a file is used by another process.

## 0.10.0, Frankenstein Engine (2026-12-23)

### Added
- **3D games can be made with blocks only.** New blocks place, turn and resize any object, walk as the camera sees it, push bodies and read or set their speed,
  mass and gravity, cast rays from a place or from the mouse, copy objects to a place, aim and switch cameras, and read the mouse wheel, mouse buttons and gamepad.
  "When I bump into", "when I touch" and "touching?" work in 3D, and tell the side and the place of a hit. The list is in `docs/ai/3D.md`.
- **The "+" menu has 3D objects:** shapes, a floor, a falling box, a character, a coin, lights and a camera.
- **Crystal Yard**, an example 3D game made only with blocks.
- F3 in a game, and the end of `tessera run --frames`, show what components, physics and drawing cost.
- `tests/Tessera.Benchmarks` measures scenes of 100 to 5,000 objects.

### Changed
- **Large scenes run faster.** A mixed 3D scene of 5,000 objects takes 3 ms a frame without drawing (it was 63), and one of 1,000 objects in 2D 0.7 ms (it was 2.4). The numbers are in TESTING.md.
- **Undo, redo and deleting are quick in big scenes:** the list of 1,000 objects follows more than ten times faster (2.5 → 0.2 s in a debug build, 0.05 s in a release build).
- What the 3D camera can't see is no longer drawn.

### Fixed
- The camera blocks keep z in 3D scenes. "Zoom" and "follow" work there too; "camera limits" and "camera size" say that they are for 2D.
- The speed, push, force and gravity blocks work with 3D bodies.
- Switching a scene between 2D and 3D also switches its main camera to the matching kind. Undo brings both back.

### Existing projects
The file format is the same. Three things behave differently in 3D scenes: events that never ran before ("when I bump into", "when I touch") now run;
two moving bodies that hit each other from the side share their speed by mass, where before the pushed one only moved out of the way; and camera blocks that did nothing now act.
Projects that use the new blocks need 0.10.0.

## 0.9.2, Frankenstein Engine (2026-12-23)

### Added
- **Projects made with a newer version are recognized.** If any file has a format this version can't read, the project isn't opened, nothing in it
  is changed, and a message says to update, with a button that checks for updates. Such projects can't be played, built or imported from a package either.
- A project last saved by a newer version in the same format opens as before, with a note in the console (new code TS1011). It keeps the newer version's mark when it is saved.

### Fixed
- **Project settings, controls, picture settings and materials keep what this version can't read** when they are saved. Before, those parts were lost.
- **The Input Map window no longer replaces controls it can't read.** It used to show the default controls, and Save wrote them over the file. Now it says
  what is wrong, and starting over has to be chosen; a copy goes to the backup folder.
- Saved game data keeps a value this version can't read until the game saves something else under that name.
- Effects keep places they can't read. The editor's own settings keep what a newer version added, and a damaged settings file is copied before it is replaced.

## 0.9.1, Frankenstein Engine (2026-12-22)

### Added
- An audit of what really works, with a list of fixes and an updated status and roadmap.
- Tests that make and play whole games in the real window, and tests for 46 blocks that had none.
- **Remove Damaged Parts** (Edit menu, and on the Blocks page) takes everything away that could not be read from a scene or script. It can be undone.

### Fixed
- **Damaged blocks and objects are no longer lost when you save.** Whatever can't be read in a script, scene or prefab stays in the file, in its place.
  Damaged blocks show on the Blocks page as "damaged block, kept as it is" and can be moved or deleted, and the errors are listed there
  (new code TS1826). The scene view says when parts of the scene are damaged.
- Notes in scenes, scripts and prefabs (keys that start with `_`) are kept when the editor saves the file.
- A comment on a variable or parameter block inside another block is saved.

## 0.9.0, Frankenstein Engine (2026-12-22)

### Added
- **Games with several scenes:** blocks "change scene to …", "change scene to … with a fade of … seconds", "restart this scene", "scene name" and
  "close the game". Game variables keep their values; everything else in a scene starts from the beginning.
- **Scene menu** above the objects: open, make, rename, duplicate and delete scenes, and choose where the game starts. Renaming changes the blocks
  that go to the scene too, and deleted scenes go to the project's trash.
- **Play from the First Scene** (Game menu, Ctrl+F5) plays the game from its start, with the unsaved changes of the open scene.
- Checking a project warns about blocks that go to a scene that doesn't exist (TS1825).

### Fixed
- The menus of "Add Layer", "Add Control" and "Add Piece" on the Effects page opened empty.

## 0.8.0, Frankenstein Engine (2026-12-22)

### Added
- **Draw page:** make the pictures of your game in the editor, with shapes that stay sharp or with pixels. Tools on the left, a live preview in the
  upper right that follows every stroke, properties, colors and layers below it, and the costumes at the bottom.
- **Costumes:** one drawing can have many. Add, copy, rename, move and delete them, play them in the preview, or make an animation of them.
- Import PNG, JPEG, WebP, GIF, SVG and sprite sheets; export PNG, JPEG, WebP, SVG and sprite sheets.
- Blocks "switch costume to", "next costume", "previous costume" and the name or number of the costume.
- **Edit in Draw** for pictures in Assets, on the picture itself (the old one stays in the backup folder) or on a copy.

### Changed
- The bar on the left scrolls when the window is low.

## 0.7.0, Frankenstein Engine (2026-12-21)

### Added
- **Menus with keyboard and gamepad:** switch Menu on for a panel, and players can use its buttons, sliders, text boxes and item grids with the
  arrow keys and Enter, or with a gamepad. A frame shows what is chosen. Name a Back Button for Escape and B.
- Blocks "choose … in its menu" and "… chosen?". The ready-made Menu of the UI Designer has it switched on.
- Button A of a gamepad goes on in dialogue boxes.

### Changed
- All menus of CrimsonCircleBlocks work without a mouse. Enter now presses the chosen button.

## 0.6.0, Frankenstein Engine (2026-12-21)

### Added
- **Crimson Circle made only with blocks** (`examples/CrimsonCircleBlocks`): the example game again, with 28 weapons, 13 enemies and bosses, seeded
  maps, upgrades, evolutions, a shop and saved runs, and no C#. 54 new blocks made it possible.
- **Start values:** one block script can serve many objects. Select an object and give its variables their own start values in the Inspector.
- **Messages with values:** broadcast a message with a value, or send it to one object. "Message value" and "message sender" read it.
- **Objects as values** (new category Objects): the nearest object with a tag, all of them in a list, and read or change the variables of
  other objects.
- **Camera blocks:** shake, zoom, follow, move and limits. **Tile blocks:** read and change tile maps, and find the way around walls.
- **Saving blocks:** save and load values, lists and dictionaries. They stay when the game is closed.
- More blocks: set velocity to a vector, picture size, frame of a picture on the screen, split text into a list, letter of a text, contains,
  random numbers that repeat, game speed and seconds since the last frame.

### Changed
- Finding objects by name or tag is much faster in scenes with many objects.
- Hidden screen elements no longer fill the scene view with dots. Select them in the Hierarchy or the UI workspace.

### Fixed
- Choosing another block script while an object with a script was selected could close the editor or jump back to the object's script.
- Shared variables that no block had used yet read as 0 for other objects and could not be set by them.

## 0.5.0, Frankenstein Engine (2026-12-21)

### Added
- **Effect controls:** an effect can show chosen settings, such as color, size or speed, as simple controls. Every object that uses the
  effect has its own values in the Inspector, so one slash can be red here and blue there. All presets and makers have Color, Size and Speed.
- **Connect:** a view in the Effects workspace that shows an effect as pieces joined by wires. Drag wires between controls, calculations,
  modules and added effects.
- **Blocks for controls:** set, change and read a control while the game runs, and show an effect with a control set.

## 0.4.0, Frankenstein Engine (2026-12-21)

### Added
- **Make Your First Game:** a tutorial inside the real editor. In 22 small steps you make a character, move it with the arrow keys, add coins
  and a score, play the game and export it. A bar says what to do, and frames point at the button or block to use and the place it goes.
  A step moves on only when it is really done in your project, and undoing it goes back. Leave at any time; the home screen, the Help menu
  and the command palette go on with it or start again.
- **Character** and **Coin** in the "Add an object" list.
- **The licenses of all software used** now come with the editor and with every exported game, in the `licenses` folder
  (Help > Licenses of the Software Used).

### Changed
- **Checking for updates needs no account any more**, as long as the engine's GitHub page is public. The editor looks at most once a day,
  and still asks before it downloads or installs anything. A private page is still read with the GitHub CLI (`gh`).
- Lists of keys start with the ones games use most: Space, the arrows and Enter.
- The Export window no longer says that players need .NET when the editor puts it into the game itself.

## 0.3.0, Frankenstein Engine (2026-12-21; includes 0.2.0)

### Changed: games are made with blocks only
- **The editor has no text code any more.** The Code workspace (C# editor) and the switch between blocks and code are gone. Nothing
  is lost: C# files in `Scripts/` still load and run in trusted projects as extensions, and the text form of block scripts stays in
  the engine for `tessera code` and AI tools. An unsaved text draft from before comes back as blocks when it still reads as a program;
  otherwise it stays in `.tessera/autosave/files`. The "C# Blocks" category is now "Extension Blocks".
- Removed the Avalonia.AvaloniaEdit package, which only the code editor used.
- Audit, stack review and phased plan for the block-only engine: `docs/AUDIT_2026-12-20_BLOCK_ONLY.md`.

### Changed: 2D physics runs on Box2D
- **Every project's 2D physics now runs on Box2D** (Box2D.NET 3.1, MIT, pure C#). Stacks of boxes settle, heavy bodies push light
  ones, bouncing and friction follow Box2D's rules, and fast bodies don't pass through walls.
- Static boxes and tilemap tiles are merged into outlines, so bodies slide across tile seams without catching.
- What behaves differently: a collider without its own Rigidbody2D under a moving body is now part of that body and collides with the
  world (it used to follow the parent without blocking anything); `Rigidbody2D.velocity` on a moving platform is relative to the
  platform, and jumping off keeps the platform's speed; damping is applied per sub-step; bounciness combines with the larger value;
  `PhysicsWorld2D.MaxSubsteps` is gone (`SolverIterations` is now Box2D's sub-step count). See `docs/ai/PHYSICS2D.md`.

### Added
- **UI Designer:** put buttons, texts, pictures, panels, health and progress bars, sliders, text boxes, item grids and dialogue boxes on the game
  screen by dragging, or start with a ready-made menu or HUD. Edges snap to each other, elements keep their distance to the corner they are
  attached to, and you can try the layout on phones, tablets and wide screens. **When Clicked…** opens the element's blocks.
- **User Interface blocks:** when clicked, changed or Enter pressed; show, hide and switch elements; change texts, values, pictures and
  colors; read what was clicked in a grid; let characters talk. Bars, sliders, text boxes and grids can also follow a variable without blocks.
  Renaming a variable reaches them too. See `docs/ai/UI.md`.
- **Animation workspace:** make characters move without editing files. Press + and choose a picture, cut it into columns and rows, and click the
  frames in the order you want. The preview plays them; on the timeline you drag frames to move them and drag an edge to show one longer.
  **Use on Object** and **Add to Scene** put the animation into the game. Undo, autosave, backups and the command palette work as for effects.
- **Animation events:** give a frame a name such as "step" and use the new block **when animation reaches**. Also new: when animation is over,
  play animation until done, and animation frame number. Animation blocks now offer the project's animations in a menu, and accept
  names as well as ids.
- **Variable tools:** right-click a variable, list or dictionary (in the palette or in a block) to **rename** it, with every block
  that uses it and `{name}` in the open scene's texts, or to **delete** it; if blocks still use it, the question says how many. When
  other scripts share a scene or game variable, you choose whether they are renamed too. The **checkbox** next to a variable shows its value on the
  screen while the game runs. New blocks: show and hide variable, list and dictionary.
- **More Scratch blocks:** think, think for seconds, ask and wait, answer, touching color, change and set effect (color, fisheye,
  whirl, pixelate, mosaic, brightness, ghost) and clear graphic effects. While a question is open, the keyboard types the answer and
  doesn't control the game. `tessera run --input` can type text: `Type=hello@30`.
- **More collision shapes and one-way platforms:** **CapsuleCollider2D** (a pill shape, good for characters: it slides over small
  steps where a box catches) and **PolygonCollider2D** (any outline, for slopes, ramps and rocks; dents are fine, the outline is
  split into convex pieces by itself). Shape a polygon in the Scene view: drag a corner, drag the dot in the middle of an edge to add
  one, Alt+click a corner to remove it, Ctrl snaps; or type the points in the Inspector. Every collider has a new **One Way**
  switch: things jump up through it from below and land on top (the top is the object's up side, so a turned platform works too).
  New blocks: "drop through platforms" and "one-way platform on/off". New checks: TS1565 (capsule size), TS1566 (an outline that
  can't be used, such as one that crosses itself) and TS1567 (One Way on a trigger does nothing). Existing games are unchanged.
- **Turning physics and joints:** colliders now turn with their objects, everywhere (collisions, triggers, raycasts, overlap
  checks, the F2 overlay and the editor). Turn on **Can Rotate** in a Rigidbody2D and Box2D lets it tip over and roll; it also has a
  turning speed, turning drag and `AddTorque`. Kinematic bodies turn by their turning speed or by scripts. Four joints:
  **HingeJoint2D** (motor, angle limits), **DistanceJoint2D** (stick, rope or spring), **FixedJoint2D** (glue) and
  **SliderJoint2D** (limits, motor), each with an optional break force. New blocks: can turn, set turn speed, twist with force,
  turn speed, pin with a hinge to, tie with a rope to, glue to, remove joints, set motor speed, joint broken?, hinge angle, and hit
  direction x/y, hit point x/y and hit speed in scripts started by a collision or touch. Joint checks TS1561–TS1564.
  Existing games are unchanged: Can Rotate is off by default, and no example scene had a turned collider.
- **Update checking:** Help → Check for Updates looks for a newer Frankenstein Engine on the project's private GitHub Releases page
  with your own GitHub CLI sign-in (`gh`), and the editor checks by itself at most once a day (Help → Check for Updates
  Automatically). When a newer version is out, a bar offers Download and Install, Skip This Version or Later. Nothing is downloaded
  or installed until you click; the installer is checked against GitHub's fingerprint before it runs. No token is stored.
- **Block debugger:** right-click a block → "Pause here" (F9) and the game stops right before it runs. Go on one block (F10, also
  into custom blocks) or one frame (Shift+F10), or continue (F8). The new Debugger tab shows an object's variables (with scene and
  game variables), the scripts that run now and the blocks that failed. While the game plays, running blocks are outlined in green,
  the paused block in yellow and failed blocks in red with the message. See `docs/ai/BLOCK_DEBUGGER.md`.
- **Vectors:** x, y, z values with blocks to make them, take them apart, add, subtract, scale, measure, turn into a direction, find
  angles, and get or set positions. Text such as `3, 4` works where a vector is wanted.
- **Dictionaries:** variables that store values by name (Make a Dictionary), with set, change, get, has, remove, clear, size and
  "put the keys in a list". Saved in the script as a JSON object.
- **For each item in list:** a loop block that visits every item of a list, safely even when the list changes inside the loop.
- **Prefabs:** right-click an object → Make Prefab, then drag it from Assets into the scene as often as you like. Change one copy and
  Apply to Prefab to change them all; each copy keeps its own place and its own changes (Revert, Unlink). Undo also puts the prefab file
  back. New block `add prefab … at x … y …` and `Prefab.Spawn` in C#. See `docs/ai/PREFABS.md`.
- **Asset browser:** search, filter by kind, picture previews, a "Used by" list, and Rename, Duplicate, Delete (to `.tessera/trash`) and
  Show in Folder that keep every reference working.
- **Crimson Circle**, a complete example game: a top-down survivor roguelite with weapons, enemies, bosses, seeded maps, upgrades,
  evolutions, permanent progress and saved runs. Its weapons, enemies and upgrades are objects you can change in the Inspector.
- **Scripted mouse position:** `--input "MouseAt=640x360@0-90"`.
- **Faster large tilemaps** (only the part in view is drawn) and **faster C# scripts** (compiled with optimization).
- **Home screen:** new, open and import project, recent projects, seven playable templates, samples that open as your own copy.
- **Navigation rail**, **command palette** (Ctrl+K), full screen (F11), and Standard, Focus and Debugging layouts.
- **Advanced Mode:** off by default for new users. It shows C#, the 2D/3D switch, physics and 3D blocks, the input map and the project check.
- **Project packages** (`.frankpack`): export and import in the editor, `tessera pack` and `tessera unpack`.
- **Templates:** `tessera templates` and `tessera new --template <id>`; the New Project dialog also sets the game size.
- **Script recovery:** unsaved block and C# scripts are autosaved and offered after a crash. Before, only scenes were.
- **Audio:** `AudioSource`, `AudioListener` and nine sound blocks (`.wav`, `.ogg`), with their JSON schema.
- **Lists:** variables that hold many values, with eleven blocks, "Make a List" in the editor, validation and generated C#.
- **On-screen text:** the `TextRenderer` component (in the world or fixed to the screen, 2D and 3D) with a built-in font, live
  variables such as `Score: {score}`, speech bubbles, and seven text blocks. The templates now show their score and messages.
- **Code mode for block scripts:** edit the same script as blocks or as code, with coloring, suggestions, explanations, folding, search,
  formatting and error underlines. `tessera code` prints it (`--language blocks`) and reads it back (`--from`). See `docs/ai/CODE_MODE.md`.
- **Selecting several objects:** Ctrl or Shift + click, a box dragged in the scene view, or Ctrl+A. Move, delete, duplicate, re-parent and
  edit them together in the Inspector, each as one undo step. Fields whose values differ stay empty until you enter something.
- **Rotate and resize handles** next to the move arrows, in 2D and 3D (toolbar, or W, E and R). Ctrl snaps, Escape takes a drag back.
- **Windows installer:** one setup file that needs no administrator rights or .NET. Start menu and desktop shortcuts, opening `.gameproj` files
  with a double-click, updates over an older version, and an uninstaller. Build it with `tools/build-installer.ps1`.
- **Program icon** on the editor, its windows and games exported from it.
- **Fine control over effects**: 67 new settings. A "Whole effect" card resizes, recolors, speeds up and fades an effect with all its
  layers; every layer can be hidden, moved, turned, resized, recolored and delayed on its own; plus glow, shadows, Screen mixing, stars,
  spirals, even spacing, whirl, speed limit, flicker, pulse, wobble, rough bounces, and wavy, zigzag, soft or connected ribbons.
- **Faster effect editing**: search for a setting, drag its name to change it, copy a card to another effect, and change a layer while the
  whole effect plays.
- **Make your own effects with sliders**: Slash, Burst and Aura in the Effects workspace, with a live preview and "Surprise Me".
- **Magic Slash** preset. Ribbons are now round where they curve, keep their tapered shape while they grow, and get wider with a scaled object.
  Fast orbits stay on their circle.
- **Stacking presets**: play several presets and effects as layers of one effect, in front of or behind it, with undo.
- **Particle effects**: an Effects workspace with a live preview (pause, step, speed, seed), 30 presets, a card for every module, and curve
  and gradient editors. The cards are in the Inspector too, and selected effects play in the scene view. Files: `Effects/*.effect.json` played by the `ParticleSystem2D` component, with thirteen modules,
  curves, gradients, collisions, trails and effects that start other effects. 17 VFX blocks, validation, a schema and
  `examples/ParticleEffects`. It runs on the CPU. See `docs/ai/PARTICLE_EFFECTS.md`.
- **Automated editor tests** (`tests/Tessera.Editor.Tests`) that click and draw in the real editor views.

### Changed
- The product is called Frankenstein Engine and uses the midnight theme. The editor is `FrankensteinEngine.exe`. Project files, namespaces and
  the `tessera` command keep their names, so existing projects work unchanged.
- Editor settings are in `%APPDATA%/Frankenstein Engine`. Existing settings are taken over, with Advanced Mode on.
- New projects go to `Documents/Frankenstein Projects` by default.

- The editor is black and white. Blocks are black with white text, and their outline shows the category. Selected blocks have a solid white
  edge, blocks with a mistake a dashed one. Games keep their own colors.
- The logo is on the home screen, in the menu bar, in About, on the empty block canvas and in the installer.
- "Attach to Selected Object" is called "Attach to Selection" and gives the block script to every selected object.

### Removed
- The Animation, UI and Materials tabs, which only described future features.

### Fixed
- A value still being typed in the Inspector was left out when saving, playing, building or closing.
- Choosing "Don't Save" kept changed C# scripts in memory.
- The block toolbar was cut off in narrow windows.
- **Clicking a field on a block did nothing,** so numbers, texts and choices could not be edited; dropping a block on the palette did
  not delete it.
- Block scripts nested about 20 levels deep could not be saved; texts such as `[1,2]` were changed on saving.
- A number typed into a block field that takes anything was stored as text.
- An error while drawing a scene could freeze the editor. It is now logged once and shown in the view.

## Before 0.2.0: Phase 5, 3D

### Added
- **3D renderer** (OpenGL, forward):
  - PBR-lite materials, textures with tiling, emissive and unlit
  - up to 8 directional/point/spot lights plus ambient
  - a directional shadow map with PCF
  - default lights when a scene has none
- **Components:** `MeshRenderer` (built-in shapes or models), `Light`, `Rigidbody3D`, `BoxCollider3D`, `SphereCollider3D`, `CharacterController3D`, `CameraFollow3D`.
- **Materials** in `Materials/*.material.json` (asset type `Material`, validation codes TS2004-TS2006).
- **Model import:** glTF 2.0 (.gltf/.glb, embedded or neighbouring buffers, node transforms, per-primitive colors) and OBJ with MTL colors. Model files are treated as untrusted (size limits, no paths outside the model's folder).
- **3D physics:** box and sphere colliders, stacking, friction, bounce, triggers, raycasts, sphere overlap, `OnCollision*3D`/`OnTrigger*3D` callbacks, sub-stepping for fast bodies.
- **Editor 3D view:** software-rendered scene, orbit/pan/zoom, depth-tested grid, light and camera markers, click selection, axis move gizmo with one undo step per drag.
- **CPU renderer** (`SoftwareRenderer3D`): used by the editor view and the tests.
- **`TesseraEditor --render-scene`** draws the editor's scene view to an image (2D or 3D, `--select` shows the gizmo).
- **Example and docs:** `examples/Hello3D` and `docs/ai/3D.md`.

### Changed
- A component property may no longer be named `Type` or `Id`. They would collide with the `"type"`/`"id"` keys in scene files, so registration now fails with a clear message.

## Before 0.2.0: Phase 4, C# scripting

### Added
- **C# scripts** in `Scripts/**/*.cs`, compiled with Roslyn (new `Tessera.Scripting` project). Common namespaces are imported automatically. Compiler errors and warnings are TS1901/TS1902 with file, line and column.
- **Trust model:** scripts always compile, but run only in trusted projects. Use `tessera trust <project>`, `tessera run --trust-scripts`, or the prompt the editor shows when opening a project. Trust is stored per user. Projects created in the editor are trusted.
- **Script components:** classes with `[ComponentInfo]` become components (inspector, scene files, Add Component). When scripts are not loaded, their components are kept as placeholders (TS1907), so no data is lost.
- **C# blocks:** public static `[Block("label {param}")]` methods appear in the "C# Blocks" palette category, and the generated C# calls them. A missing C# block is a warning, not an error.
- **C# → blocks:** `VisualScript.Call(customBlock, args)`, `SetVariable`, `Broadcast`.
- **Builds** precompile scripts into `game/GameScripts.dll`.
- **Editor Code workspace:** script list, dark C# highlighting (AvaloniaEdit), live error underlines, jump to error, New Script templates, Save & Apply (F7) hot reload without reopening, trust banner, and the generated C# of the open block script.
- **CLI:** `tessera compile`, `tessera trust`, `run --trust-scripts`, `blocks --project`.
- **Editor snapshots:** `TesseraEditor --render-code`.
- **Example and docs:** `examples/ScriptedTessera` and `docs/ai/CSHARP_SCRIPTING.md`.

## Before 0.2.0: Phase 3, block programming

### Added
- **Scratch-style block scripts** in `VisualScripts/*.blocks.json`: scripts start from event hats and hold statement stacks with nested value blocks. There are no node graphs.
- **Built-in blocks:** more than 80, in Events, Logic, Movement, Transform, Physics, Input, 2D Graphics, Animation, Variables, Mathematics, Scene Management, Functions and Debug.
- **Custom blocks** (functions) with typed parameters, return values, local variables and an "instant" mode.
- **Variables** with object, scene or global scope.
- **Compiler and validator:** 21 new codes (TS1801-TS1821), each with a JSON path and a fix hint.
- **Coroutine runtime:**
  - waits pause only their own script
  - loops take one frame per repeat, like Scratch
  - runaway-loop and recursion guards
  - a runtime error stops only that script
- **`VisualScript` component:** several per object, and one script can run on many objects.
- **Event hats:** game start, key, input action, collision, trigger touch, broadcast message and "start as a copy" (from `spawn a copy of`).
- **Generated C# view:** `tessera code` shows the C# a script corresponds to, and `tessera blocks` lists the block catalog.
- **Docs:** `docs/ai/VISUAL_SCRIPTING.md` and `docs/schemas/blocks.schema.json`.
- **`examples/HelloTessera`:** coin pickup and enemy patrol written as block scripts.
- **Visual Scripts workspace in the editor:**
  - categorized block palette with search and per-block help; variables and custom blocks of the open script appear in it
  - canvas with drag, snap and nest (statements take the blocks below them along, like Scratch), value blocks drop into input slots, drop on the palette to delete
  - inline value editing, dropdowns, variable pickers, comments, collapse, Clean Up, zoom (Ctrl+wheel) and pan
  - per-script undo/redo, Make a Variable (object/scene/game scope), Make a Block (parameters and result type)
  - live validation: blocks with errors are outlined in red and listed with their code and fix
  - New Script, Rename, Attach to Selected Object; scripts save with Ctrl+S (atomic writes with backups) and before Play
- **Code workspace** shows the generated C# of the open block script (read-only).
- **`TesseraEditor --render-blocks <project> --script <id> --out file.png`** renders a script's workspace to an image without driving the UI.

### Changed
- A stack without an event hat ("loose stack") now loads and is reported as warning TS1811 instead of an error, so the editor can keep unattached blocks.

## Before 0.2.0: Phase 2, 2D game development

### Added
- **Input:** keyboard, mouse and gamepad state with per-frame edges; named actions and axes in `Settings/input.json`; scripted input for automated runs (`tessera run --input`).
- **2D physics:** `Rigidbody2D` (dynamic, kinematic, static), `BoxCollider2D`, `CircleCollider2D`, triggers, collision and trigger callbacks, raycasts, overlap queries, grounded detection, moving-platform carry. Gravity and fixed timestep are project settings.
- **Sprite sheets and animation:** `slice` settings in texture `.meta`, `SpriteRenderer.frame`, animation clips in `Animations/*.anim.json`, `SpriteAnimator`.
- **Tilemaps and particles:** `Tilemap` with merged static colliders; pooled `ParticleEmitter2D`.
- **Gameplay components:** `PlatformerController2D`, `TopDownController2D`, `CameraFollow2D`, `Parallax2D`, `MovingPlatform2D`.
- **Runtime:** fixed-step loop (`OnFixedUpdate`, `OnLateUpdate`), deterministic scripted runs, collider overlay (F2 or `--debug-physics`).
- **Shared render queue:** the game renderer and the editor scene view draw sprites, tilemaps and particles from the same list.
- **Validation, schemas and docs** for every new format and component.
- **Tests:** 436 automated tests (was 61), including a CLI test that runs in a separate process.

### Changed
- `examples/HelloTessera` is now playable (A/D or arrows to move, Space to jump).

- **Editor tooling:**
  - collider outlines with a "Show All Colliders" toggle
  - tile painting with a palette (one undo step per stroke)
  - create-menu presets (Physics Box, Static Platform, Tilemap, Particle Emitter, Player)
  - texture import and slice settings with thumbnails
  - input-map and physics settings dialogs
  - inspector warnings with Add buttons
- **`examples/PlatformerDemo`:** an original platformer built only from files.

### Fixed (from the Phase 2 code review)
- **Animation clips in a fresh process:** `tessera validate` and `tessera run` rejected every animation clip reference, because the clip indexer was registered only after the project had opened.
- **Duplicate JSON keys:** files with a duplicate key crashed the validator and loaders. They are now reported as TS1010 with the path.
- **OnStart order:** components activated during a fixed step or physics callback got OnFixedUpdate before OnStart.
- **Physics:**
  - fast bodies skipped triggers
  - triggers on a child of a body missed static colliders
  - `continuous` bodies tunnelled through dynamic bodies
  - callback order depended on hash codes
- **Validation paths:** paths pointed at the wrong component when the loader skipped an entry.
- **Out-of-range values:**
  - overflowing gravity passed validation
  - a `.meta` could claim the AnimationClip type
  - frame counts could overflow
- **Rendering:** sprite-sheet frames bled into their neighbours under linear filtering.
- **Input:**
  - scripted axis input depended on entry order
  - the gamepad state was stale after focus loss
- **Editor:**
  - painting serialized the whole scene several times per mouse move
  - a lost pointer capture left paint mode stuck on
  - tinted textures previewed untinted
  - large tile arrays froze the inspector
  - Create > Tilemap picked a non-tileset texture
- **Missing hints:** several validation issues had no fix hint, and the Phase 2 codes were missing from VALIDATION_CODES.md.

## 0.1.0: Phase 1 Foundation (2026-11-11)

### Added
- **Engine core:**
  - entity–component model with a metadata registry and plugin registration
  - built-in `Transform`, `SpriteRenderer` and `Camera` components
- **Native project format:**
  - `.gameproj`, `*.scene.json` and `.meta`
  - stable ids
  - `formatVersion` with a migration pipeline
  - JSON schemas in `docs/schemas/`
- **Validation:** stable `TS1xxx` issue codes with file, JSON path and fix hint. The validator never modifies projects.
- **Safe saving:** atomic writes with rolling backups, autosave, crash recovery.
- **OpenGL 2D renderer:** batched sprites, textures (PNG/JPG/BMP/TGA), point/linear filtering, layers and ordering, PNG frame capture.
- **Runtime:**
  - validates before launch
  - game loop with component lifecycle
  - pause/resume/stop control over stdin
  - frame-time and memory statistics
  - long-path native DLL workaround
- **Build system:** packages a runnable game folder.
- **CLI `tessera`:** `new`, `validate`, `inspect`, `run` (with `--frames`, `--screenshot`), `build`, `import`, `components`. All support `--json` where relevant.
- **Avalonia editor:**
  - welcome screen with recent projects
  - hierarchy: search, create, context menu, drag-and-drop re-parenting
  - inspector generated from component metadata
  - 2D scene viewport: select, move gizmo, snapping, pan/zoom, camera frame
  - workspace tabs
  - Console, Problems, Assets and Build Output panels
  - play/pause/stop/restart in a separate process
  - undo/redo, project settings, persistent panel layout
- **Example project:** `examples/HelloTessera`.
- **Tests:** 61 automated tests (serialization, validation, projects, assets, plugins, recovery, runtime loading, build, CLI).
