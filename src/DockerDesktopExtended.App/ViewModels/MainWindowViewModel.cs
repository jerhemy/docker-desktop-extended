using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Contexts;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public enum MainTab { Containers = 0, Images = 1, Volumes = 2, Networks = 3, Builds = 4, Logs = 5 }

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    /// <summary>Health and stats cadence. Container/image/volume changes arrive as events instead.</summary>
    private static readonly TimeSpan AutoRefreshInterval = TimeSpan.FromSeconds(10);
    private const int FullReloadEveryTicks = 6; // 60 s safety net while events are live

    private readonly DockerContextStore _store;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _loadedResourcesOnce;

    /// <summary>Compose project rows, keyed by (context, project), kept so expand state survives polls.</summary>
    private readonly Dictionary<(string Context, string Project), ComposeGroupViewModel> _groups = new();

    public MainWindowViewModel(DockerContextStore store)
    {
        _store = store;
        ImageSelection = new RowSelection("image", "images", rows => RemoveEachAsync(rows.OfType<ImageViewModel>(), i => i.RemoveCommand.ExecuteAsync(null), i => i.HasError), () => Confirm);
        VolumeSelection = new RowSelection("volume", "volumes", rows => RemoveEachAsync(rows.OfType<VolumeViewModel>(), v => v.RemoveCommand.ExecuteAsync(null), v => v.HasError), () => Confirm);
        NetworkSelection = new RowSelection("network", "networks", rows => RemoveEachAsync(rows.OfType<NetworkViewModel>(), n => n.RemoveCommand.ExecuteAsync(null), n => n.HasError), () => Confirm);
        BuildSelection = new RowSelection("build", "builds", rows => RemoveBuildsAsync(rows.OfType<BuildViewModel>().ToList()), () => Confirm);
    }

    // ---- Checkbox selection on the Images / Volumes / Networks / Builds grids ----

    public RowSelection ImageSelection { get; }
    public RowSelection VolumeSelection { get; }
    public RowSelection NetworkSelection { get; }
    public RowSelection BuildSelection { get; }

    /// <summary>
    /// One at a time, through each row's own remove (so a refusal, e.g. an image a container
    /// still uses, shows on that row). Returns how many failed.
    /// </summary>
    private static async Task<int> RemoveEachAsync<T>(IEnumerable<T> rows, Func<T, Task> remove, Func<T, bool> failed)
    {
        var count = 0;
        foreach (var row in rows.ToList())
        {
            await remove(row);
            if (failed(row)) count++;
        }
        return count;
    }

    /// <summary>Build records go through the CLI, one call per context, then that context's history reloads.</summary>
    private async Task<int> RemoveBuildsAsync(IReadOnlyList<BuildViewModel> builds)
    {
        var errors = new List<string>();
        foreach (var group in builds.GroupBy(b => b.Owner))
        {
            try { await BuildCli.RemoveAsync(group.Key.Name, group.Select(b => b.Id)); }
            catch (Exception ex) { errors.Add($"{group.Key.Name}: {ex.Message}"); }
            await group.Key.RefreshBuildsAsync(BuildCli, _lifetime.Token);
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("  ", errors));
        return 0;
    }

    public ObservableCollection<ContextViewModel> Contexts { get; } = [];

    /// <summary>Flattened tree for the containers grid: project rows followed by their containers.</summary>
    public ObservableCollection<ContainerRow> ContainerRows { get; } = [];
    public ObservableCollection<ImageViewModel> VisibleImages { get; } = [];
    public ObservableCollection<VolumeViewModel> VisibleVolumes { get; } = [];
    public ObservableCollection<NetworkViewModel> VisibleNetworks { get; } = [];
    public ObservableCollection<BuildViewModel> VisibleBuilds { get; } = [];

    /// <summary>The Logs page (merged live logs from several containers).</summary>
    public MergedLogsViewModel LogsPage { get; } = new();

    private BuildHistoryCli? _buildCli;
    private BuildHistoryCli BuildCli => _buildCli ??= new BuildHistoryCli(_store.ConfigDirectory);

    // ---- Sidebar context picker ---------------------------------------------

    /// <summary>"All contexts" followed by each context, for the sidebar dropdown.</summary>
    public ObservableCollection<object> ScopeChoices { get; } = [AllContextsChoice.Instance];

    /// <summary>The dropdown's selection: <see cref="AllContextsChoice"/> or a context.</summary>
    public object SelectedScope
    {
        get => (object?)SelectedContext ?? AllContextsChoice.Instance;
        set
        {
            var ctx = value as ContextViewModel;
            if (value is not null && ctx != SelectedContext) SelectedContext = ctx;
        }
    }

    private void SyncScopeChoices() =>
        CollectionSync.InPlace(ScopeChoices, [AllContextsChoice.Instance, .. Contexts]);

    public string ConfigDirectory => _store.ConfigDirectory;

    // ---- Scope: one context, or all of them ---------------------------------

    /// <summary>The context picked in the sidebar; null means "All contexts".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllSelected), nameof(ScopeTitle), nameof(ScopeSubtitle), nameof(ShowContextColumn),
        nameof(CanActOnSingleContext), nameof(SingleContextHint), nameof(SelectedScope))]
    [NotifyCanExecuteChangedFor(nameof(PullCommand), nameof(AskPruneCommand))]
    public partial ContextViewModel? SelectedContext { get; set; }

    public bool IsAllSelected => SelectedContext is null;
    public bool ShowContextColumn => IsAllSelected;

    /// <summary>Pull and prune act on one engine, so they need a specific context selected.</summary>
    public bool CanActOnSingleContext => SelectedContext is { IsOnline: true };
    public string SingleContextHint => SelectedContext is null ? "Pick a context in the sidebar to pull, create or prune." : "";

    public string ScopeTitle => SelectedContext?.Name ?? "All contexts";

    public string ScopeSubtitle => SelectedContext switch
    {
        null => Summary,
        { IsOnline: true } c => $"{c.EngineSummary} · {c.ResourceSummary}",
        { } c => c.Endpoint,
    };

    /// <summary>Shown instead of the lists when the selected context is offline.</summary>
    public string? ScopeError => SelectedContext is { IsOffline: true } c ? c.Error : null;
    public bool HasScopeError => ScopeError is not null;

    [RelayCommand]
    private void SelectAll() => SelectedContext = null;

    partial void OnSelectedContextChanged(ContextViewModel? oldValue, ContextViewModel? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= OnSelectedContextPropertyChanged;
        if (newValue is not null) newValue.PropertyChanged += OnSelectedContextPropertyChanged;
        RaiseScopeChanged();
        PruneStatus = null;
        PullStatus = null;
        RebuildAll();
        SyncLogSources();
        // A duplicate context isn't polled for stats/resources in the merged view; fetch now.
        _ = RefreshTabDataAsync(newValue is null ? null : [newValue]);
    }

    private void OnSelectedContextPropertyChanged(object? sender, PropertyChangedEventArgs e) => RaiseScopeChanged();

    private void RaiseScopeChanged()
    {
        OnPropertyChanged(nameof(ScopeSubtitle));
        OnPropertyChanged(nameof(ScopeError));
        OnPropertyChanged(nameof(HasScopeError));
        OnPropertyChanged(nameof(CanActOnSingleContext));
        PullCommand.NotifyCanExecuteChanged();
        AskPruneCommand.NotifyCanExecuteChanged();
    }

    // ---- Tabs ---------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContainersTab), nameof(IsImagesTab), nameof(IsVolumesTab), nameof(IsNetworksTab),
        nameof(IsBuildsTab), nameof(IsLogsTab), nameof(PruneLabel), nameof(PageTitle), nameof(ShowPane), nameof(ShowFilter))]
    public partial int SelectedTabIndex { get; set; }

    public MainTab SelectedTab => (MainTab)SelectedTabIndex;
    public bool IsContainersTab => SelectedTab == MainTab.Containers;
    public bool IsImagesTab => SelectedTab == MainTab.Images;
    public bool IsVolumesTab => SelectedTab == MainTab.Volumes;
    public bool IsNetworksTab => SelectedTab == MainTab.Networks;
    public bool IsBuildsTab => SelectedTab == MainTab.Builds;
    public bool IsLogsTab => SelectedTab == MainTab.Logs;

    public string PageTitle => SelectedTab switch
    {
        MainTab.Images => "Images",
        MainTab.Volumes => "Volumes",
        MainTab.Networks => "Networks",
        MainTab.Builds => "Builds",
        MainTab.Logs => "Logs",
        _ => "Containers",
    };

    /// <summary>The logs / shell / files pane belongs to the containers page.</summary>
    public bool ShowPane => HasLogs && IsContainersTab;

    /// <summary>The Logs page has its own filter box.</summary>
    public bool ShowFilter => !IsLogsTab;

    partial void OnSelectedTabIndexChanged(int value)
    {
        IsConfirmingPrune = false;
        PruneStatus = null;
        UpdateVisibleCount();
        _ = RefreshTabDataAsync(null);
    }

    [ObservableProperty]
    public partial string ContainersHeader { get; set; } = "Containers";

    [ObservableProperty]
    public partial string ImagesHeader { get; set; } = "Images";

    [ObservableProperty]
    public partial string VolumesHeader { get; set; } = "Volumes";

    [ObservableProperty]
    public partial string NetworksHeader { get; set; } = "Networks";

    [ObservableProperty]
    public partial string BuildsHeader { get; set; } = "Builds";

    /// <summary>Build-cache size per context in scope, shown on the Builds page.</summary>
    [ObservableProperty]
    public partial string BuildCacheText { get; set; } = "";

    [ObservableProperty]
    public partial string? BuildsError { get; set; }

    // ---- Filters ------------------------------------------------------------

    [ObservableProperty]
    public partial string FilterText { get; set; } = "";

    [ObservableProperty]
    public partial bool ShowStopped { get; set; } = true;

    partial void OnFilterTextChanged(string value) => RebuildAll();
    partial void OnShowStoppedChanged(bool value) => RebuildContainerRows();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNothingToShow))]
    public partial int VisibleCount { get; set; }

    public bool HasNothingToShow => VisibleCount == 0 && !HasScopeError;

    // ---- Container selection + logs -----------------------------------------

    /// <summary>The grid's selected row: a container or a compose project.</summary>
    [ObservableProperty]
    public partial ContainerRow? SelectedRow { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogs), nameof(ShowPane))]
    public partial LogViewModel? Logs { get; set; }

    public bool HasLogs => Logs is not null;

    partial void OnSelectedRowChanged(ContainerRow? value)
    {
        // Losing selection (e.g. a filter hid the row) keeps the stream; picking a container switches it.
        if (value is ContainerViewModel container && Logs?.Container != container)
        {
            OpenLogs(container);
            CurrentShell = _shells.GetValueOrDefault(container);
            OnPropertyChanged(nameof(CanStartShell));
            OnPropertyChanged(nameof(ShellPrompt));
            CurrentFiles = _fileBrowsers.GetValueOrDefault(container);
            _ = ShowFilesIfNeededAsync();
        }
    }

    // ---- Bottom pane: Logs / Shell ------------------------------------------

    /// <summary>0 = Logs, 1 = Shell.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLogsPaneTab), nameof(IsShellPaneTab), nameof(IsFilesPaneTab))]
    public partial int PaneTabIndex { get; set; }

    public bool IsLogsPaneTab => PaneTabIndex == 0;
    public bool IsShellPaneTab => PaneTabIndex == 1;
    public bool IsFilesPaneTab => PaneTabIndex == 2;

    /// <summary>Open shells, one per container, kept while you look at other containers.</summary>
    private readonly Dictionary<ContainerViewModel, ShellSessionViewModel> _shells = new();

    /// <summary>The shell for the container shown in the pane, if one was opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentShell), nameof(CanStartShell))]
    public partial ShellSessionViewModel? CurrentShell { get; set; }

    public bool HasCurrentShell => CurrentShell is not null;

    /// <summary>Show the "Open shell" prompt: a running container with no session yet.</summary>
    public bool CanStartShell => CurrentShell is null && Logs?.Container is { IsRunning: true };

    public string ShellPrompt => Logs?.Container switch
    {
        null => "",
        { IsRunning: false } c => $"{c.Name} is not running. Start it to open a shell.",
        { } c => $"Open an interactive shell in {c.Name} on {c.ContextName}.",
    };

    /// <summary>From a container row's shell button: select it, show the Shell tab, connect.</summary>
    [RelayCommand]
    private Task OpenShellFor(ContainerViewModel container)
    {
        SelectedRow = container;
        PaneTabIndex = 1;
        return EnsureShellAsync(container);
    }

    /// <summary>From the pane's "Open shell" button.</summary>
    [RelayCommand]
    private Task StartShell() => Logs?.Container is { } c ? EnsureShellAsync(c) : Task.CompletedTask;

    private async Task EnsureShellAsync(ContainerViewModel container)
    {
        if (!_shells.TryGetValue(container, out var shell))
        {
            shell = new ShellSessionViewModel(container);
            _shells[container] = shell;
        }
        if (Logs?.Container == container) CurrentShell = shell;
        if (!shell.IsConnected) await shell.ConnectAsync();
    }

    /// <summary>Drop sessions for containers that no longer exist.</summary>
    private void PruneShells()
    {
        var alive = Contexts.SelectMany(c => c.Containers).ToHashSet();
        foreach (var (container, shell) in _shells.Where(kv => !alive.Contains(kv.Key)).ToList())
        {
            shell.Dispose();
            _shells.Remove(container);
            if (CurrentShell == shell) CurrentShell = null;
        }
    }

    private void OpenLogs(ContainerViewModel container)
    {
        DisposeLogs();
        Logs = new LogViewModel(container);
        container.PropertyChanged += OnLoggedContainerChanged;
        Logs.Start();
    }

    /// <summary>Restart the stream automatically when a stopped container comes back.</summary>
    private void OnLoggedContainerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContainerViewModel.IsRunning) &&
            sender is ContainerViewModel { IsRunning: true } &&
            Logs is { IsStreaming: false } logs)
        {
            logs.Start();
        }
    }

    /// <summary>Closes the pane. Open shells keep running and are there again when the container is reselected.</summary>
    [RelayCommand]
    private void CloseLogs()
    {
        DisposeLogs();
        Logs = null;
        CurrentShell = null;
        SelectedRow = null;
    }

    private void DisposeLogs()
    {
        if (Logs is null) return;
        Logs.Container.PropertyChanged -= OnLoggedContainerChanged;
        Logs.Dispose();
    }

    // ---- Pull (images tab) --------------------------------------------------

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PullCommand))]
    public partial string PullReference { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PullCommand))]
    public partial bool IsPulling { get; set; }

    [ObservableProperty]
    public partial string? PullStatus { get; set; }

    private bool CanPull => CanActOnSingleContext && !IsPulling && !string.IsNullOrWhiteSpace(PullReference);

    [RelayCommand(CanExecute = nameof(CanPull))]
    private async Task PullAsync()
    {
        if (SelectedContext is not { Client: { } client } ctx) return;

        var reference = PullReference.Trim();
        IsPulling = true;
        PullStatus = $"Pulling {reference}…";
        var layers = new Dictionary<string, string>();
        try
        {
            await foreach (var p in client.PullImageAsync(reference, _lifetime.Token))
            {
                if (p.Id is { } id && p.Status is { } st && st.Length > 0 && !st.StartsWith("Pulling from", StringComparison.Ordinal))
                    layers[id] = st;

                var done = layers.Values.Count(s => s is "Pull complete" or "Already exists");
                PullStatus = layers.Count > 0
                    ? $"{reference}: {done}/{layers.Count} layers · {p.Status} {p.Progress}".TrimEnd()
                    : $"{reference}: {p.Status}";
            }
            PullStatus = $"Pulled {reference} to {ctx.Name}.";
            PullReference = "";
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            PullStatus = $"Pull failed: {DockerEngineClient.Describe(ex)}";
        }
        finally
        {
            IsPulling = false;
        }

        await ctx.RefreshImagesAsync(_lifetime.Token);
    }

    // ---- Prune (images / volumes tabs) --------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPruneButton))]
    public partial bool IsConfirmingPrune { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskPruneCommand))]
    public partial bool IsPruning { get; set; }

    [ObservableProperty]
    public partial string? PruneStatus { get; set; }

    public bool ShowPruneButton => !IsConfirmingPrune;

    public string PruneLabel => SelectedTab switch { MainTab.Volumes => "Prune anonymous volumes", MainTab.Networks => "Prune unused networks", MainTab.Builds => "Prune build cache", _ => "Prune dangling images" };

    public string PruneConfirmText => IsBuildsTab
        ? $"Delete unused build cache on {SelectedContext?.Name}? Later builds re-run the steps it covered."
        : IsNetworksTab
        ? $"Delete networks no container is connected to on {SelectedContext?.Name}? Built-in networks are kept."
        : IsVolumesTab
        ? $"Delete unused anonymous volumes on {SelectedContext?.Name}? Their data is lost. Named volumes are kept."
        : $"Delete untagged images that no container uses on {SelectedContext?.Name}?";

    private bool CanPrune => CanActOnSingleContext && !IsPruning;

    [RelayCommand(CanExecute = nameof(CanPrune))]
    private void AskPrune()
    {
        OnPropertyChanged(nameof(PruneConfirmText));
        IsConfirmingPrune = true;
    }

    [RelayCommand]
    private void CancelPrune() => IsConfirmingPrune = false;

    [RelayCommand]
    private async Task PruneAsync()
    {
        IsConfirmingPrune = false;
        if (SelectedContext is not { Client: { } client } ctx) return;

        IsPruning = true;
        PruneStatus = "Pruning…";
        try
        {
            if (IsBuildsTab)
            {
                var (removed, reclaimed) = await client.PruneBuildCacheAsync(_lifetime.Token);
                PruneStatus = $"Removed {removed} cache record(s), reclaimed {Formatting.Bytes(reclaimed)}.";
                await ctx.RefreshBuildsAsync(BuildCli, _lifetime.Token);
            }
            else if (IsNetworksTab)
            {
                var removed = await client.PruneNetworksAsync(_lifetime.Token);
                PruneStatus = removed.Count == 0 ? "No unused networks." : $"Removed {removed.Count} network(s): {string.Join(", ", removed)}.";
                await ctx.RefreshNetworksAsync(_lifetime.Token);
            }
            else if (IsVolumesTab)
            {
                // Same as `docker volume prune` without --all: named volumes are never touched.
                var r = await client.PruneVolumesAsync(includeNamed: false, _lifetime.Token);
                PruneStatus = $"Removed {r.Count} volume(s), reclaimed {Formatting.Bytes(r.SpaceReclaimed)}.";
                await ctx.RefreshVolumesAsync(_lifetime.Token);
            }
            else
            {
                var r = await client.PruneImagesAsync(_lifetime.Token);
                PruneStatus = $"Removed {r.Count} image layer(s), reclaimed {Formatting.Bytes(r.SpaceReclaimed)}.";
                await ctx.RefreshImagesAsync(_lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            PruneStatus = $"Prune failed: {DockerEngineClient.Describe(ex)}";
        }
        finally
        {
            IsPruning = false;
        }
    }

    // ---- Create network (networks tab) --------------------------------------

    [ObservableProperty]
    public partial bool IsCreateNetworkOpen { get; set; }

    [ObservableProperty] public partial string NewNetworkName { get; set; } = "";
    [ObservableProperty] public partial string NewNetworkDriver { get; set; } = "bridge";
    [ObservableProperty] public partial string NewNetworkSubnet { get; set; } = "";
    [ObservableProperty] public partial string NewNetworkGateway { get; set; } = "";
    [ObservableProperty] public partial bool NewNetworkInternal { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateNetworkCommand))]
    public partial bool IsCreatingNetwork { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCreateNetworkError))]
    public partial string? CreateNetworkError { get; set; }

    public bool HasCreateNetworkError => !string.IsNullOrEmpty(CreateNetworkError);

    public string[] NetworkDrivers { get; } = ["bridge", "overlay", "macvlan", "ipvlan"];

    private static readonly System.Text.RegularExpressions.Regex NetworkNamePattern = new("^[a-zA-Z0-9][a-zA-Z0-9_.-]*$");

    [RelayCommand]
    private void ToggleCreateNetwork()
    {
        IsCreateNetworkOpen = !IsCreateNetworkOpen;
        CreateNetworkError = null;
    }

    private bool CanCreateNetwork => !IsCreatingNetwork;

    [RelayCommand(CanExecute = nameof(CanCreateNetwork))]
    private async Task CreateNetworkAsync()
    {
        CreateNetworkError = null;
        if (SelectedContext is not { Client: { } client, IsOnline: true } ctx) { CreateNetworkError = "Select an online context first."; return; }

        var name = NewNetworkName.Trim();
        if (!NetworkNamePattern.IsMatch(name)) { CreateNetworkError = "Names start with a letter or digit and use only letters, digits, _ . -"; return; }
        if (ctx.Networks.Any(n => n.Name == name)) { CreateNetworkError = $"\"{name}\" already exists on {ctx.Name}."; return; }

        var subnet = NewNetworkSubnet.Trim();
        var gateway = NewNetworkGateway.Trim();
        if (subnet.Length > 0 && !System.Net.IPNetwork.TryParse(subnet, out _))
        { CreateNetworkError = "Subnet must be CIDR, e.g. 172.30.0.0/16."; return; }
        if (gateway.Length > 0)
        {
            if (subnet.Length == 0) { CreateNetworkError = "A gateway needs a subnet."; return; }
            if (!System.Net.IPAddress.TryParse(gateway, out var gw) || !System.Net.IPNetwork.Parse(subnet).Contains(gw))
            { CreateNetworkError = "The gateway must be an address inside the subnet."; return; }
        }

        IsCreatingNetwork = true;
        try
        {
            var driver = string.IsNullOrWhiteSpace(NewNetworkDriver) ? "bridge" : NewNetworkDriver.Trim();
            var (_, warning) = await client.CreateNetworkAsync(new NetworkCreateSpec(
                name, driver, subnet.Length > 0 ? subnet : null, gateway.Length > 0 ? gateway : null,
                Internal: NewNetworkInternal, Attachable: driver == "overlay"), _lifetime.Token);

            PruneStatus = warning is null ? $"Created network \"{name}\" on {ctx.Name}." : $"Created \"{name}\". Engine warning: {warning}";
            NewNetworkName = NewNetworkSubnet = NewNetworkGateway = "";
            NewNetworkInternal = false;
            IsCreateNetworkOpen = false;
            await ctx.RefreshNetworksAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CreateNetworkError = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsCreatingNetwork = false;
        }
    }

    // ---- Volume sizes -------------------------------------------------------

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CalculateSizesCommand))]
    public partial bool IsCalculatingSizes { get; set; }

    private bool CanCalculateSizes => !IsCalculatingSizes;

    [RelayCommand(CanExecute = nameof(CanCalculateSizes))]
    private async Task CalculateSizesAsync()
    {
        IsCalculatingSizes = true;
        try
        {
            await Task.WhenAll(ScopeContexts().Select(async c =>
            {
                try { await c.CalculateVolumeSizesAsync(_lifetime.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException) { c.ResourceError = DockerEngineClient.Describe(ex); }
            }));
        }
        catch (OperationCanceledException) { }
        finally
        {
            IsCalculatingSizes = false;
        }
    }

    // ---- Summary ------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeSubtitle))]
    public partial string Summary { get; set; } = "Loading contexts…";

    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    // ---- Lifecycle ----------------------------------------------------------

    public async Task InitializeAsync()
    {
        ReloadContexts();
        StartWatching();
        await RefreshAllAsync(forceLists: true);

        using var timer = new PeriodicTimer(AutoRefreshInterval);
        var tick = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
            {
                // Contexts with a live event stream get a full reload only every minute, as a safety net.
                var full = ++tick % FullReloadEveryTicks == 0;
                await RefreshAllAsync(forceLists: full);
            }
        }
        catch (OperationCanceledException)
        {
            // App is closing.
        }
    }

    /// <summary>Re-reads the Docker config folder so contexts added or removed with the CLI show up.</summary>
    [RelayCommand]
    public async Task ReloadAsync()
    {
        ReloadContexts();
        await RefreshAllAsync(forceLists: true);
    }

    /// <summary>The Refresh button: reload everything now, live or not.</summary>
    [RelayCommand]
    public Task RefreshAll() => RefreshAllAsync(forceLists: true);

    private async Task RefreshAllAsync(bool forceLists)
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            // All contexts in parallel; a slow SSH host doesn't hold up the others. Contexts on a live
            // event stream skip the container list on routine polls: events already keep it current.
            await Task.WhenAll(Contexts.Select(c => c.RefreshCoreAsync(includeContainers: forceLists || !c.IsLive, _lifetime.Token)));
            MarkDuplicateEngines();
            RebuildAll();
            UpdateSummary();

            // The current tab's extra data (stats, images or volumes) comes after the lists are on screen.
            await RefreshTabDataAsync(null);

            // Load images and volumes once at startup so their tab counts are right before they're opened.
            if (!_loadedResourcesOnce)
            {
                _loadedResourcesOnce = true;
                await Task.WhenAll(ScopeContexts().Select(async c =>
                {
                    await c.RefreshImagesAsync(_lifetime.Token);
                    await c.RefreshVolumesAsync(_lifetime.Token);
                    await c.RefreshNetworksAsync(_lifetime.Token);
                }));
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>Stats for the containers tab, or the image/volume list for those tabs.</summary>
    private async Task RefreshTabDataAsync(IReadOnlyList<ContextViewModel>? only)
    {
        var targets = only ?? ScopeContexts().ToList();
        try
        {
            await Task.WhenAll(targets.Select(c => SelectedTab switch
            {
                MainTab.Images => c.RefreshImagesAsync(_lifetime.Token),
                MainTab.Volumes => c.RefreshVolumesAsync(_lifetime.Token),
                MainTab.Networks => c.RefreshNetworksAsync(_lifetime.Token),
                MainTab.Builds => c.RefreshBuildsAsync(BuildCli, _lifetime.Token),
                MainTab.Logs => Task.CompletedTask,
                _ => c.RefreshStatsAsync(_lifetime.Token),
            }));

            // Sorted by CPU or memory: re-sort once the new numbers are in.
            if (SelectedTab == MainTab.Containers && ContainerSort.IsStatsKey(ContainerSortKey))
                RebuildContainerRows();
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Re-reads the config folder and reconciles: unchanged contexts keep their view model
    /// (connections, event stream, open shells and logs); removed ones are torn down; a
    /// context whose endpoint changed (or is named in <paramref name="replace"/>) gets a fresh one.
    /// </summary>
    /// <returns>True if any context was added or replaced and needs its first refresh.</returns>
    private bool ReloadContexts(IReadOnlySet<string>? replace = null)
    {
        var latest = _store.LoadAll();
        var latestByName = latest.ToDictionary(c => c.Name);

        foreach (var vm in Contexts.ToList())
        {
            if (!latestByName.TryGetValue(vm.Name, out var info) ||
                info.Endpoint != vm.Context.Endpoint ||
                replace?.Contains(vm.Name) == true)
            {
                RemoveContext(vm);
            }
        }

        var added = false;
        for (var i = 0; i < latest.Count; i++)
        {
            var info = latest[i];
            var existing = Contexts.FirstOrDefault(c => c.Name == info.Name);
            if (existing is null)
            {
                existing = new ContextViewModel(info);
                existing.ContainersChanged += OnContainersChanged;
                existing.ResourcesChanged += OnResourcesChanged;
                existing.ManageRequested += OnManageRequested;
                existing.SelectionChanged += OnSelectionChanged;
                Contexts.Insert(Math.Min(i, Contexts.Count), existing);
                added = true;
            }
            else
            {
                existing.UpdateInfo(info);
                var at = Contexts.IndexOf(existing);
                if (at != i && i < Contexts.Count) Contexts.Move(at, i);
            }
        }

        // Restore last session's sidebar selection, once, if that context still exists.
        if (_pendingContextName is { } pending)
        {
            _pendingContextName = null;
            if (Contexts.FirstOrDefault(c => c.Name == pending) is { } match) SelectedContext = match;
        }

        SyncScopeChoices();
        MarkDuplicateEngines();
        RebuildAll();
        SyncLogSources();
        UpdateSummary();
        return added;
    }

    private void RemoveContext(ContextViewModel vm)
    {
        if (SelectedContext == vm) SelectedContext = null;
        if (Logs?.Container.Owner == vm) CloseLogs();
        foreach (var (container, shell) in _shells.Where(kv => kv.Key.Owner == vm).ToList())
        {
            shell.Dispose();
            _shells.Remove(container);
        }
        foreach (var key in _groups.Keys.Where(k => k.Context == vm.Name).ToList()) _groups.Remove(key);

        vm.ContainersChanged -= OnContainersChanged;
        vm.ResourcesChanged -= OnResourcesChanged;
        vm.ManageRequested -= OnManageRequested;
        vm.SelectionChanged -= OnSelectionChanged;
        vm.Dispose();
        Contexts.Remove(vm);
    }

    // ---- Managing contexts --------------------------------------------------

    private DockerContextCli? _cli;
    private DockerContextCli Cli => _cli ??= new DockerContextCli(_store.ConfigDirectory);

    /// <summary>Set by the window: shows the add/edit dialog, true if saved.</summary>
    public Func<ContextEditorViewModel, Task<bool>>? ShowContextEditor { get; set; }

    /// <summary>Set by the window: (title, message, confirm button, destructive) → confirmed?</summary>
    public Func<string, string, string, bool, Task<bool>>? Confirm { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasManageStatus))]
    public partial string? ManageStatus { get; set; }

    [ObservableProperty]
    public partial bool ManageStatusIsError { get; set; }

    public bool HasManageStatus => !string.IsNullOrEmpty(ManageStatus);

    [RelayCommand]
    private async Task AddContext()
    {
        if (ShowContextEditor is null) return;
        var editor = new ContextEditorViewModel(Cli, Contexts.Select(c => c.Name).ToHashSet());
        if (!await ShowContextEditor(editor)) return;

        await ApplyContextChangeAsync($"Added context \"{editor.Name.Trim()}\".");
        SelectedContext = Contexts.FirstOrDefault(c => c.Name == editor.Name.Trim());
    }

    private async void OnManageRequested(object? sender, ContextViewModel.ManageAction action)
    {
        if (sender is not ContextViewModel ctx) return;
        try
        {
            switch (action)
            {
                case ContextViewModel.ManageAction.Edit:
                    if (ShowContextEditor is null) return;
                    if (await ShowContextEditor(new ContextEditorViewModel(Cli, ctx.Context)))
                        // Same endpoint URL with new certificates still needs a fresh client: replace it.
                        await ApplyContextChangeAsync($"Saved context \"{ctx.Name}\".", replace: ctx.Name);
                    break;

                case ContextViewModel.ManageAction.Use:
                    if (Confirm is not null && !await Confirm(
                            "Switch the docker CLI's context?",
                            $"docker commands in your terminals will run against \"{ctx.Name}\" ({ctx.Endpoint}) until you switch back. " +
                            "This app shows every context either way.",
                            "Use this context", false))
                        return;
                    await Cli.UseAsync(ctx.Name);
                    await ApplyContextChangeAsync($"The docker CLI now uses \"{ctx.Name}\"." +
                        (Environment.GetEnvironmentVariable("DOCKER_CONTEXT") is { Length: > 0 } env
                            ? $" Note: DOCKER_CONTEXT={env} is set in this environment and overrides it."
                            : ""));
                    break;

                case ContextViewModel.ManageAction.Remove:
                    var current = ctx.IsCurrent;
                    if (Confirm is null || !await Confirm(
                            $"Remove context \"{ctx.Name}\"?",
                            $"This deletes the saved connection to {ctx.Endpoint}, including any TLS certificates Docker stored for it. " +
                            "Nothing on the engine itself is touched." +
                            (current ? " It's the docker CLI's current context, so the CLI will switch back to \"default\"." : ""),
                            "Remove", true))
                        return;
                    await Cli.RemoveAsync(ctx.Name, force: current);
                    await ApplyContextChangeAsync($"Removed context \"{ctx.Name}\".");
                    break;
            }
        }
        catch (Exception ex)
        {
            ManageStatusIsError = true;
            ManageStatus = ex.Message.Replace("Error: ", "").Trim();
        }
    }

    private async Task ApplyContextChangeAsync(string message, string? replace = null)
    {
        ManageStatusIsError = false;
        ManageStatus = message;
        var added = ReloadContexts(replace is null ? null : new HashSet<string> { replace });
        if (added) await RefreshAllAsync(forceLists: true);
    }

    // ---- Watching the Docker config folder ----------------------------------

    private IDisposable? _watcher;
    private bool _reloadScheduled;

    /// <summary>Contexts added, removed or switched with the CLI show up without pressing Reload.</summary>
    private void StartWatching() =>
        _watcher = _store.Watch(() => Avalonia.Threading.Dispatcher.UIThread.Post(ScheduleReload));

    private async void ScheduleReload()
    {
        // One CLI command writes several files; wait for it to finish, then reload once.
        if (_reloadScheduled) return;
        _reloadScheduled = true;
        try { await Task.Delay(400, _lifetime.Token); }
        catch (OperationCanceledException) { return; }
        finally { _reloadScheduled = false; }

        if (ReloadContexts()) await RefreshAllAsync(forceLists: true);
    }

    private void OnContainersChanged(object? sender, EventArgs e)
    {
        RebuildContainerRows();
        SyncLogSources();
        PruneShells();
        OnPropertyChanged(nameof(CanStartShell));
        OnPropertyChanged(nameof(ShellPrompt));
        UpdateSummary();
    }

    private void OnResourcesChanged(object? sender, EventArgs e)
    {
        RebuildImages();
        RebuildVolumes();
        RebuildNetworks();
        RebuildBuilds();
    }

    /// <summary>
    /// "default" usually points at the same daemon as a named context (Docker Desktop
    /// exposes two pipes to one engine). Keep the named one; mark the other as a duplicate
    /// so the merged view doesn't list everything twice.
    /// </summary>
    private void MarkDuplicateEngines()
    {
        foreach (var group in Contexts.Where(c => c.Info?.EngineId is { Length: > 0 }).GroupBy(c => c.Info!.EngineId))
        {
            var primary = group.OrderBy(c => c.Context.IsDefault).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).First();
            foreach (var c in group) c.SameEngineAs = c == primary ? null : primary.Name;
        }
        foreach (var c in Contexts.Where(c => c.Info?.EngineId is not { Length: > 0 })) c.SameEngineAs = null;
    }

    /// <summary>The selected context, or every distinct engine in the merged view.</summary>
    private IEnumerable<ContextViewModel> ScopeContexts() =>
        SelectedContext is { } one ? [one] : Contexts.Where(c => !c.IsDuplicate);

    // ---- Rebuilding the visible lists ---------------------------------------

    private void RebuildAll()
    {
        RebuildContainerRows();
        RebuildImages();
        RebuildVolumes();
        RebuildNetworks();
        RebuildBuilds();
    }

    /// <summary>
    /// Builds the flattened tree: one row per compose project (with its containers under
    /// it when expanded) and one row per standalone container. Running items first, then by name.
    /// </summary>
    private void RebuildContainerRows()
    {
        var filter = FilterText.Trim();
        var topLevel = new List<(ContainerRow Row, IReadOnlyList<ContainerViewModel> Children)>();
        var liveGroups = new HashSet<(string, string)>();
        var totalContainers = 0;

        foreach (var ctx in ScopeContexts())
        {
            var visible = ctx.Containers.Where(c => ShowStopped || c.IsRunning).ToList();

            foreach (var project in visible.Where(c => c.ComposeProject is not null).GroupBy(c => c.ComposeProject!))
            {
                // A project name match shows the whole project; otherwise only matching containers.
                var projectMatches = project.Key.Contains(filter, StringComparison.OrdinalIgnoreCase);
                var children = ContainerSort.Apply(project.Where(c => projectMatches || c.Matches(filter)),
                    ContainerSortKey, ContainerSortDescending);
                if (children.Count == 0) continue;

                var key = (ctx.Name, project.Key);
                liveGroups.Add(key);
                if (!_groups.TryGetValue(key, out var group))
                {
                    _groups[key] = group = new ComposeGroupViewModel(ctx, project.Key, OnGroupExpandedChanged)
                    {
                        IsExpanded = _expandedProjects.Contains(GroupKey(ctx.Name, project.Key)),
                    };
                }
                group.SetChildren(children);
                foreach (var c in children) c.IsGroupChild = true;

                topLevel.Add((group, children));
                totalContainers += children.Count;
            }

            foreach (var c in visible.Where(c => c.ComposeProject is null && c.Matches(filter)))
            {
                c.IsGroupChild = false;
                topLevel.Add((c, []));
                totalContainers++;
            }
        }

        // Forget projects that no longer exist (keeps expand state for ones that are just filtered out).
        foreach (var key in _groups.Keys.Where(k => !liveGroups.Contains(k) &&
                                                    !Contexts.Any(c => c.Name == k.Context && c.Containers.Any(x => x.ComposeProject == k.Project))).ToList())
            _groups.Remove(key);

        // Only what's shown can stay selected: a bulk action must never hit a row that's hidden.
        _shownContainers = topLevel.SelectMany(t => t.Row is ContainerViewModel c ? [c] : t.Children).ToHashSet();
        foreach (var hidden in Contexts.SelectMany(c => c.Containers).Where(c => c.IsChecked && !_shownContainers.Contains(c)).ToList())
            hidden.IsChecked = false;

        var childrenOf = topLevel.ToDictionary(t => t.Row, t => t.Children);
        var rows = new List<ContainerRow>();
        foreach (var row in ContainerSort.Apply(topLevel.Select(t => t.Row), ContainerSortKey, ContainerSortDescending))
        {
            rows.Add(row);
            if (row is ComposeGroupViewModel { IsExpanded: true }) rows.AddRange(childrenOf[row]);
        }

        // Re-sorting removes and re-inserts rows, which clears the grid's selection; put it back.
        var selected = SelectedRow;
        CollectionSync.InPlace(ContainerRows, rows);
        if (selected is not null && SelectedRow != selected && rows.Contains(selected)) SelectedRow = selected;
        ContainersHeader = $"Containers ({totalContainers})";
        UpdateVisibleCount();
        UpdateSelectionState();
    }

    // ---- Container sorting --------------------------------------------------

    /// <summary>The containers grid's sort column (a SortMemberPath), or null for the default order.</summary>
    [ObservableProperty]
    public partial string? ContainerSortKey { get; set; }

    [ObservableProperty]
    public partial bool ContainerSortDescending { get; set; }

    /// <summary>A header click: first click sorts, second reverses, third goes back to the default order.</summary>
    public void CycleContainerSort(string key)
    {
        var firstDescending = ContainerSort.StartsDescending(key);
        if (ContainerSortKey != key)
        {
            ContainerSortKey = key;
            ContainerSortDescending = firstDescending;
        }
        else if (ContainerSortDescending == firstDescending)
        {
            ContainerSortDescending = !firstDescending;
        }
        else
        {
            ContainerSortKey = null;
            ContainerSortDescending = false;
        }
        RebuildContainerRows();
    }

    // ---- Checkbox selection + bulk actions ----------------------------------

    /// <summary>Containers currently shown (including inside collapsed projects).</summary>
    private HashSet<ContainerViewModel> _shownContainers = [];

    private List<ContainerViewModel> Checked => _shownContainers.Where(c => c.IsChecked).ToList();

    public int CheckedCount => _shownContainers.Count(c => c.IsChecked);
    public bool HasChecked => CheckedCount > 0;

    public string SelectionText
    {
        get
        {
            var picked = Checked;
            var running = picked.Count(c => c.IsRunning);
            var contexts = picked.Select(c => c.ContextName).Distinct().Count();
            return $"{picked.Count} selected ({running} running)" + (contexts > 1 ? $" across {contexts} contexts" : "");
        }
    }

    /// <summary>The header checkbox: all shown containers, none, or some (null).</summary>
    public bool? AllChecked
    {
        get => _shownContainers.Count == 0 || CheckedCount == 0 ? false
            : CheckedCount == _shownContainers.Count ? true
            : null;
        set
        {
            var check = value ?? true;
            foreach (var c in _shownContainers) c.IsChecked = check;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BulkStartCommand), nameof(BulkStopCommand), nameof(BulkRestartCommand), nameof(BulkRemoveCommand))]
    public partial bool IsBulkBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBulkStatus))]
    public partial string? BulkStatus { get; set; }

    public bool HasBulkStatus => !string.IsNullOrEmpty(BulkStatus);

    private void OnSelectionChanged(object? sender, EventArgs e) => UpdateSelectionState();

    private void UpdateSelectionState()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(AllChecked));
        BulkStartCommand.NotifyCanExecuteChanged();
        BulkStopCommand.NotifyCanExecuteChanged();
        BulkRestartCommand.NotifyCanExecuteChanged();
        BulkRemoveCommand.NotifyCanExecuteChanged();
    }

    private bool CanBulk => HasChecked && !IsBulkBusy;

    [RelayCommand(CanExecute = nameof(CanBulk))]
    private Task BulkStart() => RunBulkAsync("Starting", "Started", "started", c => !c.IsRunning, c => c.StartCommand);

    [RelayCommand(CanExecute = nameof(CanBulk))]
    private Task BulkStop() => RunBulkAsync("Stopping", "Stopped", "stopped", c => c.IsRunning, c => c.StopCommand);

    [RelayCommand(CanExecute = nameof(CanBulk))]
    private Task BulkRestart() => RunBulkAsync("Restarting", "Restarted", "restarted (only running ones restart)", c => c.IsRunning, c => c.RestartCommand);

    [RelayCommand(CanExecute = nameof(CanBulk))]
    private async Task BulkRemove()
    {
        var picked = Checked;
        var running = picked.Count(c => c.IsRunning);
        var names = string.Join(", ", picked.Take(6).Select(c => c.Name)) + (picked.Count > 6 ? $" and {picked.Count - 6} more" : "");
        if (Confirm is null || !await Confirm(
                $"Remove {picked.Count} container(s)?",
                $"{names}.{(running > 0 ? $" {running} running container(s) will be stopped and removed." : "")} " +
                "Their volumes are kept. This can't be undone.",
                "Remove", true))
            return;
        await RunBulkAsync("Removing", "Removed", "removed", _ => true, c => c.RemoveCommand);
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var c in Checked) c.IsChecked = false;
        BulkStatus = null;
    }

    /// <summary>
    /// Runs each container's own command in parallel (each against its own context), skipping
    /// containers the action doesn't apply to, and reports how many succeeded.
    /// </summary>
    private async Task RunBulkAsync(string doing, string done, string ableTo, Func<ContainerViewModel, bool> applies,
        Func<ContainerViewModel, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand> command)
    {
        var targets = Checked.Where(applies).ToList();
        if (targets.Count == 0)
        {
            BulkStatus = $"Nothing to do: none of the selected containers can be {ableTo}.";
            return;
        }

        IsBulkBusy = true;
        BulkStatus = $"{doing} {targets.Count}…";
        try
        {
            await Task.WhenAll(targets.Select(c => command(c).CanExecute(null) ? command(c).ExecuteAsync(null) : Task.CompletedTask));
        }
        finally
        {
            IsBulkBusy = false;
        }

        var failed = targets.Where(c => c.HasError).ToList();
        BulkStatus = failed.Count == 0
            ? $"{done} {targets.Count} container(s)."
            : $"{done} {targets.Count - failed.Count} of {targets.Count}. Failed: {string.Join(", ", failed.Select(c => c.Name))} (see the rows).";
    }

    // ---- Files pane (third tab under the containers list) -------------------

    private readonly Dictionary<ContainerViewModel, FileBrowserViewModel> _fileBrowsers = new();

    /// <summary>The file browser for the container shown in the pane (one per container, so each keeps its folder).</summary>
    [ObservableProperty]
    public partial FileBrowserViewModel? CurrentFiles { get; set; }

    partial void OnPaneTabIndexChanged(int value) => _ = ShowFilesIfNeededAsync();

    private async Task ShowFilesIfNeededAsync()
    {
        if (PaneTabIndex != 2 || Logs?.Container is not { } container) return;
        if (!_fileBrowsers.TryGetValue(container, out var browser))
            _fileBrowsers[container] = browser = new FileBrowserViewModel(this, container);
        CurrentFiles = browser;
        await browser.OpenAsync();
    }

    /// <summary>Set by the window: (title, message, initial text) → text, or null if cancelled.</summary>
    public Func<string, string, string, Task<string?>>? PromptText { get; set; }

    /// <summary>Set by the window: (title) → local files picked (empty if cancelled).</summary>
    public Func<string, Task<IReadOnlyList<string>>>? PickFilesToOpen { get; set; }

    /// <summary>Set by the window: (title, suggested name) → local path, or null.</summary>
    public Func<string, string, Task<string?>>? PickFileToSave { get; set; }

    /// <summary>Set by the window: opens a text window (file editor, build logs).</summary>
    public Action<TextDocumentViewModel>? ShowDocument { get; set; }

    // ---- Build logs ---------------------------------------------------------

    [RelayCommand]
    private void OpenBuildLogs(BuildViewModel? build)
    {
        if (build is null || ShowDocument is null) return;
        var cli = BuildCli;
        ShowDocument(new TextDocumentViewModel(
            $"Build: {build.Name}", $"{build.ContextName} · {build.StatusText} · {build.DurationText} · {build.StepsText}",
            () => cli.LogsAsync(build.ContextName, build.Id)));
    }

    // ---- Image layers window ------------------------------------------------

    /// <summary>Set by the window: opens a (non-modal) layers window.</summary>
    public Action<ImageLayersViewModel>? ShowImageLayers { get; set; }

    /// <summary>An image link in the containers or images grid.</summary>
    [RelayCommand]
    private void OpenImage(object? item)
    {
        var vm = item switch
        {
            // Inspect by the container's image ID: its "Image" may be a tag that now points elsewhere.
            ContainerViewModel { Owner.Client: { } client } c => new ImageLayersViewModel(
                client, string.IsNullOrEmpty(c.Summary.ImageId) ? c.Image : c.Summary.ImageId, c.Image, c.ContextName),
            ImageViewModel { Owner.Client: { } client } i => new ImageLayersViewModel(client, i.Id, i.Name, i.ContextName),
            _ => null,
        };
        if (vm is not null) ShowImageLayers?.Invoke(vm);
    }

    // ---- Settings -----------------------------------------------------------

    /// <summary>Context to select once contexts are loaded (from the last session).</summary>
    private string? _pendingContextName;

    public void ApplySettings(Core.Settings.AppSettings s)
    {
        SelectedTabIndex = Math.Clamp(s.SelectedTab, 0, 5);
        ShowStopped = s.ShowStopped;
        ContainerSortKey = s.ContainerSortKey;
        ContainerSortDescending = s.ContainerSortDescending;
        _pendingContextName = s.SelectedContext;
    }

    public void CaptureSettings(Core.Settings.AppSettings s)
    {
        s.SelectedTab = SelectedTabIndex;
        s.ShowStopped = ShowStopped;
        s.ContainerSortKey = ContainerSortKey;
        s.ContainerSortDescending = ContainerSortDescending;
        s.SelectedContext = SelectedContext?.Name;
    }

    // ---- Expanded projects -------------------------------------------------

    /// <summary>
    /// Compose projects the user expanded, as "context/project". Groups start collapsed each
    /// run; this keeps an expanded one open while its group is rebuilt (e.g. a context reload).
    /// </summary>
    private readonly HashSet<string> _expandedProjects = new(StringComparer.Ordinal);

    public static string GroupKey(string context, string project) => $"{context}/{project}";

    private void OnGroupExpandedChanged(ComposeGroupViewModel group)
    {
        var key = GroupKey(group.Owner.Name, group.Project);
        if (group.IsExpanded) _expandedProjects.Add(key);
        else _expandedProjects.Remove(key);
        RebuildContainerRows();
    }

    private void RebuildImages()
    {
        var filter = FilterText.Trim();
        var images = ScopeContexts()
            .SelectMany(c => c.Images)
            .Where(i => i.Matches(filter))
            .OrderBy(i => i.IsDangling).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ContextName)
            .ToList();
        CollectionSync.InPlace(VisibleImages, images);
        ImageSelection.Sync(images);
        ImagesHeader = $"Images ({images.Count})";
        UpdateVisibleCount();
    }

    private void RebuildVolumes()
    {
        var filter = FilterText.Trim();
        var volumes = ScopeContexts()
            .SelectMany(c => c.Volumes)
            .Where(v => v.Matches(filter))
            .OrderBy(v => v.IsAnonymous).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.ContextName)
            .ToList();
        CollectionSync.InPlace(VisibleVolumes, volumes);
        VolumeSelection.Sync(volumes);
        VolumesHeader = $"Volumes ({volumes.Count})";
        UpdateVisibleCount();
    }

    private void RebuildBuilds()
    {
        var filter = FilterText.Trim();
        var scope = ScopeContexts().ToList();
        var builds = scope
            .SelectMany(c => c.Builds)
            .Where(b => b.Matches(filter))
            .OrderByDescending(b => b.IsRunning).ThenByDescending(b => b.Created)
            .ToList();
        CollectionSync.InPlace(VisibleBuilds, builds);
        BuildSelection.Sync(builds);
        // Build history loads when the page is first opened; don't claim "0" before that.
        var loaded = scope.Any(c => c.Builds.Count > 0 || c.BuildCache is not null || c.BuildsError is not null);
        BuildsHeader = loaded ? $"Builds ({builds.Count})" : "Builds";
        BuildCacheText = string.Join("   ·   ", scope.Select(c => c.BuildCacheText).Where(t => t.Length > 0));
        BuildsError = scope.Select(c => c.BuildsError is { } e ? $"{c.Name}: {e}" : null).FirstOrDefault(e => e is not null);
        UpdateVisibleCount();
    }

    private void SyncLogSources() =>
        LogsPage.SyncSources(ScopeContexts().SelectMany(c => c.Containers));

    private void RebuildNetworks()
    {
        var filter = FilterText.Trim();
        var networks = ScopeContexts()
            .SelectMany(c => c.Networks)
            .Where(n => n.Matches(filter))
            .OrderBy(n => n.IsBuiltIn).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ThenBy(n => n.ContextName)
            .ToList();
        CollectionSync.InPlace(VisibleNetworks, networks);
        NetworkSelection.Sync(networks);
        NetworksHeader = $"Networks ({networks.Count})";
        UpdateVisibleCount();
    }

    private void UpdateVisibleCount() =>
        VisibleCount = SelectedTab switch
        {
            MainTab.Images => VisibleImages.Count,
            MainTab.Volumes => VisibleVolumes.Count,
            MainTab.Networks => VisibleNetworks.Count,
            MainTab.Builds => VisibleBuilds.Count,
            MainTab.Logs => 1, // the Logs page explains itself when empty
            _ => ContainerRows.Count,
        };

    private void UpdateSummary()
    {
        var online = Contexts.Count(c => c.IsOnline);
        var engines = Contexts.Count(c => c.IsOnline && !c.IsDuplicate);
        var running = Contexts.Where(c => !c.IsDuplicate).Sum(c => c.Containers.Count(x => x.IsRunning));
        Summary = $"{Contexts.Count} contexts · {online} online ({engines} distinct engines) · {running} containers running";
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _watcher?.Dispose();
        LogsPage.Dispose();
        DisposeLogs();
        foreach (var shell in _shells.Values) shell.Dispose();
        foreach (var c in Contexts) c.Dispose();
        _lifetime.Dispose();
    }
}
