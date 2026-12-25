using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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
        _ = new PageDragger(PageList, DropLine, (page, at) => Vm?.MoveTo(page, at));
        HoldButton.AddHandler(PointerPressedEvent, (_, _) => Viewer.ShowOriginal = true, RoutingStrategies.Tunnel);
        HoldButton.AddHandler(PointerReleasedEvent, (_, _) => Viewer.ShowOriginal = false, RoutingStrategies.Tunnel, handledEventsToo: true);
        HoldButton.PointerCaptureLost += (_, _) => Viewer.ShowOriginal = false;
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
        if (!await vm.InstallUpdateAsync()) return;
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
