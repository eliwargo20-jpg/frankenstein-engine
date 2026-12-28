# Where things are in the code

Updated 2026-12-27 · version 0.23.0

**How far each part is stands only in [UPDATED_DEVELOPMENT_STATUS.md](UPDATED_DEVELOPMENT_STATUS.md).** This file says where things are.

## Speed and safe saving (2026-12-27)
| Part | Location |
|---|---|
| Memory that running blocks use again | `BlockMemory.cs` in `src/Engine/Tessera.Engine/VisualScripting/`; tests in `ScriptGarbageTests` |
| 2D bodies at rest | `src/Engine/Tessera.Engine/Physics2D/PhysicsWorld2D.Sleep.cs` |
| Finding near objects | `src/Engine/Tessera.Engine/SceneManagement/NearbySearch.cs` |
| Drawing equal 3D shapes together | `src/Engine/Tessera.Rendering/Rendering3D/InstanceBatches.cs` |
| Safe writing, tidying up after a crash | `SafeFile` in `src/Engine/Tessera.Engine/Core/Core.cs` |
| Messages about scenes that can't be opened | `src/Editor/Tessera.Editor/MainWindow/MainWindow.axaml.cs`, `MainWindow.Backups.cs` |
| Tests | `Physics2DSleepTests`, `NearbySearchTests`, `DrawingTogetherTests`, `InterruptedSaveTests`, `RealWindowFindingsTests` |

## Phase 1: where things are
| Feature | Location |
|---|---|
| Home screen | `src/Editor/Tessera.Editor/ProjectManager/HomeView.cs` |
| Navigation rail, modes, layouts, import and export, drafts | `src/Editor/Tessera.Editor/MainWindow/MainWindow.Workflow.cs` |
| First game tutorial: steps, bar, frames, window | `src/Editor/Tessera.Editor/Tutorial/`, `MainWindow/MainWindow.Tutorial.cs` |
| Command palette | `src/Editor/Tessera.Editor/MainWindow/CommandPalette.cs` |
| Theme | `src/Editor/Tessera.Editor/Tokens.cs`, `App.axaml` |
| Recognizing projects of a newer version | `src/Engine/Tessera.Engine/Projects/NewerFiles.cs`, message in `MainWindow/MainWindow.axaml.cs` |
| Templates, packages, drafts | `src/Engine/Tessera.Engine/Projects/` (`ProjectTemplates`, `ProjectPackage`, `DraftStore`) |
| Material window, preview, buttons in Assets and Inspector | `src/Editor/Tessera.Editor/Materials/`, `MainWindow/MainWindow.Materials.cs` |
| Light and pictures in the editor's 3D view | `src/Engine/Tessera.Engine/Rendering3D/` (`SurfaceShading`, `SoftwareRenderer3D`) |

Templates: blank, starter, platformer, top-down, arcade, puzzle, shooter, 3D islands, 3D marble run (`ProjectTemplates.MarbleRun.cs`), 3D robot yard (`ProjectTemplates.RobotYard.cs`, its model in `RobotModel.cs`), 3D ghost house (`ProjectTemplates.GhostHouse.cs`, `HouseModel.cs`). RPG and visual novel templates are not made yet.

## 3D physics (2026-12-25)
| Part | Location |
|---|---|
| Physics with turning: bodies, reading and writing the scene, stepping | `src/Engine/Tessera.Engine/Physics3D/RigidWorld3D.cs` |
| What touches what, triggers, rays, "what is near" | `src/Engine/Tessera.Engine/Physics3D/RigidWorld3D.Touching.cs` |
| Components, and the physics of older projects | `src/Engine/Tessera.Engine/Physics3D/Physics3D.cs` |
| The choice between them (`physics.realistic3D`) | `Projects/GameProject.cs`, `GameLauncher.CreateWorlds`, project settings in `MainWindow/Dialogs.cs` |
| Tests | `tests/Tessera.Engine.Tests/Phase5/RigidWorld3DTests.cs`, `Workflows/Blocks3DTests.cs` (both kinds), `CrystalYardTests.cs`, `MarbleRunTests.cs` |

