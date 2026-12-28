using ScanHunter.Core;
using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;

namespace ScanHunter.Web;

/// <summary>スキャンした1ページ。画像は作業フォルダーに届いたまま置き、補正は設定値として持つ。</summary>
public sealed record DeskPage(string Id, int Dpi, double SmallDpi, PageAnalysis Analysis, ColorChoice ColorChoice)
{
    public Corrections Corrections { get; init; } = new();
    /// <summary>保存に含めるか</summary>
    public bool Included { get; init; } = true;
    /// <summary>手で回した分（時計回り、90度単位）</summary>
    public int Turns { get; init; }

    public int AllTurns => Turns + (Corrections.AutoTurn ? Analysis.TurnsToFix : 0);
    public OutputColor Color => OutputColors.Resolve(ColorChoice, Analysis);

    /// <summary>補正を一旦オフにしている間も、向きと切り抜きは残す</summary>
    public Corrections Effective(bool on) => on ? Corrections : Corrections.WithoutTone();

    public string Label => string.Join("・", new[]
    {
        Analysis.PaperLabel ?? "サイズ不明",
        Color switch { OutputColor.Color => "カラー", OutputColor.Gray => "モノクロ", _ => "白黒" },
        Analysis.IsBlank ? "白紙" : null,
    }.OfType<string>());
}

/// <summary>次に開いたときも残すもの。どの端末で開いても、同じ書類の続きになる。</summary>
public sealed record DeskState
{
    public ScanSettings Scan { get; init; } = new();
    /// <summary>次のスキャンに使う補正。「このページだけ」の変更は入れない</summary>
    public Corrections Corrections { get; init; } = new();
    public bool CorrectionsOn { get; init; } = true;
    public bool SkipBlankPages { get; init; } = true;
    public string NameTemplate { get; init; } = PageExporter.DefaultNameTemplate;
    public IReadOnlyList<Preset> Presets { get; init; } = Preset.Defaults;
    public IReadOnlyList<DeskPage> Pages { get; init; } = [];
    public bool Saved { get; init; } = true;
    /// <summary>保存したファイルをサーバーに残す日数。0 なら自動では消さない</summary>
    public int KeepDays { get; init; } = 7;
    /// <summary>保存したら、押した端末にもダウンロードする</summary>
    public bool DownloadOnSave { get; init; } = true;
}

/// <summary>スキャンの進み具合の1行</summary>
/// <param name="Mark">「…」進行中、「✓」済み、「✕」失敗</param>
public sealed record ScanStep(string Text, string Mark, string? Done = null);

public sealed record SavingProgress(int Done, int Total);
