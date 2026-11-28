using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>Raw <c>GET /containers/{id}/stats?stream=false</c> response (the parts we use).</summary>
public sealed record ContainerStatsResponse
{
    [JsonPropertyName("cpu_stats")] public CpuStats? CpuStats { get; init; }
    [JsonPropertyName("precpu_stats")] public CpuStats? PreCpuStats { get; init; }
    [JsonPropertyName("memory_stats")] public MemoryStats? MemoryStats { get; init; }
}

public sealed record CpuStats
{
    [JsonPropertyName("cpu_usage")] public CpuUsage? CpuUsage { get; init; }
    [JsonPropertyName("system_cpu_usage")] public ulong SystemCpuUsage { get; init; }
    [JsonPropertyName("online_cpus")] public uint OnlineCpus { get; init; }
}

public sealed record CpuUsage
{
    [JsonPropertyName("total_usage")] public ulong TotalUsage { get; init; }
    [JsonPropertyName("percpu_usage")] public ulong[]? PerCpuUsage { get; init; }
}

public sealed record MemoryStats
{
    [JsonPropertyName("usage")] public ulong Usage { get; init; }
    [JsonPropertyName("limit")] public ulong Limit { get; init; }
    [JsonPropertyName("stats")] public Dictionary<string, ulong>? Stats { get; init; }
}

/// <summary>CPU and memory for one container, computed the same way <c>docker stats</c> does.</summary>
public sealed record ContainerStatsSnapshot(double? CpuPercent, ulong MemoryUsage, ulong MemoryLimit)
{
    public double? MemoryPercent => MemoryLimit == 0 ? null : MemoryUsage * 100.0 / MemoryLimit;

    public static ContainerStatsSnapshot From(ContainerStatsResponse s)
    {
        return new ContainerStatsSnapshot(ComputeCpuPercent(s), MemoryUsed(s.MemoryStats), s.MemoryStats?.Limit ?? 0);
    }

    /// <summary>
    /// (container CPU delta / host CPU delta) × number of CPUs × 100, between the two samples
    /// the engine returns. So 200% = two full cores. Null if the engine gave no previous sample.
    /// </summary>
    private static double? ComputeCpuPercent(ContainerStatsResponse s)
    {
        if (s.CpuStats?.CpuUsage is not { } now || s.PreCpuStats?.CpuUsage is not { } before) return null;
        if (s.PreCpuStats.SystemCpuUsage == 0) return null;

        var cpuDelta = (double)now.TotalUsage - before.TotalUsage;
        var systemDelta = (double)s.CpuStats.SystemCpuUsage - s.PreCpuStats.SystemCpuUsage;
        if (systemDelta <= 0 || cpuDelta < 0) return 0;

        var cpus = s.CpuStats.OnlineCpus > 0 ? s.CpuStats.OnlineCpus : (uint)(now.PerCpuUsage?.Length ?? 1);
        return cpuDelta / systemDelta * cpus * 100.0;
    }

    /// <summary>Usage minus page cache ("inactive_file"), as the CLI reports it, for cgroup v1 and v2.</summary>
    private static ulong MemoryUsed(MemoryStats? m)
    {
        if (m is null) return 0;
        var cache = m.Stats?.GetValueOrDefault("total_inactive_file") is > 0 and var v1 ? v1
            : m.Stats?.GetValueOrDefault("inactive_file") ?? 0;
        return cache < m.Usage ? m.Usage - cache : m.Usage;
    }
}