## 3D levels and first-person games (2026-12-26)
| Part | Location |
|---|---|
| Models that collide by their surface | `src/Engine/Tessera.Engine/Physics3D/` (`ModelSurface.cs`, `RigidWorld3D.Models.cs`) |
| Finding a way through them | `src/Engine/Tessera.Engine/Navigation/` (`ModelParts.cs`, `WalkObstacle.cs`) |
| Looking through the player's eyes, holding the mouse | `Physics3D/FirstPersonCamera.cs`, `Input/InputState.cs`, `src/Runtime/Tessera.Runtime/GameWindow/SilkInputAdapter.cs` |
| See-through shapes | `Rendering3D/Components3D.cs` (order), `SceneRenderer3D.cs` (games), `SoftwareRenderer3D.cs` (editor) |
| Checks | `Physics3D/Physics3DValidation.cs` |
| Tests | `Workflows/` (`ModelColliderTests`, `FirstPersonTests`, `GhostHouseTests`), `Phase5/SeeThroughTests.cs`, `WalkableGroundTests`, `MaterialWindowTests` |

## Animated 3D models (2026-12-26)
| Part | Location |
|---|---|
| Reading skeletons, animations and pictures | `src/Engine/Tessera.Engine/Rendering3D/ModelImport.Rig.cs` |
| Skeleton, animation, pose | `src/Engine/Tessera.Engine/Rendering3D/ModelRig.cs` |
| Playing and blending, animations on one body part | `src/Engine/Tessera.Engine/Animation/ModelAnimator.cs` |
| Holding things, hidden parts | `src/Engine/Tessera.Engine/Rendering3D/AttachToModel.cs`, `Components3D.cs` |
| Blocks | `src/Engine/Tessera.Engine/VisualScripting/BuiltInModelBlocks.cs` |
| Drawing in games | `src/Engine/Tessera.Rendering/Rendering3D/SceneRenderer3D.cs` |
| Preview, Inspector, Assets | `src/Editor/Tessera.Editor/` (`SceneEditor/AnimationPreview.cs`, `Inspector/InspectorPanel.cs`, `AssetBrowser/AssetBrowserView.cs`) |
| Tests | `Phase5/ModelAnimationTests.cs`, `Phase5/ModelPartsTests.cs`, `Workflows/RobotYardTests.cs`, `tests/Tessera.Editor.Tests/ModelAnimationEditorTests.cs` |

## Example game: Crimson Circle
`examples/CrimsonCircle`, a survivor roguelite made only with engine systems. Parts and folders are in its
[README](examples/CrimsonCircle/README.md). All 20 acceptance points of its specification have an automated test. Not made: an own
screen for changing keys (edit `Settings/input.json` or use the editor's input map), music, and ice or poison weapons (both exist as
upgrades that add frost or poison to every weapon).

## Example game made with blocks
`examples/CrimsonCircleBlocks`: the same game with no C# ([README](examples/CrimsonCircleBlocks/README.md)), the yardstick for the block language.

| Part | Location |
|---|---|
| Start values of an object | `VisualScripting/ScriptValues.cs` (engine), `Inspector/InspectorPanel.StartValues.cs` (editor) |
| Blocks for objects, camera, tiles, saving | `VisualScripting/BuiltInObjectBlocks.cs`, `BuiltInCameraBlocks.cs`, `BuiltInTileBlocks.cs`, `BuiltInSaveBlocks.cs` |
| Copies, ways around walls, saved values | `Serialization/ObjectCopier.cs`, `Tilemaps/TilePaths.cs`, `Saving/SaveStore.cs` |
| Tests | `tests/Tessera.Engine.Tests/Games/`, `Phase3/ObjectBlockTests.cs`, `tests/Tessera.Editor.Tests/StartValueTests.cs` |

## Screen elements: where things are
| Part | State | Location |
|---|---|---|
| Nine elements, layout, mouse and typing | Done | `src/Engine/Tessera.Engine/UI/` |
| Menus with keys and gamepad | Done | `UI/UiMenuControl.cs`, `UiPanel.Menu`; tests in `Phase3/MenuTests.cs` |
| Blocks (category User Interface) | Done | `src/Engine/Tessera.Engine/VisualScripting/BuiltInUiBlocks.cs` |
| UI Designer | Done | `src/Editor/Tessera.Editor/UiDesigner/`, `MainWindow/MainWindow.Ui.cs` |

