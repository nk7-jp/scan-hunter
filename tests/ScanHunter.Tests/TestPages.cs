using SkiaSharp;

namespace ScanHunter.Tests;

/// <summary>テスト用の原稿を描く。</summary>
internal static class TestPages
{
    public static SKBitmap New(double wmm, double hmm, int dpi, SKColor fill)
    {
        var b = new SKBitmap(new SKImageInfo((int)Math.Round(wmm / 25.4 * dpi), (int)Math.Round(hmm / 25.4 * dpi), SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var c = new SKCanvas(b);
        c.Clear(fill);
        return b;
    }

    /// <summary>文字の行に見立てた細かい四角を並べる。</summary>
    public static void Text(SKBitmap b, SKRect mm, int dpi, SKColor ink, double degrees = 0, bool vertical = false)
    {
        using var c = new SKCanvas(b);
        c.RotateDegrees((float)degrees, b.Width / 2f, b.Height / 2f);
        c.Scale(dpi / 25.4f);
        using var p = new SKPaint { Color = ink, IsAntialias = true };
        var rnd = new Random(1);
        if (!vertical)
            for (var y = mm.Top; y < mm.Bottom; y += 7)
            for (var x = mm.Left; x < mm.Right; x += 3.6f)
            {
                if (rnd.Next(8) == 0) continue;
                c.DrawRect(x, y, 2.6f, 0.45f, p); c.DrawRect(x + rnd.Next(3) * 0.8f, y, 0.45f, 3, p); c.DrawRect(x, y + 2.6f, 2.2f, 0.4f, p);
            }
        else
            for (var x = mm.Left; x < mm.Right; x += 7)
            for (var y = mm.Top; y < mm.Bottom; y += 3.6f)
            {
                if (rnd.Next(8) == 0) continue;
                c.DrawRect(x, y, 0.45f, 2.6f, p); c.DrawRect(x, y + rnd.Next(3) * 0.8f, 3, 0.45f, p); c.DrawRect(x + 2.6f, y, 0.4f, 2.2f, p);
            }
    }

    public static byte[] Jpeg(SKBitmap b)
    {
        using var d = b.Encode(SKEncodedImageFormat.Jpeg, 90);
        return d.ToArray();
    }
}
