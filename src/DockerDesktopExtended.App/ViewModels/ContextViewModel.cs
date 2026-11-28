using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Contexts;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public enum ConnectionState { Unknown, Checking, Online, Offline }

/// <summary>One Docker context: its live client, last health check, and its containers.</summary>
public partial class ContextViewModel : ObservableObject, IDisposable
{
    private readonly string? _setupError;
    private bool _refreshing;

    public ContextViewModel(DockerContextInfo context)
    {
        Context = context;
        try
        {
            Client = new DockerEngineClient(context.Endpoint);
        }
        catch (Exception ex)
        {
            // Bad endpoint or unreadable TLS files: show it on the row instead of crashing.
            _setupError = ex.Message;
            State = ConnectionState.Offline;
            Error = ex.Message;
        }
    }

    /// <summary>Raised (on the UI thread) whenever the container list or its items change.</summary>
    public event EventHandler? ContainersChanged;

    /// <summary>Raised when a container's checkbox changes.</summary>
    public event EventHandler? SelectionChanged;

    internal void NotifySelectionChanged() => SelectionChanged?.Invoke(this, EventArgs.Empty);

    public DockerContextInfo Context { get; private set; }

    // ---- Manage (raised to the main view model, which owns the CLI and dialogs) ----

    public enum ManageAction { Edit, Use, Remove }

    public event EventHandler<ManageAction>? ManageRequested;

    /// <summary>"default" comes from DOCKER_HOST and can't be edited or removed through the CLI.</summary>
    public bool CanModify => !Context.IsDefault;
    public bool CanUse => !Context.IsCurrent;

    [RelayCommand(CanExecute = nameof(CanModify))]
    private void Edit() => ManageRequested?.Invoke(this, ManageAction.Edit);

    [RelayCommand(CanExecute = nameof(CanUse))]
    private void Use() => ManageRequested?.Invoke(this, ManageAction.Use);

    [RelayCommand(CanExecute = nameof(CanModify))]
    private void Remove() => ManageRequested?.Invoke(this, ManageAction.Remove);

