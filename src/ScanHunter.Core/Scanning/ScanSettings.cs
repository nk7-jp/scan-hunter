namespace ScanHunter.Core.Scanning;

public enum PaperSource { Auto, Platen, Feeder }
public enum ColorChoice { Auto, Color, Gray, BlackWhite }
public enum FileFormat { Pdf, Jpeg, Png }

/// <summary>紙のサイズ（縦置き、mm）。Auto は読み取り範囲いっぱいで読み、あとから紙の端で切り抜く。</summary>
public sealed record Paper(string Id, string Name, double WidthMm, double HeightMm, bool AutoCrop = false)
{
    public static readonly Paper Auto = new("auto", "自動", 0, 0, AutoCrop: true);

    public static readonly IReadOnlyList<Paper> All =
    [
        Auto,
        new("a4", "A4", 210, 297),
        new("a5", "A5", 148, 210),
        new("b5", "B5", 182, 257),
        new("a6", "A6", 105, 148),
        new("hagaki", "はがき", 100, 148),
        new("card", "名刺", 91, 55),
        // 幅は 58mm か 80mm が多く、長さはまちまち。少し広く読んで紙の端で切り抜く
        new("receipt", "レシート", 100, 297, AutoCrop: true),
        new("letter", "レター", 215.9, 279.4),
        new("legal", "リーガル", 215.9, 355.6),
    ];

    public static Paper ById(string? id) => All.FirstOrDefault(p => p.Id == id) ?? Auto;
}

public sealed record ScanSettings
{
    public string PaperId { get; init; } = "auto";
    /// <summary>サイズ自動のとき、A4 や A5 などの定型サイズを基本に決める</summary>
    public bool StandardSizes { get; init; } = true;
    public PaperSource Source { get; init; } = PaperSource.Auto;
    public bool Duplex { get; init; } = true;
    public ColorChoice Color { get; init; } = ColorChoice.Auto;
    public int Dpi { get; init; } = DefaultDpi;
    public const int DefaultDpi = 600;
    public FileFormat Format { get; init; } = FileFormat.Pdf;

    [System.Text.Json.Serialization.JsonIgnore]
    public Paper Paper => Paper.ById(PaperId);

    /// <summary>ボタンに出す設定の中身。例: 自動サイズ・両面・カラー・300dpi・PDF</summary>
    public string Describe()
    {
        var parts = new List<string> { Paper.Id == "auto" ? StandardSizes ? "サイズ自動" : "サイズ自動（実寸）" : Paper.Name };
        parts.Add(Source switch
        {
            PaperSource.Platen => "原稿台",
            PaperSource.Feeder => Duplex ? "ADF両面" : "ADF片面",
            _ => Duplex ? "両面" : "片面",
        });
        parts.Add(Color switch
        {
            ColorChoice.Color => "カラー",
            ColorChoice.Gray => "モノクロ",
            ColorChoice.BlackWhite => "白黒",
            _ => "色自動",
        });
        parts.Add($"{Dpi}dpi");
        parts.Add(Format switch { FileFormat.Jpeg => "JPEG", FileFormat.Png => "PNG", _ => "PDF" });
        return string.Join("・", parts);
    }
}
