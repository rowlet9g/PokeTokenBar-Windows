using System.Windows;
using System.Windows.Media.Imaging;

namespace PokeTokenBar.Windows;

public static class EggSprite
{
    public static BitmapSource Source { get; } = Load();

    private static BitmapSource Load()
    {
        var resource = System.Windows.Application.GetResourceStream(new Uri(
            "pack://application:,,,/PokeTokenBar.Windows;component/Assets/egg.png"))
            ?? throw new InvalidOperationException("The bundled egg sprite is missing.");
        using var stream = resource.Stream;
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        // The pinned 96x96 PNG contains a 28x30 egg. Crop only its transparent
        // margins at display time; keep the original asset and pixel art intact.
        var cropped = new CroppedBitmap(bitmap, new Int32Rect(34, 34, 28, 30));
        cropped.Freeze();
        return cropped;
    }
}