How to use them: [docs/ai/UI.md](docs/ai/UI.md).

## Drawings: where things are
| Part | State | Location |
|---|---|---|
| Documents, files, pixel tools, tracing, SVG | Done | `src/Engine/Tessera.Engine/Drawings/` |
| Draw page: canvas, tools, live preview, colors, layers, costumes | Done | `src/Editor/Tessera.Editor/Drawings/`, `MainWindow/MainWindow.Drawings.cs` |
| Import and export | Done, without animated GIF export | `Drawings/DrawingFiles.cs`, `DrawingDialogs.cs` |
| Costume blocks | Done | `VisualScripting/BuiltInCostumeBlocks.cs` |
| Clip masks, layer masks, rulers and guides, saved arrangements, palettes | Not made | see [KNOWN_ISSUES.md](KNOWN_ISSUES.md) |

How to use them: [docs/ai/DRAWINGS.md](docs/ai/DRAWINGS.md).

## Particle effects: where things are
| Part | State | Location |
|---|---|---|
| Effect files, modules, curves, gradients | Done | `src/Engine/Tessera.Engine/Particles/` (`ParticleEffect`, `ParticleModules`, `ParticleValues`) |
| CPU simulation, `ParticleSystem2D` | Done | `ParticleProgram`, `ParticleSimulation`, `ParticleSystem2D` in the same folder |
| Drawing in games, also exported ones | Done | `Tessera.Rendering/Rendering2D` (`SpriteBatch`, `SceneRenderer2D`) |
| VFX blocks | Done | `VisualScripting/BuiltInEffectBlocks.cs` |
| 30 presets | Done | `ParticlePresets` |
| Makers: slash, burst and aura from a few sliders | Done | `EffectMakers` (engine), `EffectMakerView` |
| Open effects, undo, saving, recovery after a crash | Done | `src/Editor/Tessera.Editor/Effects/EffectStore.cs` (the only owner of edited effects) |
| Module cards, in the Effects workspace and the Inspector | Done | `EffectModulesView`, made from the settings the engine describes |
| Whole-effect and per-layer adjustments | Done | `ParticleStyle` (engine), `WholeModule`, `SubEffect` |
| Layers: stacking presets and effects | Done | `EffectLayers`, `EffectStore` (`Stack`, `MoveLayer`), `SubEffect.Behind` |
| Curve and gradient editors | Done | `CurveEditor`, `GradientEditor` |
| Effects workspace with preview | Done | `EffectWorkspace`, `EffectPreview` |
| Selected effects play in the scene view | Done | `SceneViewport`, `ParticlePainter` |
| Controls, links and calculations; own values for every object and layer | Done | `EffectControls`, `EffectConnections` (engine), `EffectModulesView.Controls`, `InspectorPanel` |
| Connect view: pieces and wires | Done | `EffectPieces` (what is shown), `EffectConnectCanvas`, `EffectConnectView`, `EffectSocket` |
| Pieces that program single particles, materials and shaders, GPU simulation | **Not built** | |

Tests: `tests/Tessera.Engine.Tests/Phase6/ParticleEffectTests.cs`, `ParticleSettingsTests.cs` (every setting must change the result), `EffectControlTests.cs`, and `EffectEditorTests.cs` and `EffectConnectTests.cs` in `tests/Tessera.Editor.Tests`.

## Lists and text: where things are
| Feature | Location |
|---|---|
| Lists and their blocks | `src/Engine/Tessera.Engine/VisualScripting/` (`BlockList`, `BuiltInListBlocks`) |
| Text blocks and speech bubbles | `BuiltInTextBlocks`, `VisualScript` in the same folder |
| Text component, font, layout | `src/Engine/Tessera.Engine/Rendering2D/` (`TextRenderer`, `TextLayout`, `RenderQueue2D.Text`) |
| Drawing in the game and in the editor | `Tessera.Rendering/Rendering2D/SpriteBatch.cs`, `Tessera.Editor/SceneEditor/GlyphPainter.cs` |
| Own fonts: reading .ttf and .otf, letters as distances, one set per project | `src/Engine/Tessera.Engine/Rendering2D/Fonts/` (`FontReader`, `CffOutlines`, `GlyphField`, `ProjectFonts`) |
| Font sample in Assets | `src/Editor/Tessera.Editor/AssetBrowser/FontSample.cs` |
| Tests | `tests/Tessera.Engine.Tests/Phase3/ListAndTextTests.cs`, `Phase7/FontTests.cs`, `tests/Tessera.Editor.Tests` |

