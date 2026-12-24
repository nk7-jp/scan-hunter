using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Tests;

public class ImagingTests
{
    private static readonly SKColor Cream = new(238, 232, 215);
    private static readonly SKColor Ink = new(50, 50, 55);
    private static readonly Paper A4 = Paper.ById("a4");

    [Theory]
    [InlineData(0, false)]
    [InlineData(2.3, false)]
    [InlineData(-4.1, false)]
    [InlineData(1.5, true)]
    [InlineData(-0.6, false)]
    public void 傾きを見つける(double degrees, bool vertical)
    {
        using var b = TestPages.New(210, 297, 150, SKColors.White);
        TestPages.Text(b, new SKRect(25, 30, 185, 260), 150, Ink, degrees, vertical);
        var a = PageAnalyzer.Analyze(b, 150, A4);
        Assert.InRange(a.SkewDegrees, degrees - 0.15, degrees + 0.15);
    }

    [Fact]
    public void 補正すると傾きが消える()
    {
        using var b = TestPages.New(210, 297, 200, SKColors.White);
        TestPages.Text(b, new SKRect(25, 30, 185, 260), 200, Ink, 3);
        var a = PageAnalyzer.Analyze(b, 200, A4);
        using var fixedPage = PageRenderer.Render(b, 200, a, new Corrections(), OutputColor.Gray, 0);
        Assert.InRange(PageAnalyzer.Analyze(fixedPage, 200, A4).SkewDegrees, -0.1, 0.1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(18)]
    public void 写真のような画像は回さない(int seed)
    {
        using var b = TestPages.New(210, 297, 100, SKColors.White);
        using (var c = new SKCanvas(b))
        {
            using var p = new SKPaint { IsAntialias = true };
            var rnd = new Random(seed);
            for (var i = 0; i < 400; i++)
            {
                p.Color = new SKColor((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
                c.DrawCircle(rnd.Next(b.Width), rnd.Next(b.Height), rnd.Next(5, 60), p);
            }
        }
        Assert.Equal(0, PageAnalyzer.Analyze(b, 100, A4).SkewDegrees);
    }

    [Theory]
    [InlineData(210, 297, "A4")]
    [InlineData(182, 257, "B5")]
    [InlineData(148, 210, "A5")]
    [InlineData(100, 148, "はがき")]
    [InlineData(80, 190, null)]
    public void 灰色の背景から紙を切り抜く(double w, double h, string? name)
    {
        using var b = TestPages.New(216, 355.6, 150, new SKColor(205, 205, 205));
        const float k = 150 / 25.4f;
        var left = (float)(216 - w) / 2;
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { Color = SKColors.White })
            c.DrawRect(left * k, 0, (float)w * k, (float)h * k, p);
        TestPages.Text(b, new SKRect(left + 10, 12, left + (float)w - 12, (float)h - 12), 150, Ink);
        var a = PageAnalyzer.Analyze(b, 150, Paper.Auto, fromFeeder: true);
        if (name != null) Assert.Equal(name, a.PaperLabel); else Assert.EndsWith("mm", a.PaperLabel);
        var tolerance = name == null ? 7 : 1.5;
        Assert.InRange(a.Crop.Width * 216, w - 1.5, w + tolerance);
        Assert.InRange(a.Crop.Height * 355.6, h - 1.5, h + tolerance);
    }

    [Fact]
    public void 背景も紙も白なら細い影の線で見つける()
    {
        using var b = TestPages.New(216, 297, 150, new SKColor(252, 252, 252));
        const float k = 150 / 25.4f;
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { Color = new SKColor(215, 215, 215), Style = SKPaintStyle.Stroke, StrokeWidth = 3 })
            c.DrawRect(2, 2, 148 * k, 210 * k, p);
        TestPages.Text(b, new SKRect(15, 15, 130, 190), 150, Ink);
        Assert.Equal("A5", PageAnalyzer.Analyze(b, 150, Paper.Auto).PaperLabel);
    }

    [Fact]
    public void 紙の端が分からなければ何も切り落とさない()
    {
        using var b = TestPages.New(216, 355.6, 150, SKColors.White);
        TestPages.Text(b, new SKRect(20, 20, 200, 180), 150, Ink);
        var a = PageAnalyzer.Analyze(b, 150, Paper.Auto, fromFeeder: true);
        Assert.Equal(CropBox.Full, a.Crop);
    }

    [Fact]
    public void 表の枠の外に文字があれば切り抜かない()
    {
        using var b = TestPages.New(216, 355.6, 150, SKColors.White);
        const float k = 150 / 25.4f;
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { Color = Ink, Style = SKPaintStyle.Stroke, StrokeWidth = 3 })
            c.DrawRect(30 * k, 60 * k, 120 * k, 100 * k, p);
        TestPages.Text(b, new SKRect(20, 20, 190, 50), 150, Ink);
        Assert.Equal(CropBox.Full, PageAnalyzer.Analyze(b, 150, Paper.Auto).Crop);
    }

