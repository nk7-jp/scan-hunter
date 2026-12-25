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
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.Exit += (_, _) => vm.Dispose();
            _ = vm.ConnectOnStartAsync();
            _ = vm.WatchUpdatesAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