## Sounds, tweens and fast loops: where things are
| Feature | Location |
|---|---|
| Tween and sound blocks | `src/Engine/Tessera.Engine/VisualScripting/` (`Tweens`, `BuiltInTweenBlocks`, `BuiltInSoundBlocks`) |
| Which loops only calculate | `LoopSpeed` in the same folder; the setting is `ProjectSettings.FastLoops` |
| Music that goes on between scenes, editing samples | `src/Engine/Tessera.Engine/Audio/` (`MusicPlayer`, `SoundEdits`) |
| Sound window and the player in Assets | `src/Editor/Tessera.Editor/Sounds/` |
| Tests | `Phase7/TweenAndLoopTests.cs`, `SoundBlockTests.cs`, `SoundEditTests.cs`, `Audit/BlockBehaviourTests.cs`; `SoundWindowTests.cs` in the editor's tests |

## Code mode: where things are
| Feature | Location |
|---|---|
| Language and grammar | [docs/ai/CODE_MODE.md](docs/ai/CODE_MODE.md) |
| Reading and writing code | `src/Engine/Tessera.Engine/VisualScripting/` (`BlockCodeLexer`, `BlockCodeParser`, `BlockCodePrinter`) |
| Old text drafts coming back as blocks | `src/Editor/Tessera.Editor/VisualScriptEditor/BlockWorkspace.cs` (`RestoreDraft`) |
| Command line | `src/CLI/Tessera.Cli/ProjectCommands/BlockCommands.cs` |
| Tests | `tests/Tessera.Engine.Tests/Phase3/BlockCodeTests.cs`, `tests/Tessera.Editor.Tests/BlockOnlyEditorTests.cs` |

## Block language additions (2026-12-20): where things are
| Feature | Location |
|---|---|
| Vector values and blocks | `BlockValue.cs` (`Vector`, `AsVector`), `BuiltInVectorBlocks.cs` in `src/Engine/Tessera.Engine/VisualScripting/` |
| Dictionary variables and blocks | `BlockDictionary.cs`, `BuiltInDictionaryBlocks.cs`, `BlockScriptDocument.cs` (saving) in the same folder |
| "For each item in list" | `BuiltInListBlocks.cs` (`lists.forEach`), `BlockCompiler.cs`, `BlockRuntime.cs` (`CForEach`) |
| Palette, Make a Dictionary | `src/Editor/Tessera.Editor/VisualScriptEditor/` (`BlockPalette`, `BlockWorkspace`, `BlockCanvas`) |
| Tests, including a game made only of blocks | `tests/Tessera.Engine.Tests/Phase3/BlockLanguageTests.cs`, `tests/Tessera.Editor.Tests/BlockOnlyEditorTests.cs` |

## Variable tools and Scratch blocks (2026-12-21): where things are
| Feature | Location |
|---|---|
| Rename and find uses | `src/Engine/Tessera.Engine/VisualScripting/VariableTools.cs` |
| Menu, dialogs, checkbox | `src/Editor/Tessera.Editor/VisualScriptEditor/` (`BlockWorkspace.Variables.cs`, `BlockPalette.cs`) |
| Values shown on the screen | `VisualScripting/VariableMonitors.cs`, `Rendering2D/RenderQueue2D.Overlays.cs` in `src/Engine/Tessera.Engine/` |
| Think, ask, answer, effect and color blocks | `VisualScripting/BuiltInScratchBlocks.cs`, `VisualScripting/AskPrompt.cs` in the same project |
| Typing in games | `ITextInput` in `Input/InputContracts.cs`, `ActionInput.cs` |
| Graphic effects | `Rendering2D/SpriteEffects.cs`; the shader is in `src/Engine/Tessera.Rendering/Rendering2D/SpriteBatch.cs` |
| Touching color | `Rendering2D/ColorTouch.cs`; pictures are read by `ImagePixelCache` in `Tessera.Rendering` |
| Tests | `tests/Tessera.Engine.Tests/Phase3/ScratchBlockTests.cs`, `tests/Tessera.Editor.Tests/VariableToolsEditorTests.cs` |

