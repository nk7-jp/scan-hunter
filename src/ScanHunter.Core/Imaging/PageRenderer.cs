using SkiaSharp;

namespace ScanHunter.Core.Imaging;

/// <summary>元画像と補正の強さから、見せる画像・保存する画像を作る。</summary>
public static class PageRenderer
{
    public static SKBitmap Decode(byte[] data) => Pixels.Decode(data);

    /// <summary>長いほうの辺が maxSide 以下になるよう縮める。もともと小さければ複製を返す。</summary>
    public static SKBitmap Shrink(SKBitmap src, int maxSide)
    {
        var k = Math.Min(1.0, (double)maxSide / Math.Max(src.Width, src.Height));
        return Pixels.Resize(src, (int)Math.Round(src.Width * k), (int)Math.Round(src.Height * k));
    }

    /// <summary>補正した画像。</summary>
    public static SKBitmap Render(SKBitmap src, double dpi, PageAnalysis a, Corrections c, OutputColor color, int quarterTurns)
    {
        var bmp = Geometry(src, a, c, c.Deskew, SKColors.White);
        Tone(bmp, dpi, c, color);
        if (c.Crop && a.EdgeCleanMm > 0) CleanEdges(bmp, (int)Math.Ceiling(a.EdgeCleanMm / 25.4 * dpi));
        return Turn(bmp, quarterTurns);
    }

    /// <summary>
    /// 比べる相手になる補正前の画像。切り抜きと回転だけそろえるので、補正後と同じ位置に重なる。
    /// 傾きと色は元のまま。
    /// </summary>
    public static SKBitmap RenderOriginal(SKBitmap src, PageAnalysis a, Corrections c, int quarterTurns)
        => Turn(Geometry(src, a, c, false, SKColors.LightGray), quarterTurns);

    private static SKBitmap Geometry(SKBitmap src, PageAnalysis a, Corrections c, bool deskew, SKColor fill)
    {
        var box = c.Crop ? a.Crop : CropBox.Full;
        int w = Math.Max(1, (int)Math.Round(box.Width * src.Width)), h = Math.Max(1, (int)Math.Round(box.Height * src.Height));
        var dst = new SKBitmap(Pixels.Info(w, h));
        using var img = SKImage.FromPixels(src.PeekPixels());
        using var canvas = new SKCanvas(dst);
        canvas.Clear(fill);
        canvas.Translate(-(float)Math.Round(box.Left * src.Width), -(float)Math.Round(box.Top * src.Height));
        var rotate = deskew && a.SkewDegrees != 0;
        if (rotate) canvas.RotateDegrees(-(float)a.SkewDegrees, src.Width / 2f, src.Height / 2f);
        canvas.DrawImage(img, 0, 0, rotate ? new SKSamplingOptions(SKCubicResampler.CatmullRom) : new SKSamplingOptions(SKFilterMode.Nearest));
        return dst;
    }

