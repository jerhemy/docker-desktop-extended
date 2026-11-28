using Avalonia.Controls;
using DockerDesktopExtended.App.ViewModels;

namespace DockerDesktopExtended.App.Views;

/// <summary>
/// The Settings modal. It binds straight to the main view model, so context changes made
/// here show up in the picker and pages at once. Tabs: Contexts (add, edit, use, remove).
/// </summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(MainWindowViewModel vm) : this() => DataContext = vm;
}