    [Fact]
    public void サイズを選んだADFは中央を残す()
    {
        using var b = TestPages.New(216, 257, 100, SKColors.White);
        TestPages.Text(b, new SKRect(40, 20, 180, 230), 100, Ink);
        var crop = PageAnalyzer.Analyze(b, 100, Paper.ById("b5"), fromFeeder: true).Crop;
        Assert.InRange(crop.Width * 216, 181, 183);
        Assert.InRange(crop.Left + crop.Right, 0.999, 1.001);
        Assert.Equal(CropBox.Full, PageAnalyzer.Analyze(b, 100, Paper.ById("b5")).Crop);
    }

    [Fact]
    public void 白紙と小さな文字だけのページを見分ける()
    {
        using var blank = TestPages.New(210, 297, 150, Cream);
        // 裏写り程度のうすい文字と、1点のゴミは白紙とみなす
        TestPages.Text(blank, new SKRect(25, 30, 185, 260), 150, new SKColor(222, 216, 200));
        blank.SetPixel(500, 500, SKColors.Black);
        Assert.True(PageAnalyzer.Analyze(blank, 150, A4).IsBlank);

        using var few = TestPages.New(210, 297, 150, SKColors.White);
        TestPages.Text(few, new SKRect(100, 270, 107, 273), 150, Ink);
        Assert.False(PageAnalyzer.Analyze(few, 150, A4).IsBlank);
    }

    [Fact]
    public void 黄ばんだ紙はグレー_赤い印はカラーと判定する()
    {
        using var b = TestPages.New(210, 297, 150, Cream);
        TestPages.Text(b, new SKRect(25, 30, 185, 260), 150, Ink);
        Assert.False(PageAnalyzer.Analyze(b, 150, A4).IsColor);
        using (var c = new SKCanvas(b))
        using (var p = new SKPaint { Color = new SKColor(210, 40, 40) }) c.DrawCircle(900, 1500, 30, p);
        Assert.True(PageAnalyzer.Analyze(b, 150, A4).IsColor);
    }

    [Fact]
    public void 地色は白く_裏写りは消え_文字と蛍光ペンは残る()
    {
        using var b = TestPages.New(210, 297, 150, Cream);
        TestPages.Text(b, new SKRect(25, 30, 185, 100), 150, Ink);
        using (var c = new SKCanvas(b))
        {
            using var ghost = new SKPaint { Color = new SKColor(215, 210, 196) };
            c.DrawRect(300, 800, 60, 8, ghost);
            using var marker = new SKPaint { Color = new SKColor(238, 235, 110) };
            c.DrawRect(300, 1000, 200, 40, marker);
            using var ink = new SKPaint { Color = Ink };
            c.DrawRect(300, 1200, 60, 20, ink);
        }
        var a = PageAnalyzer.Analyze(b, 150, A4) with { SkewDegrees = 0 };
        using var o = PageRenderer.Render(b, 150, a, new Corrections { Whiten = 100, BleedThrough = 60 }, OutputColor.Color, 0);
        Assert.True(o.GetPixel(1000, 1500).Blue > 250);
        Assert.True(o.GetPixel(330, 804).Blue > 250);
        Assert.True(o.GetPixel(400, 1020).Blue < 160);
        Assert.True(o.GetPixel(330, 1210).Red < 60);
    }

    [Fact]
    public void 補正なしなら色は変わらない()
    {
        using var b = TestPages.New(100, 100, 100, new SKColor(120, 130, 140));
        var a = new PageAnalysis(3, new CropBox(0.1, 0.1, 0.5, 0.5), "A4", false, true);
        using var o = PageRenderer.Render(b, 100, a, Corrections.None, OutputColor.Color, 0);
        Assert.Equal((b.Width, b.Height), (o.Width, o.Height));
        Assert.Equal(new SKColor(120, 130, 140), o.GetPixel(50, 50));
    }

    [Fact]
    public void 回転と比べる画像の大きさがそろう()
    {
        using var b = TestPages.New(210, 297, 100, SKColors.White);
        b.SetPixel(0, 0, SKColors.Red);
        var a = new PageAnalysis(0, CropBox.Full, "A4", false, true);
        using var o = PageRenderer.Render(b, 100, a, Corrections.None, OutputColor.Color, 1);
        using var before = PageRenderer.RenderOriginal(b, a, Corrections.None, 1);
        Assert.Equal((b.Height, b.Width), (o.Width, o.Height));
        Assert.Equal((o.Width, o.Height), (before.Width, before.Height));
        Assert.Equal(SKColors.Red, o.GetPixel(o.Width - 1, 0));
    }

    [Fact]
    public void 白黒は2色だけになる()
    {
        using var b = TestPages.New(210, 297, 100, Cream);
        TestPages.Text(b, new SKRect(25, 30, 185, 260), 100, Ink);
        using var o = PageRenderer.Render(b, 100, PageAnalyzer.Analyze(b, 100, A4), new Corrections(), OutputColor.BlackWhite, 0);
        Assert.Subset(new HashSet<SKColor> { SKColors.Black, SKColors.White }, o.Pixels.ToHashSet());
    }
}
