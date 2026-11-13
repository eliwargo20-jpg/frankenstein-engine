# Contributing

## Rules
1. Build working systems, not visual placeholders. Unfinished features are labelled as planned and never faked.
2. Keep dependencies one-way: `Engine` → `Rendering` → `Runtime` → `Cli`/`Editor`. The engine has no graphics or UI dependencies.
3. Never silently replace a working implementation with a mock.
4. Every serialized format is versioned. A format change needs a `FormatMigrations` step, a schema update and a test.
5. Never overwrite project data without safeguards. Use `SafeFile.WriteAllText` with a backup directory.
6. Treat project files and scripts as untrusted input:
   - validate everything
   - keep paths inside the project (`ProjectPaths.ResolveInside`)
   - never execute project code without explicit consent
7. Error messages must say what is wrong, where (file + JSON path), and how to fix it.
8. Public APIs get XML doc comments.

## Before starting a subsystem
Write down (in the PR or in ARCHITECTURE.md):
- its purpose
- how it integrates with existing systems
- its dependencies
- its data structures
- its public API
- its tests

## After implementing
1. Build the solution: `dotnet build Tessera.sln`.
2. Run the tests: `dotnet test Tessera.sln`.
3. Launch the editor and the CLI, and test the actual feature in a real project (e.g. `examples/HelloTessera`).
4. Fix what you find.
5. Update ARCHITECTURE.md, API_DOCUMENTATION.md, the docs/ai files, ROADMAP.md, KNOWN_ISSUES.md and CHANGELOG.md.

## Adding a component
1. Create a `Component` subclass with `[ComponentInfo("Name", Category = ..., Description = ...)]`.
2. Mark serialized properties with `[Property("description")]`.
3. Register it in `ComponentRegistry.CreateWithBuiltIns` (built-in) or from an `IEnginePlugin`.
4. Add it to `docs/schemas/scene.schema.json`. The `SceneJsonSchema_DocumentsEveryBuiltInComponent` test enforces this.
5. Document it in `docs/ai/COMPONENTS.md`.

## Style
- C# latest, nullable enabled, file-scoped namespaces.
- JSON keys are camelCase.
- Validation codes are append-only.
