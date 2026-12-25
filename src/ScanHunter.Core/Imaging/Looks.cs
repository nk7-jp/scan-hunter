using SkiaSharp;

namespace ScanHunter.Core.Imaging;

/// <summary>仕上がりの選択肢。色と濃さだけを決め、傾き・向き・切り抜きは変えない。</summary>
public sealed record Look(string Name, string Tip, Corrections Tone)
{
    public static readonly IReadOnlyList<Look> All =
    [
        new("おすすめ", "紙を白く、文字を少し濃く。ふつうの書類に", new Corrections()),
        new("くっきり", "うすい文字や、裏写りの強い紙に", new Corrections { Whiten = 100, BleedThrough = 70, TextDarken = 50, Contrast = 15 }),
        new("写真", "地色は変えず、少しだけ鮮やかに。写真や絵に", new Corrections { Whiten = 0, BleedThrough = 0, TextDarken = 8, Contrast = 10 }),
        new("そのまま", "読み取ったままの色", Corrections.None),
    ];

    public Corrections ApplyTo(Corrections c) => c with
    {
        Whiten = Tone.Whiten, BleedThrough = Tone.BleedThrough, TextDarken = Tone.TextDarken, Brightness = Tone.Brightness, Contrast = Tone.Contrast,
    };

    public bool Matches(Corrections c) => ApplyTo(c) == c;
}

/// <summary>仕上がりごとの見本の画像を作る。</summary>
public static class LookSamples
{
    public const int Width = 276, Height = 168;

    /// <summary>ページの中身がいちばん多いところを、同じ場所で切り出して並べる。</summary>
    public static IReadOnlyList<SKBitmap> Render(SKBitmap src, double dpi, PageAnalysis a, Corrections c, OutputColor color, int quarterTurns)
    {
        // 文字が読める程度の大きさに縮めてから切り出す
        using var small = PageRenderer.Shrink(src, 1000);
        var d = dpi * small.Width / src.Width;
        var at = SKRectI.Empty;
        using (var plain = PageRenderer.Render(small, d, a, Look.All[^1].ApplyTo(c), color == OutputColor.BlackWhite ? OutputColor.Gray : color, quarterTurns))
            at = Busiest(plain);
        return Look.All.Select(l =>
        {
            using var page = PageRenderer.Render(small, d, a, l.ApplyTo(c), color, quarterTurns);
            return Cut(page, at);
        }).ToList();
    }

    /// <summary>まだスキャンしていないときの見本。黄ばんで裏写りのある紙。</summary>
    public static IReadOnlyList<SKBitmap> RenderExample()
    {
        using var page = new SKBitmap(Pixels.Info(Width, Height));
        using (var c = new SKCanvas(page))
        {
            c.Clear(new SKColor(236, 228, 208));
            using var ink = new SKPaint { IsAntialias = true, Color = new SKColor(214, 205, 185) };
            for (var y = 26; y < Height; y += 24) c.DrawRect(40, y, 210 - y % 5 * 18, 8, ink); // 裏の文字
            ink.Color = new SKColor(92, 88, 82);
            c.DrawRoundRect(18, 16, 96, 15, 2, 2, ink);
            for (var i = 0; i < 5; i++) c.DrawRect(18, 48 + i * 22, i == 4 ? 70 : 138, 6, ink);
            ink.Color = new SKColor(150, 178, 196); c.DrawRect(174, 48, 84, 94, ink);
            ink.Color = new SKColor(232, 176, 84); c.DrawCircle(236, 70, 10, ink);
            ink.Color = new SKColor(96, 140, 98);
            using var path = SKPath.ParseSvgPathData("M174,142 L174,118 L202,90 L224,116 L238,102 L258,122 L258,142 Z");
            c.DrawPath(path, ink);
        }
        // 紙の大きさに合わせた見積もりは要らないので、地色の推定がなじむ解像度にしておく
        return Look.All.Select(l => PageRenderer.Render(page, 60, new PageAnalysis(0, CropBox.Full, null, false, true), l.ApplyTo(Corrections.None), OutputColor.Color, 0)).ToList();
    }

    private static SKRectI Busiest(SKBitmap b)
    {
        var gray = Pixels.ToGray(b);
        int w = Math.Min(Width, b.Width), h = Math.Min(Height, b.Height);
        var best = (Score: -1L, X: 0, Y: 0);
        for (var y = 0; y <= b.Height - h; y += 24)
            for (var x = 0; x <= b.Width - w; x += 24)
            {
                long score = 0;
                for (var j = y; j < y + h; j += 3)
                    for (var i = x + 3; i < x + w; i += 3)
                        score += Math.Abs(gray[j * b.Width + i] - gray[j * b.Width + i - 3]);
                if (score > best.Score) best = (score, x, y);
            }
        return new SKRectI(best.X, best.Y, best.X + w, best.Y + h);
    }

    private static SKBitmap Cut(SKBitmap page, SKRectI at)
    {
        var dst = new SKBitmap(Pixels.Info(Width, Height));
        using var c = new SKCanvas(dst);
        c.Clear(SKColors.White);
        using var img = SKImage.FromPixels(page.PeekPixels());
        c.DrawImage(img, (Width - at.Width) / 2f - at.Left, (Height - at.Height) / 2f - at.Top);
        return dst;
    }
}
