using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Tests;

/// <summary>Pages の画像は 150dpi で、どれも正しい向き。学習に使っていない書体で作ってある（tools/orientation）。</summary>
public class OrientationTests
{
    private static SKBitmap Load(string name, int turns)
    {
        using var b = PageRenderer.Decode(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Pages", name)));
        var none = new PageAnalysis(0, CropBox.Full, null, false, false);
        return PageRenderer.Render(b, 150, none, Corrections.None, OutputColor.Color, turns);
    }

    [Theory]
    [InlineData("yoko.jpg")]
    [InlineData("tate.jpg")]
    [InlineData("en.jpg")]
    [InlineData("table.jpg")]
    public void 横書きも縦書きも正しい向きに戻す(string name)
    {
        for (var turned = 0; turned < 4; turned++)
        {
            using var b = Load(name, turned);
            var a = PageAnalyzer.Analyze(b, 150, Paper.ById("a4"));
            Assert.Equal((4 - turned) % 4, a.TurnsToFix);
        }
    }

    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("shapes.jpg")]
    public void 文字のないページは回さない(string name)
    {
        for (var turned = 0; turned < 4; turned++)
        {
            using var b = Load(name, turned);
            Assert.Equal(0, PageAnalyzer.Analyze(b, 150, Paper.ById("a4")).TurnsToFix);
        }
    }

    [Fact]
    public void 解像度が違っても同じように判定する()
    {
        using var b = Load("yoko.jpg", 1);
        foreach (var dpi in new[] { 100, 300, 600 })
        {
            using var r = PageRenderer.Shrink(b, b.Height);
            using var s = new SKBitmap(b.Width * dpi / 150, b.Height * dpi / 150, SKColorType.Bgra8888, SKAlphaType.Opaque);
            Assert.True(r.ScalePixels(s, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)));
            Assert.Equal(3, PageAnalyzer.Analyze(s, dpi, Paper.ById("a4")).TurnsToFix);
        }
    }
}
