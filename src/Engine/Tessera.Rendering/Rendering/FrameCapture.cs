using Silk.NET.OpenGL;
using StbImageWriteSharp;

namespace Tessera.Rendering;

/// <summary>Reads the current framebuffer and saves it as a PNG (used by 'tessera run --screenshot' for automated checks).</summary>
public static unsafe class FrameCapture
{
    public static void SavePng(GL gl, int width, int height, string path)
    {
        var pixels = new byte[width * height * 4];
        gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        fixed (byte* p = pixels)
            gl.ReadPixels(0, 0, (uint)width, (uint)height, PixelFormat.Rgba, PixelType.UnsignedByte, p);

        // OpenGL's origin is bottom-left; PNG rows go top-down.
        var flipped = new byte[pixels.Length];
        int row = width * 4;
        for (int y = 0; y < height; y++)
            System.Buffer.BlockCopy(pixels, y * row, flipped, (height - 1 - y) * row, row);
        for (int i = 3; i < flipped.Length; i += 4) flipped[i] = 255; // opaque

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(path);
        new ImageWriter().WritePng(flipped, width, height, ColorComponents.RedGreenBlueAlpha, stream);
    }
}