    /// <summary>
    /// Takes a re-read of the same context (same endpoint): description or "current" may
    /// have changed. A changed endpoint gets a new view model instead, with a new client.
    /// </summary>
    public void UpdateInfo(DockerContextInfo info)
    {
        if (info == Context) return;
        Context = info;
        OnPropertyChanged(nameof(Context));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasDescription));
        OnPropertyChanged(nameof(IsCurrent));
        OnPropertyChanged(nameof(CanUse));
        UseCommand.NotifyCanExecuteChanged();
    }
    internal DockerEngineClient? Client { get; }

    public ObservableCollection<ContainerViewModel> Containers { get; } = [];

    public string Name => Context.Name;
    public string Endpoint => Context.Endpoint.Host;
    public string Description => Context.Description;
    public bool IsCurrent => Context.IsCurrent;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public string TransportLabel => Context.Endpoint.Kind switch
    {
        EndpointKind.NamedPipe => "Named pipe",
        EndpointKind.UnixSocket => "Unix socket",
        EndpointKind.Tcp => Context.Endpoint.HasTls ? "TCP + TLS" : "TCP",
        EndpointKind.Ssh => "SSH",
        _ => "Unknown",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnline), nameof(IsOffline), nameof(IsChecking), nameof(StatusText), nameof(SidebarDetail))]
    public partial ConnectionState State { get; set; } = ConnectionState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInfo), nameof(EngineSummary), nameof(ContainerSummary), nameof(ResourceSummary), nameof(SidebarDetail))]
    public partial EngineInfo? Info { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(SidebarDetail))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial string? LatencyText { get; set; }

    /// <summary>Set when another context reaches the same engine (e.g. "default" and "desktop-linux").</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDuplicate), nameof(SidebarDetail))]
    public partial string? SameEngineAs { get; set; }

    public bool IsOnline => State == ConnectionState.Online;
    public bool IsOffline => State == ConnectionState.Offline;
    public bool IsChecking => State == ConnectionState.Checking;
    public bool HasInfo => Info is not null;
    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool IsDuplicate => SameEngineAs is not null;

    public string StatusText => State switch
    {
        ConnectionState.Online => "Online",
        ConnectionState.Offline => "Offline",
        ConnectionState.Checking => "Checking…",
        _ => "Not checked",
    };

    /// <summary>The one-line status under the name in the sidebar.</summary>
    public string SidebarDetail => State switch
    {
        ConnectionState.Online when SameEngineAs is not null => $"Same engine as {SameEngineAs}",
        ConnectionState.Online when Info is not null => $"{Info.ContainersRunning} running · {Info.Containers} total",
        ConnectionState.Offline => "Offline",
        ConnectionState.Checking when Info is null => "Connecting…",
        _ => Info is null ? "" : $"{Info.ContainersRunning} running · {Info.Containers} total",
    };

    public string EngineSummary => Info is null ? "" : $"Engine {Info.ServerVersion} · {Info.OperatingSystem} ({Info.Architecture})";
    public string ContainerSummary => Info is null ? "" : $"{Info.ContainersRunning} running · {Info.ContainersStopped} stopped · {Info.Images} images";
    public string ResourceSummary => Info is null ? "" : $"{Info.Cpus} CPUs · {Info.MemoryBytes / 1024d / 1024 / 1024:0.#} GB";

    /// <summary>Health check, then (if online) the container list. Used by the Refresh buttons.</summary>
    [RelayCommand]
    public Task RefreshAsync(CancellationToken ct) => RefreshCoreAsync(includeContainers: true, ct);

    /// <param name="includeContainers">
    /// False on routine polls while the event stream is live: events already keep the list current,
    /// so the poll only checks health.
    /// </param>
    public async Task RefreshCoreAsync(bool includeContainers, CancellationToken ct)
    {
        if (Client is null)
        {
            Error = _setupError;
            return;
        }
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            // Only show "Checking…" the first time; on polls, keep the last state to avoid flicker.
            if (State == ConnectionState.Unknown) State = ConnectionState.Checking;

            var result = await Client.CheckHealthAsync(ct);
            Info = result.Info ?? Info;
            Error = result.Error;
            LatencyText = result.IsOnline ? $"{result.Latency.TotalMilliseconds:0} ms" : null;
            State = result.IsOnline ? ConnectionState.Online : ConnectionState.Offline;

            if (result.IsOnline)
            {
                EnsureEventsRunning();
                if (includeContainers || Containers.Count == 0) await RefreshContainersAsync(ct);
            }
            else if (Containers.Count > 0)
            {
                Containers.Clear();
                ContainersChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    public async Task RefreshContainersAsync(CancellationToken ct)
    {
        if (Client is null) return;
        try
        {
            var latest = await Client.ListContainersAsync(all: true, ct);
            SyncContainers(latest);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
    }

    /// <summary>Update in place by ID so existing view models (and selection) are preserved.</summary>
    private void SyncContainers(IReadOnlyList<ContainerSummary> latest)
    {
        CollectionSync.ByKey(Containers, latest, c => c.Id, s => s.Id,
            s => new ContainerViewModel(this, s),
            (vm, s) => { if (!SameContainer(vm.Summary, s)) vm.Summary = s; });

        // Stopped containers have no stats; drop the stale sample.
        foreach (var c in Containers.Where(c => !c.IsRunning && c.Stats is not null)) c.Stats = null;

        UpdateUsage();
        ContainersChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Stats --------------------------------------------------------------

    private const int MaxParallelStats = 6;
    private bool _statsRunning;

    /// <summary>
    /// One CPU/memory sample per running container. Each call takes ~1 s on the engine
    /// side, so they run in parallel (capped, since over SSH each is its own connection).
    /// </summary>
    public async Task RefreshStatsAsync(CancellationToken ct)
    {
        if (Client is null || !IsOnline || _statsRunning) return;
        _statsRunning = true;
        try
        {
            using var gate = new SemaphoreSlim(MaxParallelStats);
            await Task.WhenAll(Containers.Where(c => c.IsRunning).ToList().Select(async c =>
            {
                await gate.WaitAsync(ct);
                try { c.Stats = await Client.GetStatsAsync(c.Id, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* container stopped mid-request, or stats unsupported: leave blank */ }
                finally { gate.Release(); }
            }));
        }
        finally
        {
            _statsRunning = false;
        }
    }

    // ---- Images & volumes ---------------------------------------------------

    public ObservableCollection<ImageViewModel> Images { get; } = [];
    public ObservableCollection<VolumeViewModel> Volumes { get; } = [];

    /// <summary>Raised when the image or volume list changes.</summary>
    public event EventHandler? ResourcesChanged;

    [ObservableProperty]
    public partial string? ResourceError { get; set; }

    public async Task RefreshImagesAsync(CancellationToken ct)
    {
        if (Client is null || !IsOnline) return;
        try
        {
            var latest = await Client.ListImagesAsync(ct);
            CollectionSync.ByKey(Images, latest, i => i.Id, s => s.Id,
                s => new ImageViewModel(this, s),
                (vm, s) => { if (!SameImage(vm.Summary, s)) vm.Summary = s; });
            ResourceError = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { ResourceError = DockerEngineClient.Describe(ex); }

        UpdateUsage();
        ResourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RefreshVolumesAsync(CancellationToken ct)
    {
        if (Client is null || !IsOnline) return;
        try
        {
            var latest = await Client.ListVolumesAsync(ct);
            CollectionSync.ByKey(Volumes, latest, v => v.Name, s => s.Name,
                s => new VolumeViewModel(this, s),
                (vm, s) => { if (!SameVolume(vm.Summary, s)) vm.Summary = s; });
            ResourceError = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { ResourceError = DockerEngineClient.Describe(ex); }

        UpdateUsage();
        ResourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the engine to measure every volume (slow on hosts with big volumes).</summary>
    public async Task CalculateVolumeSizesAsync(CancellationToken ct)
    {
        if (Client is null || !IsOnline) return;
        var sizes = await Client.GetVolumeSizesAsync(ct);
        foreach (var v in Volumes)
            v.Size = sizes.TryGetValue(v.Name, out var s) && s >= 0 ? s : null;
    }

    // ---- Builds -------------------------------------------------------------

    public ObservableCollection<BuildViewModel> Builds { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BuildCacheText))]
    public partial BuildCacheSummary? BuildCache { get; set; }

    [ObservableProperty] public partial string? BuildsError { get; set; }

    public string BuildCacheText => BuildCache is { } c
        ? $"{Name}: {Formatting.Bytes(c.Size)} build cache ({Formatting.Bytes(c.Reclaimable)} reclaimable, {c.Count} records)"
        : "";

    /// <summary>Build history comes from the docker CLI (buildx), not the engine API.</summary>
    public async Task RefreshBuildsAsync(BuildHistoryCli cli, CancellationToken ct)
    {
        if (!IsOnline) return;
        try
        {
            var latest = await cli.ListAsync(Name, ct);
            CollectionSync.ByKey(Builds, latest, b => b.Record.Ref, r => r.Ref,
                r => new BuildViewModel(this, r), (vm, r) => vm.Update(r));
            BuildsError = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { BuildsError = ex.Message; }

        if (Client is not null)
        {
            try { BuildCache = await Client.GetBuildCacheAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* cache size is a nice-to-have */ }
        }
        ResourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    public ObservableCollection<NetworkViewModel> Networks { get; } = [];

    public async Task RefreshNetworksAsync(CancellationToken ct)
    {
        if (Client is null || !IsOnline) return;
        try
        {
            var latest = await Client.ListNetworksAsync(ct);
            CollectionSync.ByKey(Networks, latest, n => n.Id, s => s.Id,
                s => new NetworkViewModel(this, s),
                (vm, s) => { if (!SameNetwork(vm.Summary, s)) vm.Summary = s; });
            ResourceError = null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { ResourceError = DockerEngineClient.Describe(ex); }

        UpdateUsage();
        ResourcesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Which containers use each image, volume and network (from the container list).</summary>
    private void UpdateUsage()
    {
        var byNetwork = Containers
            .SelectMany(c => (c.Summary.NetworkSettings?.Networks ?? []).Values
                .Select(a => (a.NetworkId, Label: string.IsNullOrEmpty(a.IpAddress) ? c.Name : $"{c.Name} ({a.IpAddress})")))
            .GroupBy(x => x.NetworkId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Label).Order().ToList());
        foreach (var net in Networks)
        {
            var users = byNetwork.GetValueOrDefault(net.Id) ?? [];
            if (!users.SequenceEqual(net.UsedBy)) net.UsedBy = users;
        }

        var byImage = Containers.GroupBy(c => c.Summary.ImageId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(c => c.Name).Order().ToList());
        foreach (var img in Images)
        {
            var users = byImage.GetValueOrDefault(img.Id) ?? [];
            if (!users.SequenceEqual(img.UsedBy)) img.UsedBy = users;
        }

        var byVolume = Containers
            .SelectMany(c => c.Summary.Mounts.Where(m => m.Type == "volume" && m.Name is not null).Select(m => (m.Name!, c.Name)))
            .GroupBy(x => x.Item1)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Item2).Distinct().Order().ToList());
        foreach (var vol in Volumes)
        {
            var users = byVolume.GetValueOrDefault(vol.Name) ?? [];
            if (!users.SequenceEqual(vol.UsedBy)) vol.UsedBy = users;
        }
    }

    // Records holding arrays/dictionaries compare by reference; compare the fields that change.
    private static bool SameContainer(ContainerSummary a, ContainerSummary b) =>
        a.State == b.State && a.Status == b.Status && a.Name == b.Name && a.Image == b.Image &&
        a.ImageId == b.ImageId && a.PortsText == b.PortsText &&
        a.Mounts.Select(m => m.Name).SequenceEqual(b.Mounts.Select(m => m.Name)) &&
        NetworkKey(a) == NetworkKey(b);

    private static string NetworkKey(ContainerSummary c) =>
        string.Join(";", (c.NetworkSettings?.Networks ?? []).Select(kv => $"{kv.Value.NetworkId}={kv.Value.IpAddress}").Order());

    private static bool SameNetwork(NetworkSummary a, NetworkSummary b) =>
        a.Name == b.Name && a.Driver == b.Driver && a.Internal == b.Internal && a.SubnetsText == b.SubnetsText;

    private static bool SameImage(ImageSummary a, ImageSummary b) =>
        a.Size == b.Size && (a.RepoTags ?? []).SequenceEqual(b.RepoTags ?? []);

    private static bool SameVolume(VolumeSummary a, VolumeSummary b) =>
        a.Driver == b.Driver && a.Mountpoint == b.Mountpoint;

    // ---- Live events --------------------------------------------------------

    private readonly CancellationTokenSource _eventsCts = new();
    private Task? _eventsLoop;
    private bool _containersDirty, _imagesDirty, _volumesDirty, _networksDirty;
    private bool _flushScheduled;

    /// <summary>True while subscribed to the engine's event stream; lists then update as things change.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateModeText))]
    public partial bool IsLive { get; set; }

    [ObservableProperty]
    public partial string? LastEventText { get; set; }

    public string UpdateModeText => IsLive ? "Live" : "Polling";

    /// <summary>Raised for every event that changed something, for the activity feed.</summary>
    public event EventHandler<DockerEvent>? EventReceived;

    private void EnsureEventsRunning()
    {
        if (_eventsLoop is null && Client is not null)
            _eventsLoop = RunEventsAsync(_eventsCts.Token);
    }

    /// <summary>
    /// Keeps one event subscription open for the life of the app, reconnecting with backoff.
    /// Runs on the UI thread (it awaits network I/O, so it doesn't block it).
    /// </summary>
    private async Task RunEventsAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        var everConnected = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await foreach (var evt in Client!.StreamEventsAsync(onConnected: () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                               {
                                   IsLive = true;
                                   // Anything that happened while disconnected was missed: reload everything once.
                                   if (everConnected) MarkDirty(DockerEventKind.Container, DockerEventKind.Image, DockerEventKind.Volume, DockerEventKind.Network);
                                   everConnected = true;
                               }), ct))
                {
                    backoff = TimeSpan.FromSeconds(2);
                    if (evt.Kind == DockerEventKind.Ignored) continue;
                    LastEventText = $"{evt.Type} {evt.Action}{(evt.Name is { } n ? $" · {n}" : "")}";
                    EventReceived?.Invoke(this, evt);
                    MarkDirty(evt.Kind);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Engine restarted, network blip, SSH dropped: fall through to retry.
            }

            IsLive = false;
            try { await Task.Delay(backoff, ct); }
            catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 30));
        }

        IsLive = false;
    }

    /// <summary>
    /// Events come in bursts (a compose stack starting sends dozens), so changes are
    /// collected for a moment and each affected list is reloaded once.
    /// </summary>
    private void MarkDirty(params DockerEventKind[] kinds)
    {
        foreach (var kind in kinds)
        {
            switch (kind)
            {
                case DockerEventKind.Container: _containersDirty = true; break;
                case DockerEventKind.Image: _imagesDirty = true; break;
                case DockerEventKind.Volume: _volumesDirty = true; break;
                case DockerEventKind.Network: _networksDirty = true; break;
            }
        }

        if (_flushScheduled) return;
        _flushScheduled = true;
        _ = FlushAsync();
    }

    private async Task FlushAsync()
    {
        try
        {
            await Task.Delay(250, _eventsCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _flushScheduled = false;
        }

        var ct = _eventsCts.Token;
        var (containers, images, volumes, networks) = (_containersDirty, _imagesDirty, _volumesDirty, _networksDirty);
        _containersDirty = _imagesDirty = _volumesDirty = _networksDirty = false;
        try
        {
            // Connecting a running container to a network changes its attachments without a container
            // event, so network changes reload the container list too. "Used by" columns are recomputed
            // from the container list, so a container change alone doesn't need the other lists reloaded.
            if (containers || networks) await RefreshContainersAsync(ct);
            // Images, volumes and networks are loaded at startup; skip any that never loaded (offline then).
            if (images && Images.Count > 0) await RefreshImagesAsync(ct);
            if (volumes && Volumes.Count > 0) await RefreshVolumesAsync(ct);
            if (networks && Networks.Count > 0) await RefreshNetworksAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _eventsCts.Cancel();
        Client?.Dispose();
    }
}
