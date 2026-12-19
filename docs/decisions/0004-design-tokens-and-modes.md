# 0004: Colors come from one file; beginner and advanced modes only change visibility

- **Status:** accepted (2026-12-18)

## Decision
- `Tokens.cs` is the only place that defines editor colors and fonts. `App` registers the tokens as XAML resources. Two palettes are
  separate on purpose: block categories (shared with the engine) and C# syntax colors.
- The first palette was the specification's. On 2026-12-19 the backgrounds, border and text were made darker and brighter respectively for
  more contrast, at the product owner's request; the accent and status colors are unchanged.
- JetBrains Mono is used when installed, otherwise the system's monospaced font. It is not bundled.
- The navigation rail lists only tools that work. Animation, UI designer and audio tools are added when they exist.
- Advanced Mode shows or hides tools (C#, 2D/3D switch, physics and 3D blocks, input map, project check). It never changes the
  project, and scripts that use advanced blocks work in both modes.
