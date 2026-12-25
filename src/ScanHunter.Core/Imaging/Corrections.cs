using ScanHunter.Core.Scanning;

namespace ScanHunter.Core.Imaging;

/// <summary>補正の強さ。元画像は変えず、表示と保存のたびにここから作り直す。</summary>
public sealed record Corrections
{
    /// <summary>傾きをまっすぐにする</summary>
    public bool Deskew { get; init; } = true;
    /// <summary>文字の向きを見て、横倒しや逆さまの原稿を正しい向きに回す</summary>
    public bool AutoTurn { get; init; } = true;
    /// <summary>紙の端で切り抜く（サイズ自動のとき）</summary>
    public bool Crop { get; init; } = true;
    /// <summary>地色を白くする 0〜100</summary>
    public int Whiten { get; init; } = 80;
    /// <summary>裏写りを消す 0〜100</summary>
    public int BleedThrough { get; init; } = 40;
    /// <summary>文字を濃くする 0〜100</summary>
    public int TextDarken { get; init; } = 25;
    /// <summary>明るさ -100〜100</summary>
    public int Brightness { get; init; }
    /// <summary>コントラスト -100〜100</summary>
    public int Contrast { get; init; }

    /// <summary>色・濃さ・傾きの補正だけを外したもの</summary>
    public Corrections WithoutTone() => None with { AutoTurn = AutoTurn, Crop = Crop };

    public static readonly Corrections None = new()
    {
        Deskew = false, AutoTurn = false, Crop = false, Whiten = 0, BleedThrough = 0, TextDarken = 0,
    };
}

/// <summary>切り抜く範囲。傾きを直したあとの画像に対する割合（0〜1）。</summary>
public readonly record struct CropBox(double Left, double Top, double Right, double Bottom)
{
    public static readonly CropBox Full = new(0, 0, 1, 1);
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>ページを調べた結果。</summary>
/// <param name="SkewDegrees">原稿の傾き（時計回りが正）。0 は傾きなし、または判定できず。</param>
/// <param name="Crop">見つけた紙の範囲</param>
/// <param name="PaperLabel">「A4」や「80×200mm」。判定できないときは null</param>
/// <param name="EdgeCleanMm">ADF で紙のふちに出る影の線を消す幅</param>
/// <param name="TurnsToFix">文字を正しい向きにするために時計回りに回す回数（90度単位）</param>
public sealed record PageAnalysis(double SkewDegrees, CropBox Crop, string? PaperLabel, bool IsBlank, bool IsColor, double EdgeCleanMm = 0,
    int TurnsToFix = 0);

public enum OutputColor { Color, Gray, BlackWhite }

public static class OutputColors
{
    public static OutputColor Resolve(ColorChoice choice, PageAnalysis a) => choice switch
    {
        ColorChoice.Color => OutputColor.Color,
        ColorChoice.Gray => OutputColor.Gray,
        ColorChoice.BlackWhite => OutputColor.BlackWhite,
        _ => a.IsColor ? OutputColor.Color : OutputColor.Gray,
    };
}
