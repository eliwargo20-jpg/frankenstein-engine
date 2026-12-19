# Dependencies and licenses

Reviewed 2026-12-18 from the license metadata and files inside the installed NuGet packages (including indirect ones).
`dotnet list package --vulnerable` reported no known vulnerabilities in direct packages. This is not legal advice.

| Package | Version | Used for | License in the package |
|---|---|---|---|
| Avalonia (and Desktop, Fluent theme, ColorPicker, Inter font) | 11.2.3 | Editor UI | MIT |
| Avalonia.AvaloniaEdit | 11.1.0 | Code editor | MIT |
| SkiaSharp, HarfBuzzSharp (through Avalonia) | 2.88.9, 7.3.0.3 | UI drawing and text | MIT |
| ANGLE natives (through Avalonia) | 2.1.22045 | UI graphics on Windows | BSD-style license file |
| Silk.NET (OpenGL, Windowing, Input, OpenAL) | 2.22.0 | Game window, graphics, input, sound | MIT |
| GLFW natives (through Silk.NET) | 3.4.0 | Windows and input | Zlib |
| **Silk.NET.OpenAL.Soft.Native** | 1.23.1 | Sound output | **LGPL-2.0-or-later** |
| NVorbis | 0.10.5 | OGG decoding | MIT |
| **StbImageSharp, StbImageWriteSharp** | 2.30.15, 1.16.7 | Image reading and writing | **none stated in the package** |
| Microsoft.CodeAnalysis.CSharp | 4.11.0 | C# scripts | MIT |
| xunit, Microsoft.NET.Test.Sdk | 2.9.2, 17.12.0 | Tests only | not reviewed (not distributed) |

## Before the first public release
1. Ship a third-party notices file with the editor and with exported games. Neither has one today.
2. OpenAL Soft is LGPL. It ships as a separate, replaceable DLL; keep it that way (no static linking or single-file bundling
   that hides it) and include its license.
3. Confirm the Stb packages' license in their source repositories.
4. The Inter font has its own license; confirm it and include it.

## Platforms
Only Windows 11 x64 has been run. The libraries also publish Linux and macOS binaries, but nothing here has been tested there.
