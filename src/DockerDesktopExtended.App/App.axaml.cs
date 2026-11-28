using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DockerDesktopExtended.App.ViewModels;
using DockerDesktopExtended.App.Views;
using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = new Core.Settings.SettingsStore();
            var vm = new MainWindowViewModel(new DockerContextStore());
            var window = new MainWindow { DataContext = vm, Settings = settings };
            window.ApplySettings(settings.Load());
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => vm.Dispose();
            _ = vm.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
