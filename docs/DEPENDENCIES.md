# Dependencies and licenses

Reviewed 2026-12-18 (Microsoft.CodeAnalysis and Tmds.DBus.Protocol again on 2026-12-23) from the license metadata and files inside the installed NuGet packages (including indirect ones).
`dotnet list package --vulnerable` with `--include-transitive` reported no known vulnerabilities on 2026-12-23. This is not legal advice.

| Package | Version | Used for | License in the package |
|---|---|---|---|
| Avalonia (and Desktop, Fluent theme, ColorPicker, Inter font) | 11.2.3 | Editor UI | MIT |
| SkiaSharp, HarfBuzzSharp (through Avalonia) | 2.88.9, 7.3.0.3 | UI drawing and text | MIT |
| ANGLE natives (through Avalonia) | 2.1.22045 | UI graphics on Windows | BSD-style license file |
| Silk.NET (OpenGL, Windowing, Input, OpenAL) | 2.22.0 | Game window, graphics, input, sound | MIT |
| GLFW natives (through Silk.NET) | 3.4.0 | Windows and input | Zlib |
| **Silk.NET.OpenAL.Soft.Native** | 1.23.1 | Sound output | **LGPL-2.0-or-later** |
| NVorbis | 0.10.5 | OGG decoding | MIT |
| StbImageSharp, StbImageWriteSharp | 2.30.15, 1.16.7 | Image reading and writing | Public domain or MIT; public domain |
| Tmds.DBus.Protocol (through Avalonia, version set by us) | 0.21.3 | Linux desktop, not used on Windows | MIT |
| Microsoft.CodeAnalysis.CSharp | 5.13.0 | C# scripts | MIT |
| Box2D.NET | 3.1.654 | 2D physics (added 2026-12-20) | MIT |
| Jitter2 | 2.15.1, exactly | 3D physics (added 2026-12-25). New versions often change its API or results: try one with `RigidWorld3DTests` first | MIT |
| **Inter SemiBold** (font, as an image) | 3.019 | Text in games | SIL Open Font License 1.1 |
| xunit, Microsoft.NET.Test.Sdk, Avalonia.Headless.XUnit | 2.9.2, 17.12.0, 11.2.3 | Tests only | not reviewed (not distributed) |

The full notices are in `src/Engine/Tessera.Engine/Licenses/` (the game font's next to the font). They are copied to `licenses/` next to
the editor, the CLI and every exported game. `LicenseTests` fails when a shipped library or its version is missing from them, so
update `THIRD-PARTY-NOTICES.txt` together with a package. The license files of .NET come from its 10.0.16 runtime package.

Confirmed in the source repositories on 2026-12-21: StbImageSharp is public domain or MIT and StbImageWriteSharp public domain (both say so
in their README); Avalonia's Inter font is under the same SIL Open Font License as the game font. OpenAL Soft is LGPL 2 "or later", and
the notices use version 2.1. It ships as a separate, replaceable DLL: keep it that way (no static linking or single-file bundling that hides it).

## Before the first public release
1. The program icon (`src/Editor/Tessera.Editor/Assets/frankenstein.ico`) was made from a picture whose source and license are not
   recorded, and it resembles the classic film monster. Confirm the right to use it, or replace it. Games exported by the editor carry it too.

## Platforms
Only Windows 11 x64 has been run. The libraries also publish Linux and macOS binaries, but nothing here has been tested there.

Removed on 2026-12-20: Avalonia.AvaloniaEdit 11.1.0 (MIT). It was only used by the text code editor, which the editor no longer has.
