using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ScanHunter.App.Services;
using ScanHunter.App.ViewModels;
using ScanHunter.App.Views;

namespace ScanHunter.App;

public class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel(SettingsStore.Default(), Updater.Default());
            var window = new MainWindow { DataContext = vm };
            window.Restore(vm.Window);
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => vm.Dispose();
            if (desktop.Args is ["--update-failed", var reason]) vm.Message = "新しい版に入れ替えられなかったため、前の版に戻しました: " + reason;
            _ = vm.ConnectOnStartAsync();
            _ = vm.WatchUpdatesAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
