using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.Tests;

public sealed class ExportTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("scanhunter").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static ExportPage Page(OutputColor color = OutputColor.Color) => new(() =>
    {
        var b = TestPages.New(210, 297, 100, SKColors.White);
        TestPages.Text(b, new SKRect(25, 30, 185, 260), 100, SKColors.Black);
        return b;
    }, 100, color);

    [Fact]
    public void PDFは実寸の複数ページになる()
    {
        var f = Assert.Single(PageExporter.Save([Page(), Page(OutputColor.Gray), Page(OutputColor.BlackWhite)], _dir, "a", FileFormat.Pdf));
        var text = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(f));
        Assert.StartsWith("%PDF", text);
        Assert.Contains("/Count 3", text);
        var box = System.Text.RegularExpressions.Regex.Match(text, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.InRange(double.Parse(box.Groups[1].Value), 594, 597);
        Assert.InRange(double.Parse(box.Groups[2].Value), 841, 843);
        Assert.Contains("/DCTDecode", text);
    }

    [Theory]
    [InlineData(FileFormat.Jpeg, "x_001.jpg")]
    [InlineData(FileFormat.Png, "x_001.png")]
    public void 画像は1ページ1ファイル(FileFormat format, string first)
    {
        var files = PageExporter.Save([Page(), Page(OutputColor.Gray)], _dir, "x", format);
        Assert.Equal(2, files.Count);
        Assert.Equal(first, Path.GetFileName(files[0]));
        foreach (var f in files) { using var b = SKBitmap.Decode(f); Assert.Equal(827, b.Width); }
    }

    [Fact]
    public void 同じ名前は上書きしない()
    {
        File.WriteAllText(Path.Combine(_dir, "a.pdf"), "元のファイル");
        var f = PageExporter.Save([Page()], _dir, "a", FileFormat.Pdf);
        Assert.Equal("a (2).pdf", Path.GetFileName(f[0]));
        Assert.Equal("元のファイル", File.ReadAllText(Path.Combine(_dir, "a.pdf")));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Theory]
    [InlineData(FileFormat.Pdf)]
    [InlineData(FileFormat.Jpeg)]
    public void 書き込めないフォルダーなら例外にする(FileFormat format)
    {
        if (OperatingSystem.IsWindows()) return; // フォルダーを読み取り専用にする方法が違う
        var folder = OperatingSystem.IsLinux() ? "/proc/self" : _dir; // root で動かしても書けない場所
        if (!OperatingSystem.IsLinux()) File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var e = Record.Exception(() => PageExporter.Save([Page()], folder, "a", format));
            Assert.True(e is IOException or UnauthorizedAccessException, $"{e}");
        }
        finally { if (!OperatingSystem.IsLinux()) File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }

    [Fact]
    public void 途中で失敗したら何も残さない()
    {
        var bad = new ExportPage(() =>
        {
            Assert.Empty(Directory.GetFiles(_dir)); // 書きかけを保存先に置かない
            throw new InvalidDataException();
        }, 100, OutputColor.Color);
        Assert.Throws<InvalidDataException>(() => PageExporter.Save([Page(), bad], _dir, "a", FileFormat.Pdf));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData("請求書_{日付}", "請求書_2026-12-25")]
    [InlineData("a/b:c", "a_b_c")]
    [InlineData("", "スキャン_2026-12-25_021500")]
    public void ファイル名を作る(string template, string expected) =>
        Assert.Equal(expected, PageExporter.ExpandName(template, new DateTime(2026, 12, 25, 2, 15, 0)));
}
