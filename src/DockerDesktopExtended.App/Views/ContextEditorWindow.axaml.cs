using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DockerDesktopExtended.App.ViewModels;

namespace DockerDesktopExtended.App.Views;

public partial class ContextEditorWindow : Window
{
    public ContextEditorWindow() => InitializeComponent();

    public ContextEditorWindow(ContextEditorViewModel vm) : this()
    {
        DataContext = vm;
        vm.CloseRequested += (_, saved) => Close(saved);
    }

    /// <summary>File pickers are a view concern; the chosen path goes back into the view model.</summary>
    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ContextEditorViewModel vm || sender is not Button { Tag: string which }) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = which switch { "ca" => "CA certificate", "cert" => "Client certificate", _ => "Client key" },
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PEM files") { Patterns = ["*.pem", "*.crt", "*.cer", "*.key"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;

        switch (which)
        {
            case "ca": vm.CaFile = path; break;
            case "cert": vm.CertFile = path; break;
            default: vm.KeyFile = path; break;
        }
    }
}
