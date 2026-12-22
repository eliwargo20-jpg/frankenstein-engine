# Frankenstein Engine

**Build Something Extraordinary.**

A private, custom visual programming game engine, 2D and 3D, for Windows (Linux/macOS planned) with:

- a "make your first game" tutorial that guides you through the real editor,
- a desktop editor (Avalonia) with hierarchy, inspector, 2D scene view, asset browser, prefabs, console and play mode,
- an OpenGL runtime (Silk.NET),
- a documented, Git-friendly JSON project format (`.gameproj`, `*.scene.json`, `*.prefab.json`, `.meta`),
- a CLI that AI coding agents can use to create, validate, inspect, run and build games without the editor,
- Scratch-style **block** programming and C# scripting that share one engine API (C# blocks, blocks callable from C#).

**Status:** see [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) for what works, [ROADMAP.md](ROADMAP.md) for what's next, and [KNOWN_ISSUES.md](KNOWN_ISSUES.md) for current limitations.

## Build and run

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11 with an OpenGL 3.3 GPU.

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

Use the CLI (built to `src/CLI/Tessera.Cli/bin/Debug/net8.0/tessera.exe`):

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
  Editor/Tessera.Editor/      Avalonia desktop editor
  CLI/Tessera.Cli/            `tessera` command line tool
tests/Tessera.Engine.Tests/   Unit + integration tests (xUnit)
docs/                         Schemas and AI reference docs
examples/                     Hand-written example projects (HelloTessera, Hello3D, ScriptedTessera, PlatformerDemo, CrimsonCircle, CrimsonCircleBlocks)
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
| [DEVELOPMENT_STATUS.md](DEVELOPMENT_STATUS.md) | State of every phase and the next milestone |
| [ROADMAP.md](ROADMAP.md) | Remaining work by phase, and history |
| [TESTING.md](TESTING.md) | Automated tests, editor checklist, acceptance tests |
| [docs/decisions/](docs/decisions/README.md) | Architecture decision records |
| [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md) | Dependencies and licenses |
| [API_DOCUMENTATION.md](API_DOCUMENTATION.md) | Public engine API |
| [AI_DEVELOPMENT_GUIDE.md](AI_DEVELOPMENT_GUIDE.md) | How an AI agent builds a game with the engine |
| [docs/ai/](docs/ai/README.md) | Project format, components, CLI, validation codes, schemas |
| [KNOWN_ISSUES.md](KNOWN_ISSUES.md) | Limitations and workarounds |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Development rules and workflow |
| [CHANGELOG.md](CHANGELOG.md) | Release notes |
