# 0002: The product is Frankenstein Engine; internal names stay Tessera

- **Status:** accepted (2026-12-18)

## Decision
People see "Frankenstein Engine" everywhere: window titles, dialogs, home screen, CLI help, `FrankensteinEngine.exe`,
the `Documents/Frankenstein Projects` folder, the `.frankpack` package. These internal names do not change:
`Tessera.*` namespaces and assemblies, `Tessera.sln`, the `tessera` command, `.gameproj`, the `.tessera` project folder,
validation codes (`TS1xxx`), and the trusted-projects list in `%APPDATA%/Tessera`.

## Why
C# scripts in users' projects say `using Tessera...`, and scripts and agents call `tessera`. Renaming them would break
existing projects for no benefit to users.

## Consequences
- Editor settings moved to `%APPDATA%/Frankenstein Engine/editor.json`. The old file is read until the new one exists and is
  never changed.
- A later rename of the internals needs a migration and a compatibility layer.
