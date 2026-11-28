using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// One container on one context. Instances are kept stable across refreshes (updated
/// in place by ID) so grid selection and an open log stream survive each poll.
/// </summary>
public partial class ContainerViewModel : ContainerRow
{
    public ContainerViewModel(ContextViewModel owner, ContainerSummary summary)
    {
        Owner = owner;
        Summary = summary;
    }

    public ContextViewModel Owner { get; }

    public string Id => Summary.Id;
    public override string ContextName => Owner.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Image), nameof(State), nameof(StatusText), nameof(PortsText),
        nameof(ComposeProject), nameof(IsRunning), nameof(IsStopped), nameof(ShortId), nameof(RemoveConfirmText), nameof(ToggleRunTip))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand))]
    public partial ContainerSummary Summary { get; set; }

    public string ToggleRunTip => IsRunning ? "Stop" : "Start";

    /// <summary>The row's single start/stop button.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task ToggleRun() => IsRunning ? RunAsync(c => c.StopContainerAsync(Id)) : RunAsync(c => c.StartContainerAsync(Id));

    /// <summary>Latest CPU/memory sample; cleared when the container stops.</summary>
    [ObservableProperty]
    public partial ContainerStatsSnapshot? Stats { get; set; }

    partial void OnStatsChanged(ContainerStatsSnapshot? value) => NotifyStatsChanged();

    // Stats columns blank out when a container stops, so they depend on the summary too.
    partial void OnSummaryChanged(ContainerSummary value) => NotifyStatsChanged();

    /// <summary>Ticked in the grid's checkbox column, for bulk actions.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    partial void OnIsCheckedChanged(bool value) => Owner.NotifySelectionChanged();

    /// <summary>True while shown under its compose project row (adds the indent).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NameIndent))]
    public partial bool IsGroupChild { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(RestartCommand),
        nameof(RemoveCommand), nameof(AskRemoveCommand), nameof(ToggleRunCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsConfirmingRemove { get; set; }

    public override string Name => Summary.Name;
    public override string Image => Summary.Image;
    public override string StatusText => Summary.Status;
    public override string PortsText => Summary.PortsText;
    public override bool IsRunning => Summary.IsRunning;
    public override double? CpuPercent => IsRunning ? Stats?.CpuPercent : null;
    public override ulong? MemoryUsage => IsRunning ? Stats?.MemoryUsage : null;
    public override ulong? MemoryLimit => IsRunning ? Stats?.MemoryLimit : null;
    public override Thickness NameIndent => IsGroupChild ? new Thickness(26, 0, 0, 0) : new Thickness(0);

    public string ShortId => Summary.ShortId;
    public string State => Summary.State;
    public string? ComposeProject => Summary.ComposeProject;
    public bool IsStopped => !IsRunning;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool ShowActions => !IsConfirmingRemove;
    public string RemoveConfirmText => IsRunning ? "Force remove?" : "Remove?";

    /// <summary>True if any of the searchable fields contain <paramref name="filter"/>.</summary>
    public bool Matches(string filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Image.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        (ComposeProject?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
        ContextName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith(filter, StringComparison.OrdinalIgnoreCase);

    private bool CanStart => !IsBusy && !IsRunning;
    private bool CanStopOrRestart => !IsBusy && IsRunning;
    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => RunAsync(c => c.StartContainerAsync(Id));

    [RelayCommand(CanExecute = nameof(CanStopOrRestart))]
    private Task StopAsync() => RunAsync(c => c.StopContainerAsync(Id));

    [RelayCommand(CanExecute = nameof(CanStopOrRestart))]
    private Task RestartAsync() => RunAsync(c => c.RestartContainerAsync(Id));

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task RemoveAsync()
    {
        IsConfirmingRemove = false;
        // A running container can only be removed with force (the engine kills it first).
        return RunAsync(c => c.RemoveContainerAsync(Id, force: IsRunning));
    }

    private async Task RunAsync(Func<DockerEngineClient, Task> action)
    {
        if (Owner.Client is not { } client) return;

        IsBusy = true;
        Error = null;
        try
        {
            await action(client);
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }

        // Pick up the new state right away instead of waiting for the next poll.
        await Owner.RefreshContainersAsync(CancellationToken.None);
    }
}
