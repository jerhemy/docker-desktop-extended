using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>Summary of an engine from <c>GET /info</c>.</summary>
public sealed record EngineInfo(
    [property: JsonPropertyName("ServerVersion")] string ServerVersion,
    [property: JsonPropertyName("OperatingSystem")] string OperatingSystem,
    [property: JsonPropertyName("Architecture")] string Architecture,
    [property: JsonPropertyName("Containers")] int Containers,
    [property: JsonPropertyName("ContainersRunning")] int ContainersRunning,
    [property: JsonPropertyName("ContainersStopped")] int ContainersStopped,
    [property: JsonPropertyName("Images")] int Images,
    [property: JsonPropertyName("NCPU")] int Cpus,
    [property: JsonPropertyName("MemTotal")] long MemoryBytes,
    // Unique per engine: two contexts with the same ID point at the same daemon.
    [property: JsonPropertyName("ID")] string? EngineId = null);

/// <summary>Source-generated JSON: no reflection, so the app can be trimmed / AOT-published.</summary>
[JsonSerializable(typeof(EngineInfo))]
[JsonSerializable(typeof(ContainerSummary[]))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(ImageSummary[]))]
[JsonSerializable(typeof(VolumeListResponse))]
[JsonSerializable(typeof(SystemDfResponse))]
[JsonSerializable(typeof(PruneResult))]
[JsonSerializable(typeof(PullProgress))]
[JsonSerializable(typeof(ContainerStatsResponse))]
[JsonSerializable(typeof(ExecCreateRequest))]
[JsonSerializable(typeof(ExecCreateResponse))]
[JsonSerializable(typeof(ExecStartRequest))]
[JsonSerializable(typeof(ExecInspect))]
[JsonSerializable(typeof(DockerEvent))]
[JsonSerializable(typeof(NetworkSummary[]))]
[JsonSerializable(typeof(ImageHistoryItem[]))]
[JsonSerializable(typeof(BuildCacheDfResponse))]
[JsonSerializable(typeof(BuildPruneResponse))]
[JsonSerializable(typeof(ImageInspect))]
[JsonSerializable(typeof(NetworkCreateRequest))]
[JsonSerializable(typeof(NetworkCreateResponse))]
[JsonSerializable(typeof(NetworkPruneResponse))]
internal sealed partial class EngineJsonContext : JsonSerializerContext;

public sealed record HealthResult(bool IsOnline, EngineInfo? Info, string? Error, TimeSpan Latency);

/// <summary>
/// A thin Docker Engine API client bound to one context. One instance per context,
/// kept alive for the lifetime of the app so connections are reused.
/// </summary>
public sealed class DockerEngineClient : IDisposable
{
    private readonly HttpMessageHandler _handler;
    private readonly HttpClient _http;      // normal request/response calls
    private readonly HttpClient _streaming; // long-lived streams (logs), no overall timeout

    public DockerEngineClient(DockerEndpoint endpoint)
    {
        var (handler, baseAddress) = DockerTransport.Create(endpoint);
        _handler = handler;
        _http = new HttpClient(handler, disposeHandler: false) { BaseAddress = baseAddress, Timeout = TimeSpan.FromSeconds(30) };
        _streaming = new HttpClient(handler, disposeHandler: false) { BaseAddress = baseAddress, Timeout = Timeout.InfiniteTimeSpan };
    }

    // ---- Engine -------------------------------------------------------------