## Scene editor: where things are
| Feature | Location |
|---|---|
| Selection, undo steps, edits on several objects | `src/Editor/Tessera.Editor/ProjectManager/EditorSession.cs` |
| Move, rotate and resize maths (2D and 3D) | `src/Editor/Tessera.Editor/SceneEditor/TransformDrag.cs` |
| Handles and box selection | `SceneViewport.cs` and `SceneViewport3D.cs` in the same folder |
| Tests | `tests/Tessera.Editor.Tests/SelectionTests.cs` |

## Several scenes: where things are
| Feature | Location |
|---|---|
| Scene list, the wish to change, the fade | `src/Engine/Tessera.Engine/SceneManagement/SceneChanger.cs` |
| What the next scene gets | `GameServices.ForNextScene`, `ISceneService` in `SceneManagement/GameServices.cs` |
| The program of an exported game, and which files go along | `src/Runtime/Tessera.Player/Program.cs`, `src/Runtime/Tessera.Runtime/BuildSystem/PlayerFiles.cs` |
| Finding sounds by name, and why one can't play | `src/Engine/Tessera.Engine/Audio/Sounds.cs` |
| Going from one scene to the next | `src/Runtime/Tessera.Runtime/SceneRuntime/GameSession.cs` |
| Blocks, scene names in blocks and their check | `BuiltInSceneBlocks.cs`, `SceneNames.cs` in `src/Engine/Tessera.Engine/VisualScripting/` |
| Rename, duplicate, delete, first scene | `src/Engine/Tessera.Engine/Projects/SceneFiles.cs` |
| Scene menu in the editor | `src/Editor/Tessera.Editor/MainWindow/MainWindow.Scenes.cs`, `Hierarchy/HierarchyPanel.cs` |
| Tests | `tests/Tessera.Engine.Tests/Phase7/SceneChangeTests.cs`, `tests/Tessera.Editor.Tests/SceneMenuTests.cs` |

## Assets and prefabs: where things are
| Feature | Location |
|---|---|
| Prefab files, copies, overrides, apply, revert, unlink | `src/Engine/Tessera.Engine/Prefabs/` (`Prefab.cs`, `PrefabSync.cs`) |
| Rename, duplicate, trash, "used by" | `src/Engine/Tessera.Engine/AssetManagement/AssetFiles.cs` |
| Prefab actions with undo (prefab files too) | `src/Editor/Tessera.Editor/ProjectManager/EditorSession.cs` |
| Asset browser (search, filter, previews, place and drag prefabs) | `src/Editor/Tessera.Editor/AssetBrowser/AssetBrowserView.cs` |
| Prefab bar in the Inspector, menu in the Hierarchy | `InspectorPanel.cs`, `HierarchyPanel.cs` |
| Docs | `docs/ai/PREFABS.md`, `docs/schemas/prefab.schema.json` |
| Tests | `tests/Tessera.Engine.Tests/Phase6/PrefabTests.cs`, `AssetFilesTests.cs`, `tests/Tessera.Editor.Tests/PrefabEditorTests.cs` |

## Box2D physics and update checking (2026-12-20)
| Feature | Location |
|---|---|
| Box2D bridge (bodies, shapes, contacts, platforms, world lifetime) | `src/Engine/Tessera.Engine/Physics2D/PhysicsWorld2D.Box2D.cs` |
| Merging static boxes into outlines | `src/Engine/Tessera.Engine/Physics2D/StaticOutline2D.cs` |
| Update check, download and fingerprint check | `src/Editor/Tessera.Editor/Updates/UpdateService.cs` |
| Help menu, start-up check, update bar | `src/Editor/Tessera.Editor/MainWindow/MainWindow.Updates.cs` |
| Docs | `docs/ai/PHYSICS2D.md` |
| Tests | `tests/Tessera.Engine.Tests/Phase2/Box2DPhysicsTests.cs`, `Physics2DTests.cs`, `tests/Tessera.Editor.Tests/UpdateServiceTests.cs` |

