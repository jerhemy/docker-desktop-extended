using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// A compose project on one context: the parent row of its containers. Totals (CPU,
/// memory, running count) are summed from the containers currently shown under it.
/// Kept stable across refreshes so its expanded/collapsed state is remembered.
/// </summary>
public partial class ComposeGroupViewModel : ContainerRow
{
    private readonly Action<ComposeGroupViewModel> _layoutChanged;
    private IReadOnlyList<ContainerViewModel> _children = [];

    public ComposeGroupViewModel(ContextViewModel owner, string project, Action<ComposeGroupViewModel> layoutChanged)
    {
        Owner = owner;
        Project = project;
        _layoutChanged = layoutChanged;
    }

    public ContextViewModel Owner { get; }
    public string Project { get; }

    public IReadOnlyList<ContainerViewModel> Children => _children;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpanderAngle))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartAllCommand), nameof(StopAllCommand), nameof(RestartAllCommand), nameof(ToggleAllCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    /// <summary>Rotation for the chevron: pointing right when collapsed, down when expanded.</summary>
    public double ExpanderAngle => IsExpanded ? 90 : 0;

    public override string Name => Project;
    public override string ContextName => Owner.Name;
    public override string Image => _children.Count == 1 ? "1 container" : $"{_children.Count} containers";
    public override string StatusText => $"{RunningCount}/{_children.Count} running";
    public override string PortsText => "";
    public override bool IsRunning => RunningCount > 0;
    public bool HasError => !string.IsNullOrEmpty(Error);

    public int RunningCount => _children.Count(c => c.IsRunning);

    public override double? CpuPercent =>
        _children.Any(c => c.CpuPercent is not null) ? _children.Sum(c => c.CpuPercent ?? 0) : null;

    public override ulong? MemoryUsage =>
        _children.Any(c => c.MemoryUsage is not null) ? (ulong)_children.Sum(c => (decimal)(c.MemoryUsage ?? 0)) : null;

    /// <summary>
    /// No single limit applies to a project (each container can have its own), so a project
    /// row shows total usage only, and Memory % stays blank rather than being misleading.
    /// </summary>
    public override ulong? MemoryLimit => null;

    public override string MemoryText => MemoryUsage is { } u ? $"{Formatting.Bytes((long)u)} total" : "";

    /// <summary>Called on each rebuild with the containers that pass the current filters.</summary>
    public void SetChildren(IReadOnlyList<ContainerViewModel> children)
    {
        foreach (var c in _children) c.PropertyChanged -= OnChildChanged;
        _children = children;
        foreach (var c in _children) c.PropertyChanged += OnChildChanged;
        RaiseTotalsChanged();
    }

    private void OnChildChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ContainerViewModel.Stats) or nameof(ContainerViewModel.Summary))
            RaiseTotalsChanged();
        else if (e.PropertyName is nameof(ContainerViewModel.IsChecked))
            OnPropertyChanged(nameof(IsChecked));
    }

    private void RaiseTotalsChanged()
    {
        OnPropertyChanged(nameof(Image));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(RunningCount));
        OnPropertyChanged(nameof(IsChecked));
        NotifyStatsChanged();
        StartAllCommand.NotifyCanExecuteChanged();
        StopAllCommand.NotifyCanExecuteChanged();
        RestartAllCommand.NotifyCanExecuteChanged();
        ToggleAllCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ToggleAllTip));
    }

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        _layoutChanged(this);
    }

    /// <summary>
    /// The project's checkbox: checked when all its shown containers are, empty when none are,
    /// indeterminate in between. Clicking it checks (or clears) all of them.
    /// </summary>
    public bool? IsChecked
    {
        get => _children.Count == 0 || _children.All(c => !c.IsChecked) ? false
            : _children.All(c => c.IsChecked) ? true
            : null;
        set
        {
            // From indeterminate, a click selects the rest of the project.
            var check = value ?? true;
            foreach (var c in _children) c.IsChecked = check;
            OnPropertyChanged();
        }
    }

    private bool CanStartAll => !IsBusy && _children.Any(c => !c.IsRunning);
    private bool CanStopAll => !IsBusy && _children.Any(c => c.IsRunning);

    public string ToggleAllTip => IsRunning ? "Stop every running container in this project" : "Start every container in this project";

    private bool CanToggleAll => !IsBusy && _children.Count > 0;

    /// <summary>The project's single start/stop button: stop if anything runs, otherwise start everything.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleAll))]
    private Task ToggleAll() => IsRunning ? StopAllAsync() : StartAllAsync();

    [RelayCommand(CanExecute = nameof(CanStartAll))]
    private Task StartAllAsync() =>
        RunAllAsync(_children.Where(c => !c.IsRunning), (client, c) => client.StartContainerAsync(c.Id));

    [RelayCommand(CanExecute = nameof(CanStopAll))]
    private Task StopAllAsync() =>
        RunAllAsync(_children.Where(c => c.IsRunning), (client, c) => client.StopContainerAsync(c.Id));

    [RelayCommand(CanExecute = nameof(CanStopAll))]
    private Task RestartAllAsync() =>
        RunAllAsync(_children.Where(c => c.IsRunning), (client, c) => client.RestartContainerAsync(c.Id));

    /// <summary>
    /// Runs the action on each container in parallel. This is per-container, not
    /// <c>docker compose</c>: it doesn't honour depends_on ordering.
    /// </summary>
    private async Task RunAllAsync(IEnumerable<ContainerViewModel> targets, Func<DockerEngineClient, ContainerViewModel, Task> action)
    {
        if (Owner.Client is not { } client) return;

        IsBusy = true;
        Error = null;
        var errors = new List<string>();
        try
        {
            await Task.WhenAll(targets.ToList().Select(async c =>
            {
                try { await action(client, c); }
                catch (Exception ex) { lock (errors) errors.Add($"{c.Name}: {DockerEngineClient.Describe(ex)}"); }
            }));
        }
        finally
        {
            IsBusy = false;
        }

        if (errors.Count > 0) Error = string.Join("\n", errors);
        await Owner.RefreshContainersAsync(CancellationToken.None);
    }
}
