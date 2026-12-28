using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;

namespace ScanHunter.Core;

/// <summary>設定ボタン1つ分。アプリと webscan で同じものを使う。</summary>
public sealed record Preset(string Name, ScanSettings Scan, Corrections Corrections)
{
    public static readonly IReadOnlyList<Preset> Defaults =
    [
        new("書類 両面", new ScanSettings(), new Corrections()),
        new("書類 片面", new ScanSettings { Duplex = false }, new Corrections()),
        new("レシート", new ScanSettings { PaperId = "receipt", Source = PaperSource.Platen, Duplex = false }, new Corrections()),
        new("写真", new ScanSettings { Source = PaperSource.Platen, Duplex = false, Color = ColorChoice.Color, Format = FileFormat.Jpeg },
            Corrections.None with { Crop = true }),
    ];
}
