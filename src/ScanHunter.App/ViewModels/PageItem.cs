using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ScanHunter.App.Services;
using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.App.ViewModels;

/// <summary>スキャンした1ページ。元画像は一時フォルダーに届いたまま置き、補正は設定値として持つ。</summary>
public sealed partial class PageItem : ObservableObject, IDisposable
{
    private readonly string _file;
    public int Dpi { get; }
    public PageAnalysis Analysis { get; }
    public ColorChoice ColorChoice { get; }

    [ObservableProperty] public partial int Number { get; set; }
    [ObservableProperty] public partial Bitmap? Thumbnail { get; private set; }
    /// <summary>保存に含めるか</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Dim))] public partial bool Included { get; set; }
    [ObservableProperty] public partial Corrections Corrections { get; set; }
    /// <summary>補正を一旦オフにしているか</summary>
    [ObservableProperty] public partial bool IsPlain { get; set; }
    /// <summary>表示と保存に使う補正。オフの間も、向きと切り抜きは残す（ページが動かず、前後を見比べやすい）</summary>
    public Corrections Effective => IsPlain ? Corrections.WithoutTone() : Corrections;
    [ObservableProperty] public partial int Turns { get; set; }

    /// <summary>自動で直した分と、手で回した分を合わせた回数</summary>
    public int AllTurns => Turns + (Corrections.AutoTurn ? Analysis.TurnsToFix : 0);

    public double Dim => Included ? 1 : 0.4;
    public OutputColor Color => OutputColors.Resolve(ColorChoice, Analysis);
    public string Label => string.Join("・", new[]
    {
        Analysis.PaperLabel ?? "サイズ不明",
        Color switch { OutputColor.Color => "カラー", OutputColor.Gray => "モノクロ", _ => "白黒" },
        Analysis.IsBlank ? "白紙" : null,
    }.OfType<string>());

    private PageItem(string file, int dpi, PageAnalysis analysis, ColorChoice color, Corrections c, bool included)
        => (_file, Dpi, Analysis, ColorChoice, Corrections, Included) = (file, dpi, analysis, color, c, included);

    /// <summary>届いた画像を一時フォルダーに置き、傾きやサイズを調べる。</summary>
    public static PageItem Create(ScannedPage page, ScanSettings s, Corrections c, bool plain, bool skipBlank, string tempDir, string? frontLabel = null)
    {
        using var bmp = PageRenderer.Decode(page.Data);
        var analysis = PageAnalyzer.Analyze(bmp, page.Dpi, s.Paper, page.FromFeeder, s.StandardSizes, page.IsBack ? frontLabel : null);
        var file = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
        File.WriteAllBytes(file, page.Data);
        var item = new PageItem(file, page.Dpi, analysis, s.Color, c, !(skipBlank && analysis.IsBlank));
        item.IsPlain = plain;
        item.Thumbnail = item.MakeThumbnail(bmp);
        return item;
    }

    public SKBitmap LoadOriginal() => PageRenderer.Decode(File.ReadAllBytes(_file));

    private Bitmap MakeThumbnail(SKBitmap original)
    {
        using var small = PageRenderer.Shrink(original, 520);
        using var r = PageRenderer.Render(small, Dpi * (double)small.Width / original.Width, Analysis, Effective, Color, AllTurns);
        return r.ToAvalonia();
    }

    public async Task RefreshThumbnailAsync()
    {
        var t = await Task.Run(() => { using var o = LoadOriginal(); return MakeThumbnail(o); });
        Thumbnail = t;
    }

    public ExportPage ToExport()
    {
        var (c, turns) = (Effective, AllTurns);
        return new ExportPage(() => { using var o = LoadOriginal(); return PageRenderer.Render(o, Dpi, Analysis, c, Color, turns); }, Dpi, Color);
    }

    public void Dispose()
    {
        try { File.Delete(_file); } catch (IOException) { }
    }
}
