using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Tessera.Editor;

/// <summary>The program's logo in black and white, for use inside the editor. The colored original is the program icon.</summary>
public static class Logo
{
    private static Bitmap? _picture;

    public static Bitmap Picture => _picture ??= new Bitmap(AssetLoader.Open(new Uri("avares://FrankensteinEngine/Assets/logo.png")));

    public static Image Make(double size)
    {
        var image = new Image { Source = Picture, Width = size, Height = size };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        AutomationProperties.SetName(image, "Frankenstein Engine logo");
        return image;
    }
}
