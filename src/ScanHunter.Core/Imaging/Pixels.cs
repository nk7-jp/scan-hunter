using SkiaSharp;

namespace ScanHunter.Core.Imaging;

internal static class Pixels
{
    private const int MinSide = 8;
    private const long MaxPixels = 300_000_000; // A3 を 1200dpi で読んでも収まる

    public static SKImageInfo Info(int w, int h) => new(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);

    public static SKBitmap Decode(byte[] data)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data))
                          ?? throw new InvalidDataException("スキャナーから届いた画像を読めませんでした。");
        var info = Info(codec.Info.Width, codec.Info.Height);
        if (info.Width < MinSide || info.Height < MinSide || (long)info.Width * info.Height > MaxPixels)
            throw new InvalidDataException($"スキャナーから届いた画像の大きさがおかしいため、読めませんでした（{info.Width}×{info.Height}）。");
        var bmp = new SKBitmap();
        if (!bmp.TryAllocPixels(info))
        {
            bmp.Dispose();
            throw new InvalidDataException("メモリーが足りないため、スキャナーから届いた画像を開けませんでした。");
        }
        var result = codec.GetPixels(info, bmp.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bmp.Dispose();
            throw new InvalidDataException($"スキャナーから届いた画像を読めませんでした（{result}）。");
        }
        return bmp;
    }

    public static SKBitmap Resize(SKBitmap src, int w, int h)
    {
        var dst = new SKBitmap(Info(Math.Max(1, w), Math.Max(1, h)));
        using var img = SKImage.FromPixels(src.PeekPixels());
        using var canvas = new SKCanvas(dst);
        canvas.DrawImage(img, new SKRect(0, 0, dst.Width, dst.Height),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return dst;
    }

    public static int Lum(int b, int g, int r) => (r * 77 + g * 150 + b * 29) >> 8;

    /// <summary>輝度だけの配列にする。</summary>
    public static unsafe byte[] ToGray(SKBitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height, stride = bmp.RowBytes;
        var gray = new byte[w * h];
        var p = (byte*)bmp.GetPixels();
        for (var y = 0; y < h; y++)
        {
            var row = p + (long)y * stride;
            for (var x = 0; x < w; x++) gray[y * w + x] = (byte)Lum(row[x * 4], row[x * 4 + 1], row[x * 4 + 2]);
        }
        return gray;
    }
}
