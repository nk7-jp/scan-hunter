using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;

namespace ScanHunter.App.Services;

public sealed record Preset(string Name, ScanSettings Scan, Corrections Corrections);

/// <summary>ウィンドウの場所（画面のピクセル。左や上の画面では負になる）と大きさ。最大化していても、戻したときの値を持つ。</summary>
public sealed record WindowPlace(int X, int Y, double Width, double Height, bool Maximized);

public sealed record AppSettings
{
    /// <summary>設定の書き方の版。0.1.5 までは書いていないので 0 になる</summary>
    public int Version { get; init; }
    public string ScannerHost { get; init; } = "";
    public string SaveFolder { get; init; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "スキャン");
    public string NameTemplate { get; init; } = PageExporter.DefaultNameTemplate;
    public bool SkipBlankPages { get; init; } = true;
    public bool OpenFolderAfterSave { get; init; } = true;
    public WindowPlace? Window { get; init; }
    public bool AskOnStart { get; init; } = true;
    public ScanSettings Scan { get; init; } = new();
    public Corrections Corrections { get; init; } = new();
    public IReadOnlyList<Preset> Presets { get; init; } = DefaultPresets;

    private static readonly IReadOnlyList<Preset> DefaultPresets =
    [
        new("書類 両面", new ScanSettings(), new Corrections()),
        new("書類 片面", new ScanSettings { Duplex = false }, new Corrections()),
        new("レシート", new ScanSettings { PaperId = "receipt", Source = PaperSource.Platen, Duplex = false }, new Corrections()),
        new("写真", new ScanSettings { Source = PaperSource.Platen, Duplex = false, Color = ColorChoice.Color, Format = FileFormat.Jpeg },
            Corrections.None with { Crop = true }),
    ];
}

public sealed class SettingsStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() },
    };

    public static SettingsStore Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Scan Hunter", "settings.json"));

    public AppSettings Load()
    {
        try { return Upgrade(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings()); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new AppSettings(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // 壊れた設定は消さずに脇へよけ、初期設定で始める
            try { File.Copy(path, path + ".broken", true); } catch (Exception) { }
            return new AppSettings();
        }
    }

    private const int Current = 1;

    /// <summary>標準の解像度を 600dpi に上げたので、前の版の設定と設定ボタンも一度だけ合わせる。</summary>
    private static AppSettings Upgrade(AppSettings s)
    {
        if (s.Version >= 1) return s;
        static ScanSettings Raise(ScanSettings scan) => scan with { Dpi = Math.Max(scan.Dpi, ScanSettings.DefaultDpi) };
        return s with { Scan = Raise(s.Scan), Presets = s.Presets.Select(p => p with { Scan = Raise(p.Scan) }).ToList() };
    }

    public void Save(AppSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s with { Version = Current }, Json));
        File.Move(tmp, path, true);
    }
}
