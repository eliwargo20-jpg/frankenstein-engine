# Frankenstein Engine

**Build Something Extraordinary.**

A private, custom visual programming game engine, 2D and 3D, for Windows (Linux/macOS planned) with:

- a "make your first game" tutorial that guides you through the real editor,
- a desktop editor (Avalonia) with hierarchy, inspector, 2D and 3D scene view, Draw page, UI designer, asset browser, prefabs, console and play mode,
- an OpenGL runtime (Silk.NET),
- a documented, Git-friendly JSON project format (`.gameproj`, `*.scene.json`, `*.prefab.json`, `.meta`),
- a CLI that AI coding agents can use to create, validate, inspect, run and build games without the editor,
- Scratch-style **block** programming: the editor makes games with blocks only. C# files still work as an extension for trusted projects, edited outside the editor.

**Status:** 2D games can be made, played and exported with blocks. Small 3D games can too (`examples/CrystalYard`), with simple physics and without animated models. See
[UPDATED_DEVELOPMENT_STATUS.md](UPDATED_DEVELOPMENT_STATUS.md) for what works, [UPDATED_ROADMAP.md](UPDATED_ROADMAP.md) for what's next, and [KNOWN_ISSUES.md](KNOWN_ISSUES.md) for current limitations.

## Build and run

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows 10/11 with an OpenGL 3.3 GPU.

```bash
dotnet build Tessera.sln
```

```bash
dotnet test Tessera.sln
```

Start the editor:

```bash
dotnet run --project src/Editor/Tessera.Editor
```

Open the example project directly in the editor:

```bash
dotnet run --project src/Editor/Tessera.Editor -- examples/HelloTessera
```

Use the CLI (built to `src/CLI/Tessera.Cli/bin/Debug/net10.0/tessera.exe`):

```bash
dotnet run --project src/CLI/Tessera.Cli -- validate examples/HelloTessera
```

```bash
dotnet run --project src/CLI/Tessera.Cli -- run examples/HelloTessera
```

> If you installed .NET with `dotnet-install.ps1` into your user profile (not system-wide), set
> `DOTNET_ROOT=%USERPROFILE%\.dotnet` so the built `.exe` files can find the runtime.

## Repository layout

```
Tessera.sln
src/
  Engine/Tessera.Engine/      Core, ECS, scenes, serialization, assets, projects, validation (no graphics deps)
  Engine/Tessera.Rendering/   OpenGL renderers (2D sprite batcher, 3D forward renderer with shadows)
  Scripting/Tessera.Scripting/  C# scripts: Roslyn compiler, script loading, trust list
  Runtime/Tessera.Runtime/    Game window, game loop, scene runner, build system
  Runtime/Tessera.Player/     The small program that exported games get instead of the editor
  Editor/Tessera.Editor/      Avalonia desktop editor
  CLI/Tessera.Cli/            `tessera` command line tool
tests/Tessera.Engine.Tests/   Unit + integration tests (xUnit)
docs/                         Schemas and AI reference docs
examples/                     Hand-written example projects (HelloTessera, Hello3D, CrystalYard, ScriptedTessera, PlatformerDemo, CrimsonCircle, CrimsonCircleBlocks)
```

The code, the solution and the CLI are still called Tessera ([why](docs/decisions/0002-product-name-and-internal-names.md)).

## Windows installer

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/build-installer.ps1
```

Writes `dist/FrankensteinEngine-Setup-<version>.exe`. It needs Inno Setup 6 (`winget install JRSoftware.InnoSetup`) on the computer that builds it; the
computer that installs it needs nothing.

## Documentation

| Document | Contents |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Modules, data flow, subsystem designs, block-script IR design |
| [FUNCTIONALITY_AUDIT.md](FUNCTIONALITY_AUDIT.md), [PRIORITY_FIXES.md](PRIORITY_FIXES.md) | What was tested, what is broken, and what to fix first |
| [UPDATED_DEVELOPMENT_STATUS.md](UPDATED_DEVELOPMENT_STATUS.md) | State of every phase |
| [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) | Where each feature is in the code |
| [UPDATED_ROADMAP.md](UPDATED_ROADMAP.md) | What comes next |
| [ROADMAP.md](ROADMAP.md) | History of the finished phases |
| [TESTING.md](TESTING.md) | Automated tests, editor checklist, acceptance tests |
| [docs/decisions/](docs/decisions/README.md) | Architecture decision records |
| [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md) | Dependencies and licenses |
| [API_DOCUMENTATION.md](API_DOCUMENTATION.md) | Public engine API |
| [AI_DEVELOPMENT_GUIDE.md](AI_DEVELOPMENT_GUIDE.md) | How an AI agent builds a game with the engine |
| [docs/ai/](docs/ai/README.md) | Project format, components, CLI, validation codes, schemas |
| [KNOWN_ISSUES.md](KNOWN_ISSUES.md) | Limitations and workarounds |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development rules and workflow |
| [CHANGELOG.md](CHANGELOG.md) | Release notes |
