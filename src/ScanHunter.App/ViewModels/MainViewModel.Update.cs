using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScanHunter.App.Services;

namespace ScanHunter.App.ViewModels;

public sealed partial class MainViewModel
{
    private AppUpdate? _update;
    private bool _downloaded;

    public string VersionText => _updater == null ? "" : $"Scan Hunter {_updater.Current}";

    /// <summary>更新ボタンの文字。新しい版がなければ null</summary>
    [ObservableProperty] public partial string? UpdateLabel { get; private set; }
    /// <summary>起動時の画面に出す知らせ。ダウンロード中や失敗したときは、その内容</summary>
    public string UpdateNotice => _update != null && Message.Length > 0 ? Message : "新しい版があります";
    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(UpdateNotice));
    [ObservableProperty] public partial string UpdateStatus { get; private set; } = "";
    [ObservableProperty] public partial bool IsUpdating { get; private set; }

    /// <summary>起動したときと、開いている間は6時間ごとに確かめる。失敗しても邪魔をしない。</summary>
    public async Task WatchUpdatesAsync()
    {
        if (_updater == null) return;
        _ = _updater.CleanUpAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do { await CheckUpdateAsync(); } while (UpdateLabel == null && await timer.WaitForNextTickAsync());
    }

    [RelayCommand]
    private async Task CheckUpdateAsync()
    {
        if (_updater == null || IsUpdating) return;
        UpdateStatus = "更新を確認しています…";
        try
        {
            var found = await _updater.CheckAsync();
            if (IsUpdating) return;
            if (found != _update) _downloaded = false;
            _update = found;
            UpdateLabel = found == null ? null : $"{found.Version} に更新";
            UpdateStatus = found == null ? "最新の版です" : $"新しい版 {found.Version} があります";
        }
        catch (UpdateException e) { UpdateStatus = e.Message; }
    }

    /// <returns>入れ替える用意ができたか</returns>
    public async Task<bool> DownloadUpdateAsync()
    {
        if (_updater == null || _update is not { } update || IsUpdating) return false;
        if (_downloaded) return true;
        IsUpdating = true;
        try
        {
            Message = "新しい版をダウンロードしています…";
            await _updater.DownloadAsync(update, new Progress<int>(p => { if (IsUpdating) Message = $"新しい版をダウンロードしています… {p}%"; }));
            _downloaded = true;
            Message = "";
            return true;
        }
        catch (UpdateException e) { Message = e.Message; return false; }
        finally { IsUpdating = false; }
    }

    /// <returns>新しい版を起動できたか。true ならこのアプリを終える</returns>
    public async Task<bool> InstallUpdateAsync()
    {
        IsUpdating = true;
        try
        {
            Message = "新しい版に入れ替えています…";
            if (await _updater!.InstallAsync()) return true;
            UpdateLabel = null;
            Message = "新しい版に入れ替えました。アプリを閉じて開き直してください。";
        }
        catch (UpdateException e) { _downloaded = false; Message = e.Message; }
        finally { IsUpdating = false; }
        return false;
    }
}