    private static void CleanEdges(SKBitmap bmp, int px)
    {
        using var canvas = new SKCanvas(bmp);
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = false };
        canvas.DrawRect(0, 0, bmp.Width, px, white);
        canvas.DrawRect(0, bmp.Height - px, bmp.Width, px, white);
        canvas.DrawRect(0, 0, px, bmp.Height, white);
        canvas.DrawRect(bmp.Width - px, 0, px, bmp.Height, white);
    }

    private static SKBitmap Turn(SKBitmap src, int quarterTurns)
    {
        var q = ((quarterTurns % 4) + 4) % 4;
        if (q == 0) return src;
        using (src)
        {
            var dst = new SKBitmap(q == 2 ? Pixels.Info(src.Width, src.Height) : Pixels.Info(src.Height, src.Width));
            using var img = SKImage.FromPixels(src.PeekPixels());
            using var canvas = new SKCanvas(dst);
            canvas.Translate(dst.Width / 2f, dst.Height / 2f);
            canvas.RotateDegrees(90 * q);
            canvas.DrawImage(img, -src.Width / 2f, -src.Height / 2f, new SKSamplingOptions(SKFilterMode.Nearest));
            return dst;
        }
    }

    private static unsafe void Tone(SKBitmap bmp, double dpi, Corrections c, OutputColor color)
    {
        var bw = color == OutputColor.BlackWhite;
        if (c is { Whiten: 0, BleedThrough: 0, TextDarken: 0, Brightness: 0, Contrast: 0 } && color == OutputColor.Color) return;

        var needBg = c.Whiten > 0 || c.BleedThrough > 0 || bw;
        var bg = needBg ? BackgroundMap.Estimate(bmp, dpi) : null;
        int w = bmp.Width, h = bmp.Height, stride = bmp.RowBytes;
        var whiten = c.Whiten / 100f;
        var bleed = c.BleedThrough / 100f;
        var bleedFrom = 250 - 110 * bleed;
        var lut = ToneLut(c);
        var basePtr = (nint)bmp.GetPixels();

        Parallel.For(0, h, () => (new float[w], new float[w], new float[w]), (y, _, buf) =>
        {
            var (bb, bgr, br) = buf;
            bg?.Row(y, w, bb, bgr, br);
            var p = (byte*)basePtr + (long)y * stride;
            for (var x = 0; x < w; x++, p += 4)
            {
                float b = p[0], g = p[1], r = p[2];
                if (bg != null)
                {
                    float kb = 255 / bb[x], kg = 255 / bgr[x], kr = 255 / br[x];
                    // nb,ng,nr: 地色を白とみなしたときの値。裏写りの判定はこちらで行う
                    float nb = b * kb, ng = g * kg, nr = r * kr;
                    b *= 1 + (kb - 1) * whiten; g *= 1 + (kg - 1) * whiten; r *= 1 + (kr - 1) * whiten;
                    if (bleed > 0)
                    {
                        var nl = nr * 0.299f + ng * 0.587f + nb * 0.114f;
                        if (nl > bleedFrom)
                        {
                            var chroma = Math.Max(nb, Math.Max(ng, nr)) - Math.Min(nb, Math.Min(ng, nr));
                            // うすくても色の付いたもの（蛍光ペンなど）は残す
                            var t = Math.Clamp((nl - bleedFrom) / 30, 0, 1) * Math.Clamp(1 - (chroma - 25) / 30, 0, 1);
                            float tb = bb[x] * (1 + (kb - 1) * whiten), tg = bgr[x] * (1 + (kg - 1) * whiten), tr = br[x] * (1 + (kr - 1) * whiten);
                            b += (tb - b) * t; g += (tg - g) * t; r += (tr - r) * t;
                        }
                    }
                    if (bw)
                    {
                        var nl = nr * 0.299f + ng * 0.587f + nb * 0.114f;
                        p[0] = p[1] = p[2] = lut[(int)Math.Clamp(nl, 0, 255)] < 150 ? (byte)0 : (byte)255;
                        continue;
                    }
                }
                int ib = lut[(int)Math.Clamp(b + 0.5f, 0, 255)], ig = lut[(int)Math.Clamp(g + 0.5f, 0, 255)], ir = lut[(int)Math.Clamp(r + 0.5f, 0, 255)];
                if (color == OutputColor.Gray) ib = ig = ir = Pixels.Lum(ib, ig, ir);
                p[0] = (byte)ib; p[1] = (byte)ig; p[2] = (byte)ir;
            }
            return buf;
        }, _ => { });
    }

    private static byte[] ToneLut(Corrections c)
    {
        var black = 100.0 * c.TextDarken / 100;
        var gamma = Math.Pow(2, -c.Brightness / 100.0);
        var gain = c.Contrast >= 0 ? 1 + c.Contrast / 100.0 * 1.5 : 1 + c.Contrast / 100.0 * 0.7;
        var lut = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var v = Math.Max(0, (i - black) / (255 - black));
            v = Math.Pow(v, gamma);
            v = (v - 0.5) * gain + 0.5;
            lut[i] = (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        }
        return lut;
    }
}
