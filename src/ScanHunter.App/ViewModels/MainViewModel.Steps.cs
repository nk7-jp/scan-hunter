using CommunityToolkit.Mvvm.ComponentModel;

namespace ScanHunter.App.ViewModels;

/// <summary>右側の手順の1段</summary>
public sealed partial class StepItem : ObservableObject
{
    /// <summary>次に操作する段</summary>
    [ObservableProperty] public partial bool IsNow { get; set; }
    [ObservableProperty] public partial bool IsDone { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }
    /// <summary>見出しの下の1行。今の段では次にすること、ほかでは選んである中身</summary>
    [ObservableProperty] public partial string Note { get; set; } = "";
}

/// <summary>設定 → スキャン → 補正 → 保存 の進み具合</summary>
public sealed partial class MainViewModel
{
    public IReadOnlyList<StepItem> Steps { get; } = [new(), new(), new(), new()];

    /// <summary>次に操作する段（1〜4）</summary>
    [ObservableProperty] public partial int Step { get; private set; }

    public bool ScanIsNext => !IsScanning && Step <= 2;
    public bool SaveIsNext => HasUnsaved && !IsScanning && !IsSaving;

    /// <summary>この段へ進む。ほかの段はたたむ。</summary>
    private void GoTo(int step)
    {
        Step = step;
        for (var i = 0; i < Steps.Count; i++) Steps[i].IsOpen = i == step - 1;
        UpdateSteps();
    }

    private void UpdateSteps()
    {
        var saved = HasPages && IsSaved;
        string[] now =
        [
            saved ? "保存しました。次の原稿を置いてスキャン" : "原稿を置いて、スキャンを押す",
            IsScanning ? "読み取っています" : "下の知らせを確かめて、もう一度スキャン",
            "仕上がりを見て、よければ保存",
            "保存先を確かめて、もう一度保存",
        ];
        string[] rest =
        [
            Summary,
            HasPages ? $"{Pages.Count}ページ" : "",
            CorrectionsOn ? Looks.FirstOrDefault(l => l.IsActive)?.Look.Name ?? "自分で調整" : "オフ",
            saved ? "保存しました" : $"{SelectedFormat?.Label}・{NameTemplate}",
        ];
        bool[] done = [HasPages && Step > 1, HasPages && !IsScanning, saved, saved];
        for (var i = 0; i < Steps.Count; i++)
        {
            var s = Steps[i];
            s.IsNow = i == Step - 1;
            s.IsDone = done[i] && !s.IsNow;
            s.Note = s.IsNow ? now[i] : rest[i];
        }
        OnPropertyChanged(nameof(ScanIsNext)); OnPropertyChanged(nameof(SaveIsNext));
    }

    /// <summary>ページや保存の状態が変わったあと、手順を合わせる。</summary>
    private void FollowPages()
    {
        if (IsScanning || IsSaving) { UpdateSteps(); return; }
        if (!HasPages) { if (Step != 1) GoTo(1); else UpdateSteps(); }
        else if (!IsSaved && Step < 3) GoTo(3); // 保存したあとで直した
        else UpdateSteps();
    }
}
