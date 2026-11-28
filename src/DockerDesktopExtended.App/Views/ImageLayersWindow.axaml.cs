using Avalonia.Controls;
using DockerDesktopExtended.App.ViewModels;

namespace DockerDesktopExtended.App.Views;

public partial class ImageLayersWindow : Window
{
    public ImageLayersWindow() => InitializeComponent();

    public ImageLayersWindow(ImageLayersViewModel vm) : this()
    {
        DataContext = vm;
        Opened += async (_, _) => await vm.LoadAsync();
    }

    /// <summary>Dim metadata-only steps (rows are recycled, so set it every time).</summary>
    private void OnLoadingRow(object? sender, DataGridRowEventArgs e) =>
        e.Row.Classes.Set("empty", e.Row.DataContext is LayerRow { IsEmpty: true });
}
