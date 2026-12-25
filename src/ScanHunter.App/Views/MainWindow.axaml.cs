using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ScanHunter.App.Services;
using ScanHunter.App.ViewModels;

namespace ScanHunter.App.Views;

public partial class MainWindow : Window
{
    private bool _closeConfirmed;
    private MainViewModel? Vm => DataContext as MainViewModel;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"Scan Hunter {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        PositionChanged += (_, _) => Dispatcher.UIThread.Post(NotePlace, DispatcherPriority.Background);
        SizeChanged += (_, _) => Dispatcher.UIThread.Post(NotePlace, DispatcherPriority.Background);
        _ = new PageDragger(PageList, DropLine, (page, at) => Vm?.MoveTo(page, at));
        foreach (var (button, side) in new[] { (HoldBefore, CompareView.Side.Before), (HoldAfter, CompareView.Side.After) })
            button.PropertyChanged += (_, e) =>
            {
                // IsPressed は、ボタンの外で離したときや、押したまま別のウィンドウへ移ったときも戻る
                if (e.Property == Button.IsPressedProperty) Viewer.Only = button.IsPressed ? side : null;
            };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_followed != null) _followed.PropertyChanged -= FollowStep;
        _followed = Vm;
        if (_followed != null) _followed.PropertyChanged += FollowStep;
    }

    private MainViewModel? _followed;

    /// <summary>手順が進んだら、その段が見えるところまで動かす。</summary>
    private void FollowStep(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Step) || _followed is not { } vm) return;
        // 段の開け閉めが配置に反映されてから
        Dispatcher.UIThread.Post(() =>
        {
            var card = new Control[] { Step1, Step2, Step3, Step4 }[vm.Step - 1];
            if (card.TranslatePoint(default, StepScroll) is not { } at) return;
            // 段の頭を上にそろえる。全部収まるときは動かない
            StepScroll.Offset = StepScroll.Offset.WithY(Math.Clamp(StepScroll.Offset.Y + at.Y - 10, 0, StepScroll.ScrollBarMaximum.Y));
        }, DispatcherPriority.Background);
    }

    private PixelPoint _normalAt;
    private Size _normalSize;

    /// <summary>最大化していないときの場所と大きさを覚えておく。最大化を解いたときに、ここへ戻る。</summary>
    private void NotePlace()
    {
        if (WindowState == WindowState.Normal && IsVisible) (_normalAt, _normalSize) = (Position, ClientSize);
    }

    /// <summary>前に閉じたときの場所と大きさで開く。その画面がもうなければ、大きさだけ使う。</summary>
    public void Restore(WindowPlace? p)
    {
        if (p == null) return;
        var area = Screens.All.Select(s => s.WorkingArea).FirstOrDefault(a => TitleVisible(p, a));
        if (area != default)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(p.X, p.Y);
        }
        (Width, Height) = (Math.Max(MinWidth, p.Width), Math.Max(MinHeight, p.Height));
        (_normalAt, _normalSize) = (new PixelPoint(p.X, p.Y), new Size(Width, Height));
        if (p.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>つかんで動かせるだけのタイトルバーが、この画面に出るか</summary>
    internal static bool TitleVisible(WindowPlace p, PixelRect area) =>
        p.Y >= area.Y - 20 && p.Y < area.Bottom - 40 && p.X + p.Width > area.X + 100 && p.X < area.Right - 100;

    private void SavePlace()
    {
        NotePlace();
        // 最大化したまま別の画面へ移したときは、次もその画面で開く
        if (WindowState == WindowState.Maximized && Screens.ScreenFromWindow(this) is { } now && !now.Bounds.Contains(_normalAt + new PixelPoint(100, 20)))
            _normalAt = now.WorkingArea.Position + new PixelPoint(40, 40);
        if (_normalSize.Width > 0) Vm?.SaveWindow(new WindowPlace(_normalAt.X, _normalAt.Y, _normalSize.Width, _normalSize.Height, WindowState == WindowState.Maximized));
    }

    private void CloseFlyout(object? sender, RoutedEventArgs e) => AddPresetButton.Flyout?.Hide();

    private async void PickFolder(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "保存するフォルダー" });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path && Vm != null) Vm.SaveFolder = path;
    }

    private async void CopyDiagnostics(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || await Vm.GetDiagnosticsAsync() is not { } text || Clipboard == null) return;
        await Clipboard.SetTextAsync(text);
        Vm.Message = "診断情報をコピーしました（シリアル番号を含みます）。";
    }

    private void OpenSaved(object? sender, RoutedEventArgs e)
    {
        if (Vm?.LastSaved is not { } file) return;
        var info = OperatingSystem.IsWindows() ? new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")
            : OperatingSystem.IsMacOS() ? new ProcessStartInfo("open") { ArgumentList = { "-R", file } }
            : new ProcessStartInfo("xdg-open") { ArgumentList = { Path.GetDirectoryName(file)! } };
        try { Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { Vm.Message = file; }
    }

    private void PagesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Delete or Key.Back)) return;
        Vm?.DeleteCommand.Execute(null);
        e.Handled = true;
    }

    private async void ClearPages(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || !Vm.ClearCommand.CanExecute(null)) return;
        if (Vm.HasUnsaved && !await ConfirmAsync("まだ保存していないページがあります。消しますか？", "消す")) return;
        Vm.ClearCommand.Execute(null);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        SavePlace();
        if (_closeConfirmed || Vm is not { } vm || !(vm.HasUnsaved || vm.IsSaving)) return;
        e.Cancel = true;
        if (vm.IsSaving) { vm.Message = "保存が終わるまでお待ちください。"; return; }
        if (!await ConfirmAsync("まだ保存していないページがあります。保存せずに終わりますか？", "保存せずに終わる")) return;
        _closeConfirmed = true;
        Close();
    }

    private async void UpdateNow(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || !await vm.DownloadUpdateAsync()) return;
        if (vm.IsScanning || vm.IsSaving) { vm.Message = "スキャンや保存が終わってから、もう一度「更新」を押してください。"; return; }
        if (vm.HasUnsaved && !await ConfirmAsync("まだ保存していないページがあります。保存せずに更新しますか？", "保存せずに更新")) return;
        SavePlace();
        if (!vm.InstallUpdate()) return;
        _closeConfirmed = true;
        Close();
    }

    private async Task<bool> ConfirmAsync(string text, string yes)
    {
        var ok = new Button { Content = yes };
        var cancel = new Button { Content = "やめる", IsCancel = true, IsDefault = true };
        var dialog = new Window
        {
            Title = "Scan Hunter", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(20), Spacing = 16, MaxWidth = 420,
                Children =
                {
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        ok.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }
}