    public async Task<EngineInfo> GetInfoAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("info", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.EngineInfo, ct).ConfigureAwait(false)
               ?? throw new InvalidDataException("Engine returned an empty /info response.");
    }

    /// <summary>Never throws: a dead host is a normal state for this app, not an exception.</summary>
    public async Task<HealthResult> CheckHealthAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var info = await GetInfoAsync(ct).ConfigureAwait(false);
            return new HealthResult(true, info, null, sw.Elapsed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new HealthResult(false, null, Describe(ex), sw.Elapsed);
        }
    }

    // ---- Containers ---------------------------------------------------------

    public async Task<IReadOnlyList<ContainerSummary>> ListContainersAsync(bool all = true, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"containers/json?all={(all ? "true" : "false")}", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ContainerSummaryArray, ct).ConfigureAwait(false)
               ?? [];
    }

    public Task StartContainerAsync(string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"containers/{Uri.EscapeDataString(id)}/start", ct);

    /// <param name="timeoutSeconds">Grace period before the engine sends SIGKILL.</param>
    public Task StopContainerAsync(string id, int timeoutSeconds = 10, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"containers/{Uri.EscapeDataString(id)}/stop?t={timeoutSeconds}", ct);

    public Task RestartContainerAsync(string id, int timeoutSeconds = 10, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"containers/{Uri.EscapeDataString(id)}/restart?t={timeoutSeconds}", ct);

    public Task RemoveContainerAsync(string id, bool force = false, bool removeVolumes = false, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete,
            $"containers/{Uri.EscapeDataString(id)}?force={(force ? "true" : "false")}&v={(removeVolumes ? "true" : "false")}", ct);

    /// <summary>
    /// Streams a container's logs as lines. With <paramref name="follow"/> the sequence
    /// stays open until the container stops or <paramref name="ct"/> is cancelled.
    /// </summary>
    /// <param name="timestamps">Prefix each line with the engine's RFC 3339 timestamp (split off with
    /// <see cref="LogStreamReader.SplitTimestamp"/>); used to interleave several containers by time.</param>
    public async IAsyncEnumerable<LogLine> StreamLogsAsync(
        string id, int tail = 500, bool follow = true,
        [EnumeratorCancellation] CancellationToken ct = default, bool timestamps = false)
    {
        var url = $"containers/{Uri.EscapeDataString(id)}/logs?stdout=true&stderr=true" +
                  $"&follow={(follow ? "true" : "false")}&tail={(tail < 0 ? "all" : tail.ToString())}" +
                  (timestamps ? "&timestamps=true" : "");

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        // API 1.42+ says which framing it uses; older engines always multiplex unless the container has a TTY.
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var multiplexed = mediaType != "application/vnd.docker.raw-stream";

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var line in LogStreamReader.ReadLinesAsync(stream, multiplexed, ct).ConfigureAwait(false))
            yield return line;
    }

    /// <summary>
    /// One stats sample. Without <c>one-shot</c>, the engine waits ~1 s to collect a second
    /// CPU sample so the response carries both, which is what CPU % needs.
    /// </summary>
    public async Task<ContainerStatsSnapshot> GetStatsAsync(string id, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"containers/{Uri.EscapeDataString(id)}/stats?stream=false", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var raw = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ContainerStatsResponse, ct).ConfigureAwait(false)
                  ?? throw new InvalidDataException("Engine returned an empty stats response.");
        return ContainerStatsSnapshot.From(raw);
    }

    // ---- Events -------------------------------------------------------------

    /// <summary>
    /// Follows the engine's event stream (container, image and volume changes) until
    /// cancelled or the connection drops. <paramref name="onConnected"/> runs once the
    /// engine has accepted the subscription, before the first event.
    /// </summary>
    public async IAsyncEnumerable<DockerEvent> StreamEventsAsync(
        Action? onConnected = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var filters = Uri.EscapeDataString("""{"type":["container","image","volume","network"]}""");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"events?filters={filters}");
        using var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        onConnected?.Invoke();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var evt in DockerEventReader.ReadAsync(stream, ct).ConfigureAwait(false))
            yield return evt;
    }

    // ---- Exec (interactive shell) -------------------------------------------

    /// <summary>Creates (but doesn't start) an exec instance with a TTY, like <c>docker exec -it</c>.</summary>
    public async Task<string> CreateExecAsync(string containerId, string[] cmd, int cols, int rows, CancellationToken ct = default)
    {
        var body = new ExecCreateRequest
        {
            AttachStdin = true,
            AttachStdout = true,
            AttachStderr = true,
            Tty = true,
            Cmd = cmd,
            Env = ["TERM=xterm-256color", "COLORTERM=truecolor"],
            ConsoleSize = [rows, cols],
        };
        using var response = await _http.PostAsJsonAsync($"containers/{Uri.EscapeDataString(containerId)}/exec",
            body, EngineJsonContext.Default.ExecCreateRequest, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var created = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ExecCreateResponse, ct).ConfigureAwait(false);
        return created?.Id is { Length: > 0 } id ? id : throw new InvalidDataException("Engine returned no exec ID.");
    }

    /// <summary>
    /// Starts an exec instance and returns the raw two-way stream: bytes written go to the
    /// process's stdin, bytes read are its TTY output. The engine "hijacks" the HTTP
    /// connection for this (101 Switching Protocols), so the stream is the connection itself.
    /// </summary>
    public async Task<Stream> StartExecAsync(string execId, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"exec/{Uri.EscapeDataString(execId)}/start")
        {
            Content = JsonContent.Create(new ExecStartRequest { Detach = false, Tty = true }, EngineJsonContext.Default.ExecStartRequest),
        };
        request.Headers.Connection.Add("Upgrade");
        request.Headers.Upgrade.Add(new System.Net.Http.Headers.ProductHeaderValue("tcp"));

        var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            if (response.StatusCode != HttpStatusCode.SwitchingProtocols && !response.IsSuccessStatusCode)
                await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            if (!stream.CanWrite)
                throw new NotSupportedException("The engine connection did not upgrade to a writable stream.");
            return new OwningStream(stream, response, request);
        }
        catch
        {
            response.Dispose();
            request.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs a command in the container without a TTY and collects its output, like
    /// <c>docker exec c cmd</c>. Needs the container to be running.
    /// </summary>
    public async Task<ExecResult> RunExecAsync(string containerId, string[] cmd, CancellationToken ct = default)
    {
        var body = new ExecCreateRequest { AttachStdout = true, AttachStderr = true, Tty = false, Cmd = cmd };
        string execId;
        using (var created = await _http.PostAsJsonAsync($"containers/{Uri.EscapeDataString(containerId)}/exec",
                   body, EngineJsonContext.Default.ExecCreateRequest, ct).ConfigureAwait(false))
        {
            await EnsureSuccessAsync(created, ct).ConfigureAwait(false);
            execId = (await created.Content.ReadFromJsonAsync(EngineJsonContext.Default.ExecCreateResponse, ct).ConfigureAwait(false))?.Id
                     ?? throw new InvalidDataException("Engine returned no exec ID.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"exec/{Uri.EscapeDataString(execId)}/start")
        {
            Content = JsonContent.Create(new ExecStartRequest { Detach = false, Tty = false }, EngineJsonContext.Default.ExecStartRequest),
        };
        using var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        var stdout = new System.Text.StringBuilder();
        var stderr = new System.Text.StringBuilder();
        await using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        {
            // Without a TTY the output is multiplexed (stdout/stderr frames), same as container logs.
            await foreach (var line in LogStreamReader.ReadLinesAsync(stream, multiplexed: true, ct).ConfigureAwait(false))
                (line.IsStdErr ? stderr : stdout).Append(line.Text).Append('\n');
        }

        // The exit code can lag the end of the stream slightly.
        for (var i = 0; i < 20; i++)
        {
            var inspect = await InspectExecAsync(execId, ct).ConfigureAwait(false);
            if (!inspect.Running) return new ExecResult(inspect.ExitCode ?? 0, stdout.ToString(), stderr.ToString());
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return new ExecResult(-1, stdout.ToString(), stderr.ToString());
    }

    // ---- Archive (file copy in / out) ---------------------------------------

    /// <summary>A tar of <paramref name="path"/> (a file, or a directory with its contents), like <c>docker cp c:path -</c>.</summary>
    public async Task<Stream> GetArchiveAsync(string containerId, string path, CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"containers/{Uri.EscapeDataString(containerId)}/archive?path={Uri.EscapeDataString(path)}");
        var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
            return new OwningStream(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), response, request);
        }
        catch
        {
            response.Dispose();
            request.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Extracts a tar into the directory <paramref name="directory"/> in the container, like <c>docker cp - c:dir</c>.
    /// With <paramref name="keepOwnership"/>, the tar entries' uid/gid are applied; otherwise files belong to root.
    /// </summary>
    public async Task PutArchiveAsync(string containerId, string directory, Stream tar, bool keepOwnership, CancellationToken ct = default)
    {
        using var content = new StreamContent(tar);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-tar");
        var url = $"containers/{Uri.EscapeDataString(containerId)}/archive?path={Uri.EscapeDataString(directory)}" +
                  (keepOwnership ? "&copyUIDGID=true" : "");
        using var response = await _streaming.PutAsync(url, content, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
    }

    public Task ResizeExecAsync(string execId, int cols, int rows, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"exec/{Uri.EscapeDataString(execId)}/resize?h={rows}&w={cols}", ct);

    public async Task<ExecInspect> InspectExecAsync(string execId, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"exec/{Uri.EscapeDataString(execId)}/json", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ExecInspect, ct).ConfigureAwait(false)
               ?? throw new InvalidDataException("Engine returned an empty exec inspect response.");
    }

    // ---- Images -------------------------------------------------------------

    public async Task<IReadOnlyList<ImageSummary>> ListImagesAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("images/json", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ImageSummaryArray, ct).ConfigureAwait(false)
               ?? [];
    }

    /// <summary>The image's layers, newest first (as <c>docker history</c> shows them).</summary>
    public async Task<IReadOnlyList<ImageHistoryItem>> GetImageHistoryAsync(string idOrName, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"images/{Uri.EscapeDataString(idOrName)}/history", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ImageHistoryItemArray, ct).ConfigureAwait(false)
               ?? [];
    }

    public async Task<ImageInspect> InspectImageAsync(string idOrName, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"images/{Uri.EscapeDataString(idOrName)}/json", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.ImageInspect, ct).ConfigureAwait(false)
               ?? throw new InvalidDataException("Engine returned an empty image inspect response.");
    }

    /// <param name="force">Also untag an image that has several tags / is referenced by stopped containers.</param>
    public Task RemoveImageAsync(string id, bool force = false, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"images/{Uri.EscapeDataString(id)}?force={(force ? "true" : "false")}", ct);

    /// <summary>Removes dangling (untagged, unused) images, like <c>docker image prune</c>.</summary>
    public Task<PruneResult> PruneImagesAsync(CancellationToken ct = default) =>
        PostForJsonAsync("images/prune", EngineJsonContext.Default.PruneResult, ct);

    /// <summary>
    /// Pulls an image, yielding the engine's progress messages. Public registries only for now:
    /// private-registry credentials (X-Registry-Auth) aren't sent yet.
    /// </summary>
    public async IAsyncEnumerable<PullProgress> PullImageAsync(
        string reference, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var (image, tag) = Formatting.SplitImageReference(reference);
        var url = $"images/create?fromImage={Uri.EscapeDataString(image)}" +
                  (tag is null ? "" : $"&tag={Uri.EscapeDataString(tag)}");

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        using var response = await _streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var p in ReadPullProgressAsync(stream, ct).ConfigureAwait(false))
            yield return p;
    }

    /// <summary>
    /// Parses the newline-delimited JSON progress stream. A failed pull still returns HTTP 200;
    /// the failure arrives as an <c>error</c> message in the stream, which is thrown here.
    /// </summary>
    public static async IAsyncEnumerable<PullProgress> ReadPullProgressAsync(
        Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var progress = JsonSerializer.Deserialize(line, EngineJsonContext.Default.PullProgress);
            if (progress is null) continue;
            if (progress.Error is not null || progress.ErrorDetail?.Message is not null)
                throw new DockerApiException(500, progress.ErrorDetail?.Message ?? progress.Error!);
            yield return progress;
        }
    }

    // ---- Volumes ------------------------------------------------------------

    public async Task<IReadOnlyList<VolumeSummary>> ListVolumesAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("volumes", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var list = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.VolumeListResponse, ct).ConfigureAwait(false);
        return list?.Volumes ?? [];
    }

    /// <summary>
    /// Volume name → size in bytes, from <c>/system/df</c>. The engine has to walk every
    /// volume's files for this, so it's slow on big hosts: call it on demand, not on every poll.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, long>> GetVolumeSizesAsync(CancellationToken ct = default)
    {
        using var response = await _streaming.GetAsync("system/df?type=volume", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var df = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.SystemDfResponse, ct).ConfigureAwait(false);
        return (df?.Volumes ?? []).ToDictionary(v => v.Name, v => v.UsageData?.Size ?? -1);
    }

    public Task RemoveVolumeAsync(string name, bool force = false, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"volumes/{Uri.EscapeDataString(name)}?force={(force ? "true" : "false")}", ct);

    /// <summary>
    /// Removes unused volumes. Engines on API 1.42+ only prune anonymous volumes unless
    /// <paramref name="includeNamed"/> is set (the CLI's <c>--all</c>).
    /// </summary>
    public Task<PruneResult> PruneVolumesAsync(bool includeNamed = false, CancellationToken ct = default) =>
        PostForJsonAsync(includeNamed
            ? $"volumes/prune?filters={Uri.EscapeDataString("""{"all":["true"]}""")}"
            : "volumes/prune",
            EngineJsonContext.Default.PruneResult, ct);

    // ---- Build cache --------------------------------------------------------

    /// <summary>Build cache size (the engine walks the cache for this; call on demand, not per poll).</summary>
    public async Task<BuildCacheSummary> GetBuildCacheAsync(CancellationToken ct = default)
    {
        using var response = await _streaming.GetAsync("system/df?type=build-cache", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var df = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.BuildCacheDfResponse, ct).ConfigureAwait(false);
        return BuildCacheSummary.From(df?.BuildCache ?? []);
    }

    /// <summary>Removes unused build cache, like <c>docker builder prune</c>.</summary>
    public async Task<(int Removed, long Reclaimed)> PruneBuildCacheAsync(CancellationToken ct = default)
    {
        using var response = await _streaming.PostAsync("build/prune", null, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var r = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.BuildPruneResponse, ct).ConfigureAwait(false);
        return (r?.CachesDeleted?.Length ?? 0, r?.SpaceReclaimed ?? 0);
    }

    // ---- Networks -----------------------------------------------------------

    public async Task<IReadOnlyList<NetworkSummary>> ListNetworksAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("networks", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.NetworkSummaryArray, ct).ConfigureAwait(false)
               ?? [];
    }

    /// <returns>The new network's ID and any warning the engine attached.</returns>
    public async Task<(string Id, string? Warning)> CreateNetworkAsync(NetworkCreateSpec spec, CancellationToken ct = default)
    {
        var body = new NetworkCreateRequest
        {
            Name = spec.Name,
            Driver = spec.Driver,
            Internal = spec.Internal,
            Attachable = spec.Attachable,
            IPAM = spec.Subnet is { Length: > 0 }
                ? new NetworkIpam { Driver = "default", Config = [new NetworkIpamConfig { Subnet = spec.Subnet, Gateway = spec.Gateway is { Length: > 0 } g ? g : null }] }
                : null,
        };
        using var response = await _http.PostAsJsonAsync("networks/create", body, EngineJsonContext.Default.NetworkCreateRequest, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var created = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.NetworkCreateResponse, ct).ConfigureAwait(false);
        return (created?.Id ?? "", string.IsNullOrWhiteSpace(created?.Warning) ? null : created!.Warning);
    }

    /// <summary>The engine refuses while any container (even stopped) is connected.</summary>
    public Task RemoveNetworkAsync(string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"networks/{Uri.EscapeDataString(id)}", ct);

    /// <summary>Removes networks no container uses, like <c>docker network prune</c>. Built-in networks are never pruned.</summary>
    public async Task<IReadOnlyList<string>> PruneNetworksAsync(CancellationToken ct = default)
    {
        using var response = await _streaming.PostAsync("networks/prune", null, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        var result = await response.Content.ReadFromJsonAsync(EngineJsonContext.Default.NetworkPruneResponse, ct).ConfigureAwait(false);
        return result?.NetworksDeleted ?? [];
    }

    // ---- Plumbing -----------------------------------------------------------

    private async Task<T> PostForJsonAsync<T>(string url, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
    {
        // Prune can take a while on a big host; use the client without the 30 s cap.
        using var response = await _streaming.PostAsync(url, null, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false)
               ?? throw new InvalidDataException($"Engine returned an empty response for {url}.");
    }

    public void Dispose()
    {
        _http.Dispose();
        _streaming.Dispose();
        _handler.Dispose();
    }

    private async Task SendAsync(HttpMethod method, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        // 304 Not Modified = already started / already stopped: not an error for a UI button.
        if (response.StatusCode == HttpStatusCode.NotModified) return;
        await EnsureSuccessAsync(response, ct).ConfigureAwait(false);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;

        string? message = null;
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            message = JsonSerializer.Deserialize(body, EngineJsonContext.Default.ErrorResponse)?.Message ?? body;
        }
        catch (JsonException)
        {
            // Non-JSON error body; fall back to the status line.
        }

        throw new DockerApiException((int)response.StatusCode,
            string.IsNullOrWhiteSpace(message) ? $"{(int)response.StatusCode} {response.ReasonPhrase}" : message.Trim());
    }

    /// <summary>HttpClient wraps transport failures several layers deep; surface the useful one.</summary>
    public static string Describe(Exception ex)
    {
        if (ex is DockerApiException) return ex.Message;
        if (ex is TaskCanceledException) return "Timed out waiting for the engine.";
        var inner = ex;
        while (inner.InnerException is not null) inner = inner.InnerException;
        return inner is TimeoutException ? "Timed out connecting to the engine." : inner.Message;
    }
}
