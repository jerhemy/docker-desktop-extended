using Avalonia;

namespace DockerDesktopExtended.App;

internal static class Program
{
    // Avalonia setup must stay free of UI work until AppMain runs; keep Main minimal.
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
