using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.App.Terminal;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// One interactive shell (docker exec -it) into one container. Sessions outlive the
/// selection: switching to another container and back returns to the same shell.
/// </summary>
public partial class ShellSessionViewModel : ObservableObject, IDisposable
{
    private const int InitialCols = 120;
    private const int InitialRows = 30;

    private CancellationTokenSource? _connectCts;

    public ShellSessionViewModel(ContainerViewModel container) => Container = container;

    public ContainerViewModel Container { get; }

    /// <summary>The live exec; the view attaches the terminal control to it.</summary>
    public DockerExecPtyConnection? Connection { get; private set; }

    /// <summary>Raised (on the UI thread) when a new connection is ready to attach.</summary>
    public event EventHandler? ConnectionReady;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReconnectCommand), nameof(EndCommand))]
    [NotifyPropertyChangedFor(nameof(ShowStartPrompt))]
    public partial bool IsConnected { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReconnectCommand))]
    [NotifyPropertyChangedFor(nameof(ShowStartPrompt))]
    public partial bool IsConnecting { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    /// <summary>True until the first connection has been made (the terminal area shows a message instead).</summary>
    public bool ShowStartPrompt => !IsConnected && !IsConnecting && Connection is null;

    public string Title => $"{Container.Name}  ·  {Container.ContextName}";

    public async Task ConnectAsync()
    {
        if (IsConnecting || IsConnected) return;
        if (Container.Owner.Client is not { } client) { Status = "Context is not connected."; return; }
        if (!Container.IsRunning) { Status = "Container is not running. Start it to open a shell."; return; }

        _connectCts?.Cancel();
        _connectCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        IsConnecting = true;
        Status = "Connecting…";
        try
        {
            var connection = await DockerExecPtyConnection.StartAsync(
                client, Container.Id, ExecShell.AutoDetect, InitialCols, InitialRows, _connectCts.Token);

            Connection?.Dispose();
            Connection = connection;
            connection.ProcessExited += OnProcessExited;

            IsConnected = true;
            Status = "Connected";
            OnPropertyChanged(nameof(ShowStartPrompt));
            ConnectionReady?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Status = $"Could not start a shell: {DockerEngineClient.Describe(ex)}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    private void OnProcessExited(object? sender, Porta.Pty.PtyExitedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (sender != Connection) return; // an older connection we already replaced
            IsConnected = false;
            Status = e.ExitCode switch
            {
                0 => "Shell exited.",
                -1 => "Connection lost.",
                // 126/127: the shell binary isn't runnable / doesn't exist (distroless or scratch images).
                126 or 127 => $"No usable shell in this image (exit code {e.ExitCode}).",
                _ => $"Shell exited with code {e.ExitCode}.",
            };
        });
    }

    private bool CanReconnect => !IsConnected && !IsConnecting;

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private Task Reconnect() => ConnectAsync();

    [RelayCommand(CanExecute = nameof(IsConnected))]
    private void End() => Connection?.Kill();

    public void Dispose()
    {
        _connectCts?.Cancel();
        Connection?.Dispose();
    }
}
