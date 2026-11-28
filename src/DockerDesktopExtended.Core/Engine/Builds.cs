using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One line of <c>docker buildx history ls --format json</c>.</summary>
public sealed record BuildRecord
{
    [JsonPropertyName("ref")] public string Ref { get; init; } = "";
    [JsonPropertyName("name")] public string Name { get; init; } = "";
    /// <summary>"Completed", "Running", "Error" or "Canceled".</summary>
    [JsonPropertyName("status")] public string Status { get; init; } = "";
    [JsonPropertyName("created_at")] public DateTimeOffset? CreatedAt { get; init; }
    [JsonPropertyName("completed_at")] public DateTimeOffset? CompletedAt { get; init; }
    [JsonPropertyName("total_steps")] public int TotalSteps { get; init; }
    [JsonPropertyName("completed_steps")] public int CompletedSteps { get; init; }
    [JsonPropertyName("cached_steps")] public int CachedSteps { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }

    public TimeSpan? Duration => CreatedAt is { } s && CompletedAt is { } e && e >= s ? e - s : null;

    /// <summary>The short build ID (last segment of the ref), as <c>buildx history</c> commands accept.</summary>
    public string Id => Ref.Contains('/') ? Ref[(Ref.LastIndexOf('/') + 1)..] : Ref;

    public static string FormatDuration(TimeSpan d) =>
        d.TotalSeconds < 60 ? $"{d.TotalSeconds:0.0}s"
        : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes}m {d.Seconds:00}s"
        : $"{(int)d.TotalHours}h {d.Minutes:00}m";
}

[JsonSerializable(typeof(BuildRecord))]
internal sealed partial class BuildJsonContext : JsonSerializerContext;

/// <summary>
/// Build history lives in BuildKit, not in the Engine API, so it comes from the docker CLI's
/// buildx plugin (<c>docker --context X buildx history …</c>), run without a shell.
/// </summary>
public sealed class BuildHistoryCli(string configDirectory, string dockerExecutable = "docker")
{
    /// <summary>Newest first, as buildx lists them.</summary>
    public async Task<IReadOnlyList<BuildRecord>> ListAsync(string context, CancellationToken ct = default)
    {
        var (stdout, _) = await RunAsync(context, ["buildx", "history", "ls", "--format", "json"], ct).ConfigureAwait(false);
        return Parse(stdout);
    }

    /// <summary>
    /// The build's progress output, as <c>docker buildx history logs</c> prints it. buildx writes
    /// progress to stderr (as it does during a build), so take whichever stream has the text.
    /// </summary>
    public async Task<string> LogsAsync(string context, string buildId, CancellationToken ct = default)
    {
        var (stdout, stderr) = await RunAsync(context, ["buildx", "history", "logs", "--progress", "plain", buildId], ct).ConfigureAwait(false);
        return stdout.Trim().Length > 0 ? stdout : stderr;
    }

    /// <summary>Deletes build records (and their stored logs and traces) from the builder's history.</summary>
    public async Task RemoveAsync(string context, IEnumerable<string> buildIds, CancellationToken ct = default)
    {
        var ids = buildIds.Where(id => id.Length > 0).Distinct().ToList();
        if (ids.Count == 0) return;
        await RunAsync(context, ["buildx", "history", "rm", .. ids], ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<BuildRecord> Parse(string jsonLines)
    {
        var list = new List<BuildRecord>();
        foreach (var line in jsonLines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                if (JsonSerializer.Deserialize(line, BuildJsonContext.Default.BuildRecord) is { } r) list.Add(r);
            }
            catch (JsonException)
            {
                // Skip a line from a newer/older buildx we can't read rather than lose the rest.
            }
        }
        return list;
    }

    private async Task<(string StdOut, string StdErr)> RunAsync(string context, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(dockerExecutable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--context");
        psi.ArgumentList.Add(context);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["DOCKER_CONFIG"] = configDirectory;

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start docker.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("The docker CLI wasn't found on PATH. It's needed for build history.", ex);
        }

        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                throw;
            }
            var errText = await stderr.ConfigureAwait(false);
            var err = errText.Trim();
            var output = await stdout.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                if (err.Contains("unknown command", StringComparison.OrdinalIgnoreCase) || err.Contains("is not a docker command", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("This docker CLI's buildx plugin has no build history (needs buildx 0.23 or newer).");
                throw new InvalidOperationException(string.IsNullOrEmpty(err) ? $"docker buildx failed (exit {process.ExitCode})." : err.Replace("ERROR: ", ""));
            }
            return (output, errText);
        }
    }
}

/// <summary>One build-cache record from <c>GET /system/df?type=build-cache</c>.</summary>
public sealed record BuildCacheEntry
{
    [JsonPropertyName("ID")] public string Id { get; init; } = "";
    [JsonPropertyName("Type")] public string Type { get; init; } = "";
    [JsonPropertyName("Size")] public long Size { get; init; }
    [JsonPropertyName("InUse")] public bool InUse { get; init; }
    [JsonPropertyName("Shared")] public bool Shared { get; init; }
    [JsonPropertyName("LastUsedAt")] public DateTimeOffset? LastUsedAt { get; init; }
}

public sealed record BuildCacheSummary(int Count, long Size, long Reclaimable)
{
    /// <summary>Like <c>docker system df</c>: cache that's neither in use nor shared can be reclaimed.</summary>
    public static BuildCacheSummary From(IEnumerable<BuildCacheEntry> entries)
    {
        var list = entries.ToList();
        return new BuildCacheSummary(list.Count, list.Sum(e => e.Size), list.Where(e => !e.InUse && !e.Shared).Sum(e => e.Size));
    }
}

internal sealed record BuildCacheDfResponse
{
    [JsonPropertyName("BuildCache")] public BuildCacheEntry[]? BuildCache { get; init; }
}

internal sealed record BuildPruneResponse
{
    [JsonPropertyName("CachesDeleted")] public string[]? CachesDeleted { get; init; }
    [JsonPropertyName("SpaceReclaimed")] public long SpaceReclaimed { get; init; }
}