## Turning physics and joints (2026-12-21)
| Feature | Location |
|---|---|
| Turning bodies and turned shapes (gathering, narrow phase, queries, write-back) | `src/Engine/Tessera.Engine/Physics2D/PhysicsWorld2D.cs`, `PhysicsGeometry2D.cs` |
| Turned bodies and shapes in Box2D, turning inertia, torque | `src/Engine/Tessera.Engine/Physics2D/PhysicsWorld2D.Box2D.cs` |
| Joint components | `src/Engine/Tessera.Engine/Physics2D/Joints2D.cs` |
| Joints in Box2D (settings, breaking, reading back) | `src/Engine/Tessera.Engine/Physics2D/PhysicsWorld2D.Joints.cs` |
| Joint checks TS1561–TS1564 | `src/Engine/Tessera.Engine/Physics2D/Physics2DValidation.cs` |
| Drawing turned shapes and joints (F2 overlay, editor) | `PhysicsDebugDraw.cs`, `src/Editor/Tessera.Editor/SceneEditor/SceneViewport.cs` |
| Blocks (turning, joints, contacts) | `src/Engine/Tessera.Engine/VisualScripting/BuiltInBlocks.cs`, `BlockRuntime.cs` |
| Docs | `docs/ai/PHYSICS2D.md`, `docs/schemas/scene.schema.json` |
| Tests | `tests/Tessera.Engine.Tests/Phase2/RotationJointTests.cs`, `Phase3/VisualScriptingTests.cs` |

## Capsules, polygons and one-way platforms (2026-12-21)
| Feature | Location |
|---|---|
| Components (`CapsuleCollider2D`, `PolygonCollider2D`, `Collider2D.OneWay`, `Rigidbody2D.DropThroughPlatforms`) | `src/Engine/Tessera.Engine/Physics2D/PhysicsComponents.cs` |
| Splitting an outline into convex pieces | `src/Engine/Tessera.Engine/Physics2D/PolygonPieces2D.cs` |
| Shapes in collisions, queries and Box2D; the one-way rule | `PhysicsWorld2D.Shapes.cs`, `PhysicsWorld2D.Box2D.cs`, `PhysicsGeometry2D.cs` |
| Checks TS1565–TS1567 | `src/Engine/Tessera.Engine/Physics2D/Physics2DValidation.cs` |
| Drawing (F2 overlay, editor) and shaping polygons in the Scene view | `PhysicsDebugDraw.cs`, `src/Editor/Tessera.Editor/SceneEditor/SceneViewport.Polygon.cs` |
| Points in the Inspector and scene files | `src/Editor/Tessera.Editor/Inspector/InspectorPanel.cs`, `src/Engine/Tessera.Engine/Serialization/Json.cs` |
| Tests | `tests/Tessera.Engine.Tests/Phase2/ShapesOneWayTests.cs`, `tests/Tessera.Editor.Tests/SelectionTests.cs` |

## 3D blocks and large scenes (2026-12-23)
| Feature | Location |
|---|---|
| Blocks for 3D | `src/Engine/Tessera.Engine/VisualScripting/BuiltIn3DBlocks.cs`, `BuiltInCameraBlocks.cs`; events in `VisualScript.cs` |
| Shared 3D maths | `src/Engine/Tessera.Engine/SceneManagement/Space3D.cs` |
| Finding colliders that are near each other | `src/Engine/Tessera.Engine/Physics3D/ShapeGrid3D.cs` |
| Component lists, times of a frame | `src/Runtime/Tessera.Runtime/SceneRuntime/SceneRuntime.cs`; F3 text in `GameWindow/GameWindowHost.cs` |
| Leaving out what the camera can't see | `BoundingBox.CanBeSeen` in `Rendering3D/Mesh.cs`, used by `Tessera.Rendering/Rendering3D/SceneRenderer3D.cs` |
| 3D objects in the "+" menu, quick list | `src/Editor/Tessera.Editor/Hierarchy/` (`ObjectTemplates.cs`, `HierarchyPanel.cs`) |
| Measuring | `tests/Tessera.Benchmarks/` |
| Example game | `examples/CrystalYard/` |
| Tests | `tests/Tessera.Engine.Tests/Workflows/`, `tests/Tessera.Editor.Tests/LargeSceneEditorTests.cs`, `WholeGameTests.cs` |

## Next milestone
See [UPDATED_ROADMAP.md](UPDATED_ROADMAP.md).
