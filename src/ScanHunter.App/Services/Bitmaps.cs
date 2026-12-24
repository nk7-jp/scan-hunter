using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace ScanHunter.App.Services;

internal static class Bitmaps
{
    public static Bitmap ToAvalonia(this SKBitmap b) => new(
        PixelFormat.Bgra8888, AlphaFormat.Opaque, b.GetPixels(), new PixelSize(b.Width, b.Height), new Vector(96, 96), b.RowBytes);
}
