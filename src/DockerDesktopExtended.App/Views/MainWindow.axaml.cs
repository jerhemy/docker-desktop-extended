using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DockerDesktopExtended.App.ViewModels;
using DockerDesktopExtended.Core.Engine;
using Iciclecreek.Terminal;

namespace DockerDesktopExtended.App.Views;

/// <summary>
/// View-only behaviour that doesn't belong in a view model: sizing the bottom pane,
/// keeping logs scrolled to the newest line, copying log lines, keeping the Actions
/// column last, and hosting one terminal control per shell session.
/// </summary>
public partial class MainWindow : Window
{
    private const double DefaultPaneHeight = 320;

    private MainWindowViewModel? _vm;
    private LogViewModel? _logs;
    private double _paneHeight = DefaultPaneHeight;

    /// <summary>
    /// A terminal control owns its screen buffer and scrollback, so each shell keeps its own
    /// control; switching containers swaps which one is shown instead of clearing one.
    /// </summary>
    private readonly Dictionary<ShellSessionViewModel, TerminalControl> _terminals = new();

    public MainWindow() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelPropertyChanged;
            _vm.ShowContextEditor = editor => new ContextEditorWindow(editor).ShowDialog<bool>(DialogOwner);
            _vm.ShowImageLayers = layers => new ImageLayersWindow(layers).Show(this);
            _vm.Confirm = (title, message, confirmText, destructive) =>
                ConfirmWindow.AskAsync(DialogOwner, title, message, confirmText, destructive);
            _vm.PromptText = (title, message, initial) => PromptWindow.AskAsync(DialogOwner, title, message, initial);
            _vm.ShowDocument = doc => new TextDocumentWindow(doc).Show(this);
            _vm.PickFilesToOpen = async title =>
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions { Title = title, AllowMultiple = true });
                return picked.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            };
            _vm.PickFileToSave = async (title, suggested) =>
            {
                var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions { Title = title, SuggestedFileName = suggested });
                return file?.TryGetLocalPath();
            };
            _vm.LogsPage.LinesAppended += OnMergedLinesAppended;
        }
    }

    // ---- Settings modal ------------------------------------------------------

    private SettingsWindow? _settings;

    /// <summary>Dialogs open over the Settings modal while it's up, else over this window.</summary>
    private Window DialogOwner => _settings ?? (Window)this;

    private async void OnOpenSettings(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_vm is null || _settings is not null) return;
        _settings = new SettingsWindow(_vm);
        try { await _settings.ShowDialog(this); }
        finally { _settings = null; }
    }

    /// <summary>Logs page: keep the newest line in view while following.</summary>
    private void OnMergedLinesAppended(object? sender, EventArgs e)
    {
        if (_vm?.LogsPage is not { Follow: true } page || page.Lines.Count == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (page.Lines.Count > 0) MergedLogList.ScrollIntoView(page.Lines.Count - 1);
        }, DispatcherPriority.Background);
    }

    /// <summary>File browser: double-click opens a folder or edits a file.</summary>
    private void OnFileDoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (_vm?.CurrentFiles is { } files && files.Selected is { } row)
            files.ActivateCommand.Execute(row);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.ShowContextColumn):
                // DataGrid columns aren't in the visual tree, so their visibility is set here rather than bound.
                var show = _vm?.ShowContextColumn ?? true;
                foreach (var (_, grid) in Grids)
                foreach (var column in grid.Columns.Where(c => ColumnKey(c) == "ContextName"))
                    column.IsVisible = show;
                break;

            case nameof(MainWindowViewModel.Logs):
                OnPaneContainerChanged();
                break;

            case nameof(MainWindowViewModel.ShowPane):
                SizePane();
                break;

            case nameof(MainWindowViewModel.CurrentShell):
                ShowShell(_vm?.CurrentShell);
                break;

            case nameof(MainWindowViewModel.PaneTabIndex) when _vm is { IsShellPaneTab: true, CurrentShell: { } shell }:
                if (_terminals.TryGetValue(shell, out var terminal)) Dispatcher.UIThread.Post(() => terminal.Focus());
                break;
        }
    }

    // ---- Bottom pane ----------------------------------------------------------

    private void OnPaneContainerChanged()
    {
        if (_logs is not null) _logs.LinesAppended -= OnLinesAppended;
        _logs = _vm?.Logs;
        if (_logs is not null) _logs.LinesAppended += OnLinesAppended;
        SizePane();
    }

    /// <summary>
    /// Row 3 is the logs/shell/files pane (containers page only): open at the last height
    /// the user dragged it to, or collapse.
    /// </summary>
    private void SizePane()
    {
        var row = MainArea.RowDefinitions[3];
        if (_vm is not { ShowPane: true })
        {
            if (row.ActualHeight > 50) _paneHeight = row.ActualHeight;
            row.Height = new GridLength(0);
        }
        else if (row.Height.Value < 1)
        {
            row.Height = new GridLength(_paneHeight);
        }
    }

    private void OnLinesAppended(object? sender, EventArgs e)
    {
        if (_logs is not { Follow: true } logs || logs.Lines.Count == 0) return;
        // Wait for layout so the new items exist before scrolling to them.
        Dispatcher.UIThread.Post(() =>
        {
            if (logs.Lines.Count > 0) LogList.ScrollIntoView(logs.Lines.Count - 1);
        }, DispatcherPriority.Background);
    }

    private async void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!ctrl) return;

        if (e.Key == Key.A)
        {
            LogList.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.C && _logs is { } logs && LogList.SelectedItems is { Count: > 0 } selected)
        {
            e.Handled = true;
            var set = selected.OfType<LogLine>().ToHashSet();
            // SelectedItems is in click order; copy in log order.
            var text = string.Join(Environment.NewLine, logs.Lines.Where(set.Contains).Select(l => l.Text));
            if (GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        }
    }

    // ---- Shell ----------------------------------------------------------------

    /// <summary>
    /// Every session's terminal stays in the visual tree (hidden when not current): a control
    /// that leaves the tree stops pumping its PTY, which would freeze the shell and miss its exit.
    /// </summary>
    private void ShowShell(ShellSessionViewModel? shell)
    {
        if (shell is not null && !_terminals.ContainsKey(shell))
        {
            var created = new TerminalControl
            {
                FontSize = 13,
                // Slate rather than pure black, matching the title bar.
                Background = (IBrush?)Avalonia.Application.Current?.FindResource("TerminalBackgroundBrush") ?? Brushes.Black,
                Foreground = (IBrush?)Avalonia.Application.Current?.FindResource("TerminalForegroundBrush") ?? Brushes.White,
                BufferSize = 5000,
                IsVisible = false,
            };
            _terminals[shell] = created;
            ShellHost.Children.Add(created);
            shell.ConnectionReady += OnShellConnectionReady;
            shell.PropertyChanged += OnShellPropertyChanged;
        }

        foreach (var (s, t) in _terminals) t.IsVisible = s == shell;

        if (shell is not null && _terminals.TryGetValue(shell, out var terminal))
        {
            AttachIfReady(shell, terminal);
            Dispatcher.UIThread.Post(() => terminal.Focus(), DispatcherPriority.Background);
        }
    }

    private void OnShellConnectionReady(object? sender, EventArgs e)
    {
        if (sender is ShellSessionViewModel shell && _terminals.TryGetValue(shell, out var terminal))
            AttachIfReady(shell, terminal);
    }

    /// <summary>A session that's gone for good (container removed) releases its control.</summary>
    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ShellSessionViewModel shell && _vm is not null && e.PropertyName == nameof(ShellSessionViewModel.Status) &&
            shell.Connection is null && !shell.IsConnecting && _vm.CurrentShell != shell)
        {
            ForgetTerminal(shell);
        }
    }

    /// <summary>
    /// Points the terminal at the session's current exec. The control needs its template
    /// applied first, so this runs once it's in the tree, and again after a reconnect.
    /// </summary>
    private void AttachIfReady(ShellSessionViewModel shell, TerminalControl terminal)
    {
        if (shell.Connection is not { } connection) return;
        if (terminal.Tag == connection) return; // already attached to this exec

        void Attach()
        {
            if (terminal.Tag == connection) return;
            terminal.ApplyTemplate();
            if (terminal.Tag is not null) terminal.DetachConnection();
            terminal.AttachConnection(connection);
            terminal.Tag = connection;

            // The exec was created at a guessed size; send the real one now and on every resize.
            terminal.Terminal.Resized += (_, _) => SyncSize(terminal, connection);
            Dispatcher.UIThread.Post(() => SyncSize(terminal, connection), DispatcherPriority.Background);
            terminal.Focus();
        }

        if (TopLevel.GetTopLevel(terminal) is not null)
        {
            Attach();
        }
        else
        {
            void OnAttached(object? s, Avalonia.VisualTreeAttachmentEventArgs a)
            {
                terminal.AttachedToVisualTree -= OnAttached;
                Attach();
            }
            terminal.AttachedToVisualTree += OnAttached;
        }
    }

    private static void SyncSize(TerminalControl terminal, Terminal.DockerExecPtyConnection connection)
    {
        if (terminal.Tag != connection) return; // replaced by a reconnect
        connection.Resize(terminal.Terminal.Cols, terminal.Terminal.Rows);
    }

    private void ForgetTerminal(ShellSessionViewModel shell)
    {
        if (!_terminals.Remove(shell, out var terminal)) return;
        shell.ConnectionReady -= OnShellConnectionReady;
        shell.PropertyChanged -= OnShellPropertyChanged;
        ShellHost.Children.Remove(terminal);
    }

}
