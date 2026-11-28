using Avalonia.Controls;
using DockerDesktopExtended.App.ViewModels;

namespace DockerDesktopExtended.App.Views;

public partial class TextDocumentWindow : Window
{
    private bool _confirmedClose;

    public TextDocumentWindow() => InitializeComponent();

    public TextDocumentWindow(TextDocumentViewModel vm) : this()
    {
        DataContext = vm;
        vm.Close = Close;
        Opened += async (_, _) => await vm.LoadAsync();
    }

    /// <summary>Unsaved edits: ask before throwing them away.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_confirmedClose || DataContext is not TextDocumentViewModel { IsDirty: true } vm) return;

        e.Cancel = true;
        if (await ConfirmWindow.AskAsync(this, "Discard changes?", $"{vm.Title} has unsaved changes.", "Discard", destructive: true))
        {
            _confirmedClose = true;
            Close();
        }
    }
}
