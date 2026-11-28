using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One entry from <c>GET /images/json</c>.</summary>
public sealed record ImageSummary
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("RepoTags")] public string[]? RepoTags { get; init; }
    [JsonPropertyName("RepoDigests")] public string[]? RepoDigests { get; init; }
    [JsonPropertyName("Created")] public long Created { get; init; }
    [JsonPropertyName("Size")] public long Size { get; init; }
    [JsonPropertyName("Labels")] public Dictionary<string, string>? Labels { get; init; }

    /// <summary>Real tags only; the API reports untagged images as <c>&lt;none&gt;:&lt;none&gt;</c>.</summary>
    public IReadOnlyList<string> Tags => (RepoTags ?? []).Where(t => t != "<none>:<none>").ToArray();

    public bool IsDangling => Tags.Count == 0;

    /// <summary>"nginx:alpine", or "repo@sha256:…" for digest-only images, or "&lt;none&gt;".</summary>
    public string DisplayName => Tags.Count > 0
        ? Tags[0]
        : RepoDigests is { Length: > 0 } d && d[0].Split('@') is [var repo, _] && repo != "<none>"
            ? $"{repo} (untagged)"
            : "<none>";

    /// <summary>"sha256:abc…" → "abc…" (12 chars), like <c>docker images</c>.</summary>
    public string ShortId => Id.StartsWith("sha256:", StringComparison.Ordinal) ? Id[7..Math.Min(Id.Length, 19)] : Id[..Math.Min(Id.Length, 12)];

    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(Created);
}

/// <summary>One entry from <c>GET /volumes</c>.</summary>
public sealed record VolumeSummary
{
    [JsonPropertyName("Name")] public string Name { get; init; } = "";
    [JsonPropertyName("Driver")] public string Driver { get; init; } = "";
    [JsonPropertyName("Mountpoint")] public string Mountpoint { get; init; } = "";
    [JsonPropertyName("CreatedAt")] public DateTimeOffset? CreatedAt { get; init; }
    [JsonPropertyName("Scope")] public string Scope { get; init; } = "";
    [JsonPropertyName("Labels")] public Dictionary<string, string>? Labels { get; init; }

    /// <summary>Anonymous volumes get a 64-hex-character random name.</summary>
    public bool IsAnonymous =>
        Name.Length == 64 && Name.All(char.IsAsciiHexDigitLower) ||
        Labels?.ContainsKey("com.docker.volume.anonymous") == true;

    public string DisplayName => IsAnonymous && Name.Length > 12 ? $"{Name[..12]}… (anonymous)" : Name;

    public string? ComposeProject => Labels?.GetValueOrDefault("com.docker.compose.project");
}

internal sealed record VolumeListResponse
{
    [JsonPropertyName("Volumes")] public VolumeSummary[]? Volumes { get; init; }
}

/// <summary>The part of <c>GET /system/df</c> that carries volume sizes.</summary>
internal sealed record SystemDfResponse
{
    [JsonPropertyName("Volumes")] public DfVolume[]? Volumes { get; init; }
}

internal sealed record DfVolume
{
    [JsonPropertyName("Name")] public string Name { get; init; } = "";
    [JsonPropertyName("UsageData")] public DfUsage? UsageData { get; init; }
}

internal sealed record DfUsage
{
    /// <summary>-1 when the engine couldn't compute it.</summary>
    [JsonPropertyName("Size")] public long Size { get; init; }
}

/// <summary>Result of <c>POST /images/prune</c> or <c>POST /volumes/prune</c>.</summary>
public sealed record PruneResult
{
    [JsonPropertyName("ImagesDeleted")] public System.Text.Json.JsonElement[]? ImagesDeleted { get; init; }
    [JsonPropertyName("VolumesDeleted")] public string[]? VolumesDeleted { get; init; }
    [JsonPropertyName("SpaceReclaimed")] public long SpaceReclaimed { get; init; }

    public int Count => ImagesDeleted?.Length ?? VolumesDeleted?.Length ?? 0;
}

/// <summary>One line of the <c>POST /images/create</c> progress stream.</summary>
public sealed record PullProgress
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("status")] public string? Status { get; init; }
    [JsonPropertyName("progress")] public string? Progress { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }
    [JsonPropertyName("errorDetail")] public PullErrorDetail? ErrorDetail { get; init; }
}

public sealed record PullErrorDetail
{
    [JsonPropertyName("message")] public string? Message { get; init; }
}
