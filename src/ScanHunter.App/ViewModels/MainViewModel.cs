using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScanHunter.App.Services;
using ScanHunter.Core;
using ScanHunter.Core.Export;
using ScanHunter.Core.Imaging;
using ScanHunter.Core.Scanning;
using SkiaSharp;

namespace ScanHunter.App.ViewModels;

/// <param name="Icon">OptionIcon の絵の名前</param>
/// <param name="Big">いつも使うので大きく出す</param>
/// <param name="Small">小さく出す</param>
public sealed record Option<T>(string Label, T Value, string? Icon = null, string? Tip = null, bool Small = false, bool Big = false) : IOption;

/// <summary>画面のひな形から、値の型によらず使うためのもの</summary>
public interface IOption
{
    string Label { get; }
    string? Icon { get; }
    string? Tip { get; }
    bool Small { get; }
    bool Big { get; }
}

/// <summary>スキャンの進み具合の1行</summary>
public sealed partial class ScanStep(string text) : ObservableObject
{
    [ObservableProperty] public partial string Text { get; set; } = text;
    /// <summary>「…」進行中、「✓」済み、「✕」失敗</summary>
    [ObservableProperty] public partial string Mark { get; set; } = "…";
    public string? Done { get; init; }
}

/// <summary>仕上がりの選択肢1つ。今のページで試した見本を持つ</summary>
public sealed partial class LookItem(Look look) : ObservableObject
{
    public Look Look { get; } = look;
    [ObservableProperty] public partial Bitmap? Sample { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; }
}

public sealed partial class PresetItem(Preset preset) : ObservableObject
{
    public Preset Preset { get; } = preset;
    public string Name => Preset.Name;
    public string Detail => Preset.Scan.Describe();
    [ObservableProperty] public partial bool IsActive { get; set; }
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const int PreviewSide = 2400;

    private readonly SettingsStore _store;
    private readonly Updater? _updater;
    private readonly string _temp = Directory.CreateTempSubdirectory("ScanHunter-").FullName;
    private ScannerInfo? _info;
    private CancellationTokenSource? _scan;
    private bool _loading;

    public MainViewModel(SettingsStore store, Updater? updater = null)
    {
        _store = store;
        _updater = updater;
        _loading = true; // 読み込みの途中で、初期値を設定ファイルに書かないように
        var s = store.Load();
        Host = s.ScannerHost; SaveFolder = s.SaveFolder; NameTemplate = s.NameTemplate; SkipBlankPages = s.SkipBlankPages; OpenFolderAfterSave = s.OpenFolderAfterSave;
        AskOnStart = IsAsking = s.AskOnStart;
        Window = s.Window;
        foreach (var p in s.Presets) Presets.Add(new PresetItem(p));
        ShowCorrections(s.Corrections);
        Apply(s.Scan);
        Pages.CollectionChanged += (_, _) => { Renumber(); PagesChanged(); };
        Changed();
        GoTo(1);
        _ = RenderAsync(); // 仕上がりの見本
    }

    // ---- スキャナー ----

