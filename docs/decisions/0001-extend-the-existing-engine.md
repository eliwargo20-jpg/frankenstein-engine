# 0001: Extend the existing C# engine

- **Status:** accepted (chosen by the project owner, 2026-12-18)

## Context
The specification recommends Rust, Tauri, React, Blockly and Monaco, and allows justified alternatives. The repository
already held a working engine ("Tessera": .NET 8, Avalonia, OpenGL through Silk.NET) with an editor, a 2D/3D runtime,
block programming, C# scripting, a CLI, versioned project files and 479 tests.

## Decision
Keep that engine, give it the Frankenstein Engine identity, and close the gaps against the specification.

## Consequences
- Working features and existing projects are kept. No second engine has to catch up with the first.
- Blockly and Monaco are not used. The block editor is our own; the code editor is AvaloniaEdit.
- Blocks to code works one way only (generated, read-only C#). Two-way editing (Phase 5) still needs a grammar and a parser
  over the block document, which is the single source of truth.
- The physics engine has no rotation and needs replacing or extending in Phase 6.
- Mobile export is less proven on this stack. It must be tried on a device before Phase 9 promises it.
