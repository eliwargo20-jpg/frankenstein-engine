using System.Runtime.InteropServices;
using Tessera.Core;

namespace Tessera.Runtime;

/// <summary>
/// Works around the Windows MAX_PATH (260 char) limit for native DLL loading. When the engine is installed in a deeply
/// nested folder, LoadLibrary fails with error 206 for runtimes/&lt;rid&gt;/native/*.dll (GLFW, Skia, ...). In that case
/// the native libraries are copied to a short per-version folder under %TEMP% and preloaded, so later loads by name
/// resolve to the already-loaded modules.
/// </summary>
public static class NativeLibraries
{
    private const int SafePathLength = 240;
    private static bool _done;

    /// <summary>Call once at process start, before any windowing or UI library is used.</summary>
    public static void PreloadIfPathTooLong()
    {
        if (_done || !OperatingSystem.IsWindows()) return;
        _done = true;
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.X86 => "win-x86",
            Architecture.Arm64 => "win-arm64",
            _ => null,
        };
        if (arch is null) return;
        var nativeDir = Path.Combine(AppContext.BaseDirectory, "runtimes", arch, "native");
        if (!Directory.Exists(nativeDir)) return;

        foreach (var dll in Directory.GetFiles(nativeDir, "*.dll"))
        {
            if (dll.Length < SafePathLength) continue;
            try
            {
                var info = new FileInfo(dll);
                var shortDir = Path.Combine(Path.GetTempPath(), "tessera-native", $"{EngineInfo.Version}-{arch}-{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}");
                Directory.CreateDirectory(shortDir);
                var copy = Path.Combine(shortDir, info.Name);
                if (!File.Exists(copy) || new FileInfo(copy).Length != info.Length) File.Copy(dll, copy, overwrite: true);
                NativeLibrary.Load(copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException)
            {
                Console.Error.WriteLine($"[warning] native: could not preload {Path.GetFileName(dll)}: {ex.Message}");
            }
        }
    }
}