    [ObservableProperty] public partial string Host { get; set; }
    [ObservableProperty] public partial string ScannerStatus { get; set; } = "未接続";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ScanCommand))] public partial bool IsConnected { get; set; }
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(FindCommand), nameof(ScanCommand))] public partial bool IsConnecting { get; set; }
    public ObservableCollection<FoundScanner> Found { get; } = [];

    private bool CanConnect => !IsConnecting && !IsScanning;

    public Task ConnectOnStartAsync() => Host.Length > 0 ? ConnectAsync() : FindAsync();

    partial void OnHostChanged(string value) { IsConnected = false; _info = null; }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        IsConnecting = true;
        ScannerStatus = "接続中…";
        try
        {
            var host = Host;
            var info = await ScannerClient.ForHost(host).GetInfoAsync();
            if (host != Host) return;
            _info = info;
            IsConnected = true;
            ScannerStatus = info.Name;
            SetResolutions();
            SaveSettings();
        }
        catch (ScanException e) { ScannerStatus = e.Message; }
        finally { IsConnecting = false; }
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task FindAsync()
    {
        IsConnecting = true;
        ScannerStatus = "LANの中を探しています…";
        Found.Clear();
        try
        {
            foreach (var f in await ScannerClient.DiscoverAsync(TimeSpan.FromSeconds(4))) Found.Add(f);
            ScannerStatus = Found.Count == 0 ? "見つかりませんでした。IPアドレスを入れてください。" : $"{Found.Count}台見つかりました。使うスキャナーを押してください。";
        }
        catch (ScanException e) { ScannerStatus = e.Message; }
        finally { IsConnecting = false; }
    }

    [RelayCommand]
    private async Task UseFoundAsync(FoundScanner f)
    {
        Host = f.Address;
        if (f.RootUrl.Trim('/') is var root && root != "eSCL") Host += "/" + root;
        Found.Clear();
        await ConnectAsync();
    }

    public async Task<string?> GetDiagnosticsAsync()
    {
        try { return await ScannerClient.ForHost(Host).GetRawCapabilitiesAsync(); }
        catch (ScanException e) { Message = e.Message; return null; }
    }

    // ---- 設定 ----

    public IReadOnlyList<Option<string>> Papers { get; } = Paper.All.Select(p => new Option<string>(p.Name, p.Id,
        Tip: p.Id switch { "auto" => "紙の大きさを見て決めます", "receipt" => "幅100mmまで。長さは紙に合わせます", _ => $"{p.WidthMm}×{p.HeightMm}mm" },
        Small: p.Id != "auto", Big: p.Id == "auto")).ToList();
    public IReadOnlyList<Option<PaperSource>> Sources { get; } = [new("自動", PaperSource.Auto, Tip: "ADFに原稿があればADF、なければ原稿台で読みます", Big: true), new("ADF", PaperSource.Feeder, Small: true), new("原稿台", PaperSource.Platen, Small: true)];
    public IReadOnlyList<Option<bool>> Sides { get; } = [new("両面", true, "duplex"), new("片面", false, "simplex")];
    public IReadOnlyList<Option<ColorChoice>> Colors { get; } = [new("自動", ColorChoice.Auto, Tip: "色が使われているページだけカラーにします", Big: true), new("カラー", ColorChoice.Color, "color", Small: true),
        new("モノクロ", ColorChoice.Gray, "gray", "濃淡を残す。ふつうの書類や写真に", Small: true), new("白黒", ColorChoice.BlackWhite, "bw", "黒と白だけにする。文字だけの書類に", Small: true)];
    public IReadOnlyList<Option<FileFormat>> Formats { get; } = [new("PDF", FileFormat.Pdf, "pdf", "全ページを1つのファイルに"), new("JPEG", FileFormat.Jpeg, "jpeg", "1ページずつ画像に。写真向き"), new("PNG", FileFormat.Png, "png", "1ページずつ画像に。劣化なしで、ファイルは大きめ")];
    public ObservableCollection<Option<int>> Resolutions { get; } = [];

    [ObservableProperty] public partial Option<string>? SelectedPaper { get; set; }
    [ObservableProperty] public partial bool StandardSizes { get; set; }
    public bool IsAutoPaper => SelectedPaper?.Value == "auto";
    [ObservableProperty] public partial Option<PaperSource>? SelectedSource { get; set; }
    [ObservableProperty] public partial Option<bool>? SelectedSide { get; set; }
    [ObservableProperty] public partial Option<ColorChoice>? SelectedColor { get; set; }
    [ObservableProperty] public partial Option<int>? SelectedResolution { get; set; }
    [ObservableProperty] public partial Option<FileFormat>? SelectedFormat { get; set; }
    [ObservableProperty] public partial bool SkipBlankPages { get; set; }
    [ObservableProperty] public partial string SaveFolder { get; set; }
    [ObservableProperty] public partial string NameTemplate { get; set; }
    /// <summary>起動したときに、いつも変わる設定を1回聞く</summary>
    [ObservableProperty] public partial bool AskOnStart { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBlocked))] public partial bool IsAsking { get; private set; }
    /// <summary>質問に答えるまで、うしろの画面を触れないようにする</summary>
    public bool IsBlocked => IsAsking || IsAskingNext;
    [RelayCommand] private void FinishAsking() => IsAsking = false;

    [ObservableProperty] public partial string Summary { get; private set; } = "";

    public bool SideEnabled => SelectedSource?.Value != PaperSource.Platen;

    public ScanSettings Scan => new()
    {
        PaperId = SelectedPaper?.Value ?? "auto", StandardSizes = StandardSizes, Source = SelectedSource?.Value ?? PaperSource.Auto, Duplex = SelectedSide?.Value ?? true,
        Color = SelectedColor?.Value ?? ColorChoice.Auto, Dpi = SelectedResolution?.Value ?? ScanSettings.DefaultDpi, Format = SelectedFormat?.Value ?? FileFormat.Pdf,
    };

    private void Apply(ScanSettings s)
    {
        _loading = true;
        SelectedPaper = Papers.First(o => o.Value == s.Paper.Id);
        StandardSizes = s.StandardSizes;
        SelectedSource = Sources.First(o => o.Value == s.Source);
        SelectedSide = Sides.First(o => o.Value == s.Duplex);
        SelectedColor = Colors.First(o => o.Value == s.Color);
        SelectedFormat = Formats.First(o => o.Value == s.Format);
        SetResolutions(s.Dpi);
        _loading = false;
    }

    private void SetResolutions(int? want = null)
    {
        var dpi = want ?? SelectedResolution?.Value ?? ScanSettings.DefaultDpi;
        // ADF は原稿台より上限が低いので、使う側で選べるものだけを出す
        var caps = _info?.CapsFor(SelectedSource?.Value ?? PaperSource.Auto, SelectedSide?.Value ?? true)?.Resolutions;
        var list = caps ?? [75, 100, 150, 200, 300, 600, 1200];
        if (!Resolutions.Select(r => r.Value).SequenceEqual(list))
        {
            Resolutions.Clear();
            foreach (var r in list) Resolutions.Add(new Option<int>($"{r} dpi", r));
        }
        SelectedResolution = Resolutions.FirstOrDefault(r => r.Value == dpi)
                             ?? Resolutions.LastOrDefault(r => r.Value <= dpi) ?? Resolutions.First();
    }

    // ---- 補正 ----

    [ObservableProperty] public partial bool Deskew { get; set; }
    [ObservableProperty] public partial bool AutoTurn { get; set; }
    [ObservableProperty] public partial bool Crop { get; set; }
    [ObservableProperty] public partial double Whiten { get; set; }
    [ObservableProperty] public partial double BleedThrough { get; set; }
    [ObservableProperty] public partial double TextDarken { get; set; }
    [ObservableProperty] public partial double Brightness { get; set; }
    [ObservableProperty] public partial double Contrast { get; set; }
    /// <summary>オンの間は、補正の変更を選んでいるページだけにかける</summary>
    [ObservableProperty] public partial bool OnlyThisPage { get; set; }

    public Corrections Corrections => new()
    {
        Deskew = Deskew, AutoTurn = AutoTurn, Crop = Crop, Whiten = (int)Whiten, BleedThrough = (int)BleedThrough, TextDarken = (int)TextDarken,
        Brightness = (int)Brightness, Contrast = (int)Contrast,
    };

    /// <summary>次のスキャンに使う補正。「このページだけ」の変更は入れない。</summary>
    private Corrections _common = new();

    private void ShowCorrections(Corrections c, bool common = true)
    {
        var was = _loading;
        _loading = true;
        (Deskew, AutoTurn, Crop, Whiten, BleedThrough, TextDarken, Brightness, Contrast) =
            (c.Deskew, c.AutoTurn, c.Crop, c.Whiten, c.BleedThrough, c.TextDarken, c.Brightness, c.Contrast);
        if (common) _common = c;
        MarkLook();
        _loading = was;
    }

    public IReadOnlyList<LookItem> Looks { get; } = Look.All.Select(l => new LookItem(l)).ToList();
    public string LookHint => !CorrectionsOn ? "補正はオフです。このまま保存すると、色と傾きは元のままになります" : Looks.FirstOrDefault(l => l.IsActive)?.Look.Tip ?? "自分で調整した仕上がり";

    [RelayCommand]
    private void UseLook(LookItem l)
    {
        ShowCorrections(l.Look.ApplyTo(Corrections), common: false);
        CorrectionsChanged();
    }

    /// <summary>補正のスイッチ。選んだ補正は残したまま、全部のページで一旦オフにできる。次に起動したときはオンに戻る</summary>
    [ObservableProperty] public partial bool CorrectionsOn { get; set; } = true;

    partial void OnCorrectionsOnChanged(bool value)
    {
        foreach (var p in Pages) p.IsPlain = !value;
        OnPropertyChanged(nameof(Comparing)); OnPropertyChanged(nameof(LookHint));
        UpdateSteps();
        if (HasPages) IsSaved = false;
        _ = RenderAsync();
        QueueThumbnails(all: true);
    }

    /// <summary>補正をかける範囲</summary>
    public IReadOnlyList<Option<bool>> Scopes { get; } = [new("全部のページ", false, "pages", "次のスキャンにも使います"), new("このページだけ", true, "page")];
    public Option<bool>? SelectedScope { get => Scopes.First(o => o.Value == OnlyThisPage); set { if (value != null) OnlyThisPage = value.Value; } }
    partial void OnOnlyThisPageChanged(bool value) => OnPropertyChanged(nameof(SelectedScope));

    private void MarkLook()
    {
        var c = Corrections;
        foreach (var l in Looks) l.IsActive = l.Look.Matches(c);
        OnPropertyChanged(nameof(LookHint));
    }

    private void CorrectionsChanged()
    {
        MarkLook();
        var c = Corrections;
        if (OnlyThisPage) { if (SelectedPage != null) SelectedPage.Corrections = c; }
        else
        {
            _common = c;
            foreach (var p in Pages) p.Corrections = c;
        }
        IsSaved = false;
        _ = RenderAsync();
        QueueThumbnails();
        Changed();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading) return;
        switch (e.PropertyName)
        {
            case nameof(Deskew) or nameof(AutoTurn) or nameof(Crop) or nameof(Whiten) or nameof(BleedThrough) or nameof(TextDarken) or nameof(Brightness) or nameof(Contrast):
                CorrectionsChanged();
                break;
            case nameof(SelectedSource) or nameof(SelectedSide):
                OnPropertyChanged(nameof(SideEnabled));
                SetResolutions();
                Changed();
                break;
            case nameof(SelectedPaper):
                OnPropertyChanged(nameof(IsAutoPaper));
                Changed();
                break;
            case nameof(StandardSizes) or nameof(OpenFolderAfterSave) or nameof(SelectedColor) or nameof(SelectedResolution) or nameof(SelectedFormat)
                or nameof(SkipBlankPages) or nameof(AskOnStart) or nameof(SaveFolder) or nameof(NameTemplate):
                Changed();
                break;
        }
    }

    // ---- 設定ボタン ----

    public ObservableCollection<PresetItem> Presets { get; } = [];
    [ObservableProperty] public partial string NewPresetName { get; set; } = "";

    [RelayCommand]
    private void UsePreset(PresetItem p)
    {
        Apply(p.Preset.Scan);
        OnPropertyChanged(nameof(SideEnabled)); OnPropertyChanged(nameof(IsAutoPaper));
        // すでにあるページの見た目は変えない。次のスキャンから使う
        if (Pages.Count == 0) ShowCorrections(p.Preset.Corrections); else _common = p.Preset.Corrections;
        Changed();
    }

    [RelayCommand]
    private void AddPreset()
    {
        var name = NewPresetName.Trim();
        if (name.Length == 0) name = $"設定{Presets.Count + 1}";
        Presets.Add(new PresetItem(new Preset(name, Scan, _common)));
        NewPresetName = "";
        Changed();
    }

    [RelayCommand]
    private void OverwritePreset(PresetItem p)
    {
        Presets[Presets.IndexOf(p)] = new PresetItem(new Preset(p.Name, Scan, _common));
        Changed();
    }

    [RelayCommand]
    private void RemovePreset(PresetItem p) { Presets.Remove(p); Changed(); }

    private void Changed()
    {
        var scan = Scan;
        Summary = scan.Describe();
        foreach (var p in Presets) p.IsActive = p.Preset.Scan == scan && p.Preset.Corrections == _common;
        UpdateSteps();
        SaveSettings();
    }

    /// <summary>前に閉じたときのウィンドウの場所と大きさ</summary>
    public WindowPlace? Window { get; private set; }
    public void SaveWindow(WindowPlace place) { Window = place; SaveSettings(); }

    private void SaveSettings()
    {
        try
        {
            _store.Save(new AppSettings
            {
                ScannerHost = Host, SaveFolder = SaveFolder, NameTemplate = NameTemplate, SkipBlankPages = SkipBlankPages, AskOnStart = AskOnStart, OpenFolderAfterSave = OpenFolderAfterSave, Window = Window,
                Scan = Scan, Corrections = _common, Presets = Presets.Select(p => p.Preset).ToList(),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message = "設定を保存できませんでした: " + e.Message; }
    }

    // ---- スキャン ----

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(SaveCommand), nameof(ConnectCommand), nameof(FindCommand), nameof(ClearCommand))]
    public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial string Message { get; set; } = "";
    private bool CanScan => IsConnected && !IsScanning && !IsConnecting && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        // 保存し終えたページが残っているときは、続きなのか別の書類なのかを聞く
        if (HasPages && IsSaved) { IsAskingNext = true; return; }
        await RunScanAsync();
    }

    /// <summary>次のスキャンを、新しい書類にするか今のページに足すかを聞いている</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsBlocked))] public partial bool IsAskingNext { get; private set; }
    public string NextQuestion => $"保存した{Pages.Count}ページが残っています。次のスキャンはどうしますか？";

    partial void OnIsAskingNextChanged(bool value) => OnPropertyChanged(nameof(NextQuestion));

    [RelayCommand] private Task ScanAsNewAsync() { IsAskingNext = false; Clear(); return RunScanAsync(); }
    [RelayCommand] private Task ScanMoreAsync() { IsAskingNext = false; return RunScanAsync(); }
    [RelayCommand] private void CancelNext() => IsAskingNext = false;

    private async Task RunScanAsync()
    {
        var (settings, corrections, skip) = (Scan, _common, SkipBlankPages);
        IsScanning = true;
        GoTo(2);
        ScanSteps.Clear();
        Message = "スキャンしています…";
        _scan = new CancellationTokenSource();
        var ct = _scan.Token;
        int count = 0, blank = 0;
        var done = false;
        string? front = null;
        try
        {
            await foreach (var raw in ScannerClient.ForHost(Host).ScanAsync(settings, _info!, s => NextStep(s.Doing, s.Done), ct))
            {
                NextStep($"{count + 1}ページ目のサイズと向きを調べています…", null);
                var item = await Task.Run(() => PageItem.Create(raw, settings, corrections, !CorrectionsOn, skip, _temp, front), CancellationToken.None);
                if (!raw.IsBack) front = item.Analysis.PaperLabel;
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(PageItem.Included)) { IsSaved = false; PagesChanged(); }
                };
                item.IsPlain = !CorrectionsOn; // 調べている間に切り替えたとき
                Pages.Add(item);
                IsSaved = false;
                if (count == 0 || SelectedPage == null) SelectedPage = item;
                count++;
                if (!item.Included) blank++;
            }
            FinishStep("✓", keep: false);
            done = count > 0;
            Message = count == 0 ? "ページが届きませんでした。原稿を確認してください。"
                : $"{count}ページをスキャンしました。" + (blank > 0 ? $"白紙の{blank}ページは保存から外しています。" : "");
            ScanSteps.Add(new ScanStep(Message) { Mark = count == 0 ? "✕" : "✓" });
        }
        catch (OperationCanceledException) { FinishStep("✕"); Message = $"中止しました（{count}ページは残っています）。"; }
        catch (Exception e)
        {
            // ここで受けないとアプリごと落ちて、まだ保存していないページが消える
            FinishStep("✕");
            Message = (e is ScanException or InvalidDataException or IOException ? e.Message : $"スキャンの途中で失敗しました（{e.GetType().Name}）。") + (count > 0 ? $"（届いた{count}ページは残っています）" : "");
            ScanSteps.Add(new ScanStep(Message) { Mark = "✕" });
        }
        finally
        {
            IsScanning = false;
            _scan.Dispose(); _scan = null;
            GoTo(done ? 3 : 2); // うまくいかなかったときは、理由の見える段に残る
        }
    }

    /// <summary>スキャンの進み具合。新しいものほど下</summary>
    public ObservableCollection<ScanStep> ScanSteps { get; } = [];

    private void NextStep(string doing, string? done)
    {
        FinishStep("✓");
        while (ScanSteps.Count >= 7) ScanSteps.RemoveAt(2); // 接続と開始は残し、古いページから消す
        ScanSteps.Add(new ScanStep(doing) { Done = done });
        Message = doing;
    }

    /// <param name="keep">false なら、終わっていない最後の行を消す（もう原稿がなかったとき）</param>
    private void FinishStep(string mark, bool keep = true)
    {
        if (ScanSteps.LastOrDefault() is not { Mark: "…" } last) return;
        if (mark == "✓" && (!keep || last.Done == null)) { ScanSteps.Remove(last); return; }
        last.Mark = mark;
        if (mark == "✓") last.Text = last.Done!;
    }

    [RelayCommand] private void StopScan() => _scan?.Cancel();

    // ---- ページ ----

    public ObservableCollection<PageItem> Pages { get; } = [];
    [ObservableProperty] public partial PageItem? SelectedPage { get; set; }
    [ObservableProperty] public partial bool IsSaved { get; set; } = true;
    public bool HasPages => Pages.Count > 0;
    public bool HasUnsaved => HasPages && !IsSaved;
    public string PageSummary => HasPages ? $"{Pages.Count(p => p.Included)} / {Pages.Count}ページを保存" : "";

    private void PagesChanged()
    {
        OnPropertyChanged(nameof(HasPages)); OnPropertyChanged(nameof(PageSummary)); OnPropertyChanged(nameof(HasUnsaved));
        SaveCommand.NotifyCanExecuteChanged(); ClearCommand.NotifyCanExecuteChanged();
        FollowPages();
    }

    partial void OnIsSavedChanged(bool value) { OnPropertyChanged(nameof(HasUnsaved)); FollowPages(); }

    private void Renumber() { for (var i = 0; i < Pages.Count; i++) Pages[i].Number = i + 1; }

    partial void OnSelectedPageChanged(PageItem? value)
    {
        if (value != null) ShowCorrections(value.Corrections, common: false);
        _ = RenderAsync();
    }

    [RelayCommand] private void TurnLeft(PageItem? p) => Turn(p, -1);
    [RelayCommand] private void TurnRight(PageItem? p) => Turn(p, 1);

    private void Turn(PageItem? p, int by)
    {
        if ((p ?? SelectedPage) is not { } page) return;
        page.Turns += by;
        IsSaved = false;
        if (page == SelectedPage) _ = RenderAsync();
        _ = page.RefreshThumbnailAsync();
    }

    [RelayCommand] private void MoveUp(PageItem? p) => Move(p, -1);
    [RelayCommand] private void MoveDown(PageItem? p) => Move(p, 1);

    private void Move(PageItem? p, int by)
    {
        if ((p ?? SelectedPage) is not { } page) return;
        int from = Pages.IndexOf(page), to = from + by;
        if (from < 0 || by == 0 || to < 0 || to >= Pages.Count) return;
        Pages.Move(from, to);
        SelectedPage = page;
        IsSaved = false;
    }

    /// <summary>ドラッグで並べ替える。</summary>
    /// <param name="insertAt">今の並びで、このページの前に入れる。最後に置くならページ数</param>
    public void MoveTo(PageItem page, int insertAt)
    {
        var from = Pages.IndexOf(page);
        if (from < 0) return;
        Move(page, (insertAt > from ? insertAt - 1 : insertAt) - from);
    }

    [RelayCommand]
    private void Delete(PageItem? p)
    {
        if ((p ?? SelectedPage) is not { } page) return;
        var i = Pages.IndexOf(page);
        Pages.Remove(page);
        page.Dispose();
        SelectedPage = Pages.Count == 0 ? null : Pages[Math.Min(i, Pages.Count - 1)];
        IsSaved = false;
    }

    private bool CanClear => HasPages && !IsScanning && !IsSaving;

    [RelayCommand(CanExecute = nameof(CanClear))]
    private void Clear()
    {
        SelectedPage = null;
        foreach (var p in Pages) p.Dispose();
        Pages.Clear();
        IsSaved = true;
        ShowCorrections(_common);
        Message = "";
        Changed();
    }

    // ---- 表示 ----

    [ObservableProperty] public partial Bitmap? Before { get; private set; }
    [ObservableProperty] public partial Bitmap? After { get; private set; }
    [ObservableProperty] public partial bool Compare { get; set; } = true;
    /// <summary>補正がオフなら、前後は同じなので境目を出さない</summary>
    public bool Comparing => Compare && CorrectionsOn;
    partial void OnCompareChanged(bool value) => OnPropertyChanged(nameof(Comparing));

    private sealed record Preview(PageItem Page, SKBitmap Small, double Dpi)
    {
        public static Preview Load(PageItem page)
        {
            using var o = page.LoadOriginal();
            var small = PageRenderer.Shrink(o, PreviewSide);
            return new Preview(page, small, page.Dpi * (double)small.Width / o.Width);
        }
    }

    private Preview? _preview;
    private bool _rendering, _again;

    /// <summary>プレビューを作り直す。つまみを動かし続けても、最後の状態だけが残る。</summary>
    private async Task RenderAsync()
    {
        if (_rendering) { _again = true; return; }
        _rendering = true;
        try
        {
            do
            {
                _again = false;
                var page = SelectedPage;
                if (page == null) { Before = After = null; await RenderLooksAsync(null); continue; }
                var (c, turns, cached) = (page.Effective, page.AllTurns, _preview);
                var (preview, before, after) = await Task.Run(() =>
                {
                    var pv = cached is { } x && x.Page == page ? x : Preview.Load(page);
                    using var b = PageRenderer.RenderOriginal(pv.Small, page.Analysis, c, turns);
                    using var a = PageRenderer.Render(pv.Small, pv.Dpi, page.Analysis, c, page.Color, turns);
                    return (pv, b.ToAvalonia(), a.ToAvalonia());
                });
                if (cached is { } old && old.Page != page) old.Small.Dispose();
                _preview = preview;
                if (SelectedPage != page) { _again = true; continue; }
                var (oldBefore, oldAfter) = (Before, After);
                (Before, After) = (before, after);
                // つまみを動かす間に大きな画像がたまらないよう、描き替えたあとで手放す
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { oldBefore?.Dispose(); oldAfter?.Dispose(); }, Avalonia.Threading.DispatcherPriority.Background);
                await RenderLooksAsync(preview);
            } while (_again);
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { Message = "ページを表示できませんでした: " + e.Message; }
        finally { _rendering = false; }
    }

    private object? _looksOf;

    /// <summary>仕上がりの見本を、見ているページで作り直す。ページや向きが変わったときだけ。</summary>
    private async Task RenderLooksAsync(Preview? pv)
    {
        var c = pv?.Page.Corrections;
        object key = (pv?.Page, pv?.Page.AllTurns, c?.Deskew, c?.Crop);
        if (key.Equals(_looksOf)) return;
        _looksOf = key;
        var turns = pv?.Page.AllTurns ?? 0;
        var samples = await Task.Run(() =>
        {
            var made = pv == null ? LookSamples.RenderExample() : LookSamples.Render(pv.Small, pv.Dpi, pv.Page.Analysis, c!, pv.Page.Color, turns);
            return made.Select(b => { using (b) return b.ToAvalonia(); }).ToList();
        });
        foreach (var (item, sample) in Looks.Zip(samples)) item.Sample = sample;
    }

    private int _thumbTicket;

    private async void QueueThumbnails(bool all = false)
    {
        var ticket = ++_thumbTicket;
        await Task.Delay(400);
        foreach (var p in !all && OnlyThisPage && SelectedPage != null ? [SelectedPage] : Pages.ToArray())
        {
            if (ticket != _thumbTicket) return;
            try { await p.RefreshThumbnailAsync(); }
            catch (IOException) { /* 待っている間に消されたページ */ }
        }
    }

    // ---- 保存 ----

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(ScanCommand), nameof(ClearCommand))] public partial bool IsSaving { get; set; }
    /// <summary>保存したあと、保存先のフォルダーが開いていなければ開く</summary>
    [ObservableProperty] public partial bool OpenFolderAfterSave { get; set; }
    /// <summary>フォルダーを開く方法（テストで差し替える）</summary>
    public Action<string> OpenFolder { get; init; } = FolderOpener.OpenIfClosed;
    /// <summary>保存に失敗した理由。長くても読めるよう、保存の段に出す</summary>
    [ObservableProperty] public partial string? SaveError { get; private set; }
    [ObservableProperty] public partial string? LastSaved { get; private set; }
    private bool CanSave => !IsSaving && !IsScanning && Pages.Any(p => p.Included);

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        var pages = Pages.Where(p => p.Included).Select(p => p.ToExport()).ToList();
        var (folder, name, format) = (SaveFolder, PageExporter.ExpandName(NameTemplate, DateTime.Now), Scan.Format);
        IsSaving = true;
        SaveError = null;
        var ok = false;
        IsSaved = true; // 保存中に変更があれば false に戻る
        try
        {
            var progress = new Progress<int>(i => { if (IsSaving) Message = $"保存しています… {i} / {pages.Count}"; });
            var files = await Task.Run(() => PageExporter.Save(pages, folder, name, format, progress));
            ok = true;
            LastSaved = files[0];
            Message = files.Count == 1 ? $"保存しました: {Path.GetFileName(files[0])}" : $"{files.Count}個のファイルを保存しました。";
            if (OpenFolderAfterSave) ShowFolder(Path.GetDirectoryName(files[0])!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            IsSaved = false;
            Message = SaveError = "保存できませんでした: " + (e is UnauthorizedAccessException
                ? OperatingSystem.IsMacOS()
                    ? "保存先に書き込めません。システム設定 › プライバシーとセキュリティ › ファイルとフォルダ で Scan Hunter を許可するか、別のフォルダーを選んでください。"
                    : "保存先に書き込めません。別のフォルダーを選んでください。"
                : e.Message);
        }
        finally { IsSaving = false; }
        GoTo(!ok ? 4 : IsSaved ? 1 : 3); // 保存中に直したページがあれば、もう一度確かめてもらう
    }

    private void ShowFolder(string folder)
    {
        try { OpenFolder(folder); }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { Message += "（フォルダーは開けませんでした）"; }
    }

    public void Dispose()
    {
        _scan?.Cancel();
        try { Directory.Delete(_temp, true); } catch (IOException) { }
    }
}
