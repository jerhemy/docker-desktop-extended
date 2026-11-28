using System.Collections.ObjectModel;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// Live log stream for one container. Lines are read on a background task and
/// appended to <see cref="Lines"/> in batches on the UI thread, so a chatty
/// container can't flood the dispatcher.
/// </summary>
public partial class LogViewModel : ObservableObject, IDisposable
{
    private const int MaxLines = 5_000;
    private const int InitialTail = 500;

    private CancellationTokenSource? _cts;

    public LogViewModel(ContainerViewModel container) => Container = container;

    public ContainerViewModel Container { get; }
    public ObservableCollection<LogLine> Lines { get; } = [];

    /// <summary>Raised after each batch is appended; the view uses it to scroll to the end.</summary>
    public event EventHandler? LinesAppended;

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReconnectCommand))]
    public partial bool IsStreaming { get; set; }

    /// <summary>Auto-scroll to the newest line.</summary>
    [ObservableProperty]
    public partial bool Follow { get; set; } = true;

    public string Title => $"{Container.Name}  ·  {Container.ContextName}";

    public void Start()
    {
        StopStream();
        Lines.Clear();
        _cts = new CancellationTokenSource();
        _ = RunAsync(_cts.Token);
    }

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private void Reconnect() => Start();

    private bool CanReconnect => !IsStreaming;

    [RelayCommand]
    private void Clear() => Lines.Clear();

    private async Task RunAsync(CancellationToken ct)
    {
        if (Container.Owner.Client is not { } client)
        {
            Status = "Context is not connected.";
            return;
        }

        IsStreaming = true;
        Status = "Connecting…";

        var channel = Channel.CreateUnbounded<LogLine>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var id = Container.Id;

        // Producer: network + parsing, off the UI thread.
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var line in client.StreamLogsAsync(id, InitialTail, follow: true, ct))
                    channel.Writer.TryWrite(line);
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, CancellationToken.None);

        // Consumer: runs on the UI thread (this method was started there), ~20 batches/s at most.
        try
        {
            var first = true;
            var batch = new List<LogLine>(256);
            while (await channel.Reader.WaitToReadAsync(ct))
            {
                if (first) { Status = "Streaming"; first = false; }

                batch.Clear();
                while (batch.Count < 2_000 && channel.Reader.TryRead(out var line)) batch.Add(line);
                Append(batch);

                await Task.Delay(50, ct);
            }

            Status = Container.IsRunning ? "Log stream closed." : "Container stopped — log stream ended.";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // replaced by a new stream or closed
        }
        catch (Exception ex)
        {
            Status = $"Error: {DockerEngineClient.Describe(ex)}";
        }

        if (!ct.IsCancellationRequested) IsStreaming = false;
    }

    private void Append(List<LogLine> batch)
    {
        if (batch.Count == 0) return;

        foreach (var line in batch) Lines.Add(line);

        var overflow = Lines.Count - MaxLines;
        for (var i = 0; i < overflow; i++) Lines.RemoveAt(0);

        LinesAppended?.Invoke(this, EventArgs.Empty);
    }

    private void StopStream()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => StopStream();
}
