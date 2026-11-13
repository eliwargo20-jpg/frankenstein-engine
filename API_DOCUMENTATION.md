# Engine API (v0.1.0)

Public C# API of `Tessera.Engine`, `Tessera.Rendering` and `Tessera.Runtime`. Everything listed has XML doc comments
in the source. The editor and CLI are built only on these APIs.

## Projects: `Tessera.Projects`

```csharp
GameProject project = ProjectCreator.Create(parentDir, "MyGame");      // new project from template
var (project, issues) = ProjectLoader.Open("path/to/MyGame");           // folder or .gameproj
Scene? scene = project.LoadScene(project.Settings.StartupScene!, issues);
string relPath = project.SaveScene(scene);                              // atomic, with backup
project.Settings.Window.Width = 1920; project.SaveSettings();
project.Assets.Import("hero.png", subfolder: "Characters");             // returns AssetEntry (Id, Type, RelativePath)
new RecoveryStore(project).Autosave(scene);                             // crash-recovery copy
```

| Type | Members |
|---|---|
| `GameProject` | `RootPath`, `ProjectFilePath`, `Settings`, `Scenes` (`SceneInfo` id/name/path), `Assets`, `FindScene(id)`, `LoadScene(id, issues)`, `LoadSceneFile(path, issues)`, `SaveScene(scene)`, `SaveSettings()`, `StandardFolders` |
| `ProjectSettings` | `Id`, `Name`, `Description`, `StartupScene`, `Window` (`Title`, `Width`, `Height`, `VSync`, `Resizable`) |
| `ProjectCreator` | `Create(parentDir, name)`, `IsValidName(name)`, `CreateStarterScene()` |
| `RecoveryStore` | `Autosave(scene)`, `Find(sceneId)`, `Clear(sceneId)` |

## Scenes and objects: `Tessera.SceneManagement`, `Tessera.EntityComponentSystem`

```csharp
var scene = new Scene("Level 1", id: "level-1");
GameObject player = scene.CreateObject("Player");              // adds a Transform
player.Transform!.Position = new Vector3(0, 1, 0);
player.AddComponent(new SpriteRenderer { Sprite = new AssetRef("tex-hero"), Size = new(1, 1) });
GameObject sword = scene.CreateObject("Sword", parentId: player.Id);
scene.SetParent(sword.Id, null);                                // throws on cycles
Matrix4x4 world = scene.GetWorldMatrix(sword);
scene.Remove(player.Id);                                        // also removes descendants
```

| Type | Members |
|---|---|
| `Scene` | `Id`, `Name`, `Dimension`, `Objects`, `Roots`, `Find(id)`, `FindByName`, `GetChildren(parentId)`, `GetDescendants(id)`, `CreateObject`, `Add`, `Remove`, `SetParent`, `MoveInOrder`, `IsActiveInHierarchy`, `GetWorldMatrix`, `UniqueName` |
| `GameObject` | `Id`, `Name`, `Active`, `Tag`, `ParentId`, `Components`, `Transform`, `GetComponent<T>()`, `GetComponents<T>()`, `AddComponent`, `RemoveComponent`, `MoveComponent` |
| `Component` | `Id`, `GameObject`, `TypeName`, virtual `OnStart()`, `OnUpdate(dt)`, `OnDestroy()` |
| `CameraMath` | `FindMainCamera`, `View`, `Projection`, `SpriteCorners`, `SpritesInDrawOrder` |

### Custom components
```csharp
[ComponentInfo("Health", Category = "Gameplay", Description = "Hit points.")]
public sealed class Health : Component
{
    [Property("Maximum hit points.", Min = 1)] public int Max { get; set; } = 100;
    [Property("Object to follow.")] public EntityRef Target { get; set; }
    public override void OnUpdate(float dt) { /* per-frame logic */ }
}
ComponentRegistry.Default.Register<Health>();   // or from an IEnginePlugin
```
Supported property types: `float`, `double`, `int`, `bool`, `string`, `Vector2`, `Vector3`, `Color`, `AssetRef`, `EntityRef`, enums.

### Plugins: `Tessera.Extensibility`
```csharp
public sealed class MyPlugin : IEnginePlugin
{
    public string Name => "My Plugin";
    public void Register(PluginContext ctx)
    {
        ctx.Components.Register<Health>();
        ctx.RegisterImporter(new AssetImporter(AssetType.Other, [".lvl"], "Level files"));
    }
}
PluginHost.Register(new MyPlugin());
```

## Serialization and validation

```csharp
var serializer = new SceneSerializer();                 // optional custom ComponentRegistry
string json = serializer.Serialize(scene);
var issues = new IssueList();
Scene? loaded = serializer.Deserialize(json, issues);   // never throws on bad data
foreach (var i in issues.Items) Console.WriteLine(i);   // "error TS1204: ... Fix: ..."

ValidationReport report = ProjectValidator.Validate("path/to/project");
bool ok = report.IsValid;                               // no errors (warnings allowed)
```

## Core: `Tessera.Core`
`Color` (`Parse`, `TryParse`, `ToHex`, `FromBytes`), `Ids` (`New`, `IsValid`, `Pattern`), `AssetRef`, `EntityRef`,
`SafeFile` (`WriteAllText` atomic + backup, `ReadAllTextLimited`), `ProjectPaths` (`ToRelative`, `ResolveInside`),
`EngineInfo` (`Version`, `FormatVersion`, limits).

## Runtime: `Tessera.Runtime`

```csharp
int exit = GameLauncher.Run(new LaunchOptions { ProjectPath = "MyGame", MaxFrames = 0 }, Console.Out);
PreparedGame? game = GameLauncher.Prepare(options, issues);  // validate + load without a window
var runner = new SceneRunner(scene); runner.Update(1f / 60); runner.Paused = true;
BuildResult r = GameBuilder.Build(projectPath, engineDir, "tessera.exe", outputDir: null, Console.Out);
```

## Rendering: `Tessera.Rendering`
`SpriteBatch` (`Begin(viewProj)`, `Draw(texture, corners, color, flipX, flipY)`, `End()`, `DrawCalls`),
`Texture2D` (`FromFile`, `CreateSolid`), `TextureCache`, `SceneRenderer2D.Render(scene, width, height)`,
`FrameCapture.SavePng(gl, w, h, path)`.

## Debugging: `Tessera.Debugging`
`Log` (`Info`/`Warn`/`Error`, event `Logged`), `FrameStats` (`Record`, `Fps`, `AverageMs`, `MaxMs`, `ManagedMemoryMb`).
