using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One entry from <c>GET /containers/json</c>.</summary>
public sealed record ContainerSummary
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("Names")] public string[] Names { get; init; } = [];
    [JsonPropertyName("Image")] public string Image { get; init; } = "";
    [JsonPropertyName("ImageID")] public string ImageId { get; init; } = "";
    [JsonPropertyName("Mounts")] public ContainerMount[] Mounts { get; init; } = [];
    [JsonPropertyName("NetworkSettings")] public ContainerNetworkSettings? NetworkSettings { get; init; }
    [JsonPropertyName("State")] public string State { get; init; } = "";
    [JsonPropertyName("Status")] public string Status { get; init; } = "";
    [JsonPropertyName("Created")] public long Created { get; init; }
    [JsonPropertyName("Ports")] public ContainerPort[] Ports { get; init; } = [];
    [JsonPropertyName("Labels")] public Dictionary<string, string>? Labels { get; init; }

    /// <summary>Primary name without the leading slash the API adds.</summary>
    public string Name => Names.Length == 0 ? ShortId : Names[0].TrimStart('/');

    public string ShortId => Id.Length > 12 ? Id[..12] : Id;

    public bool IsRunning => State is "running" or "restarting";

    public string? ComposeProject => Labels?.GetValueOrDefault("com.docker.compose.project");

    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(Created);

    /// <summary>"0.0.0.0:8080->80/tcp, 443/tcp", with IPv4/IPv6 duplicates collapsed.</summary>
    public string PortsText => string.Join(", ", Ports
        .Select(p => p.PublicPort is > 0
            ? $"{p.PublicPort}->{p.PrivatePort}/{p.Type}"
            : $"{p.PrivatePort}/{p.Type}")
        .Distinct()
        .OrderBy(s => s, StringComparer.Ordinal));
}

public sealed record ContainerPort
{
    [JsonPropertyName("IP")] public string? Ip { get; init; }
    [JsonPropertyName("PrivatePort")] public int PrivatePort { get; init; }
    [JsonPropertyName("PublicPort")] public int? PublicPort { get; init; }
    [JsonPropertyName("Type")] public string Type { get; init; } = "tcp";
}

public sealed record ContainerMount
{
    [JsonPropertyName("Type")] public string Type { get; init; } = "";
    /// <summary>Volume name, for <c>Type == "volume"</c>.</summary>
    [JsonPropertyName("Name")] public string? Name { get; init; }
    [JsonPropertyName("Source")] public string? Source { get; init; }
    [JsonPropertyName("Destination")] public string Destination { get; init; } = "";
}

public enum LogStream { StdOut, StdErr }

public sealed record LogLine(LogStream Stream, string Text)
{
    public bool IsStdErr => Stream == LogStream.StdErr;
}

/// <summary>An error response from the Engine API: <c>{"message": "..."}</c>.</summary>
public sealed class DockerApiException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record ErrorResponse([property: JsonPropertyName("message")] string? Message);
