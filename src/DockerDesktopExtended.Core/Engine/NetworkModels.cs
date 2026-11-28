using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One entry from <c>GET /networks</c>.</summary>
public sealed record NetworkSummary
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("Name")] public string Name { get; init; } = "";
    [JsonPropertyName("Driver")] public string Driver { get; init; } = "";
    [JsonPropertyName("Scope")] public string Scope { get; init; } = "";
    [JsonPropertyName("Created")] public DateTimeOffset? Created { get; init; }
    [JsonPropertyName("Internal")] public bool Internal { get; init; }
    [JsonPropertyName("Attachable")] public bool Attachable { get; init; }
    [JsonPropertyName("Ingress")] public bool Ingress { get; init; }
    [JsonPropertyName("EnableIPv6")] public bool EnableIPv6 { get; init; }
    [JsonPropertyName("IPAM")] public NetworkIpam? Ipam { get; init; }
    [JsonPropertyName("Labels")] public Dictionary<string, string>? Labels { get; init; }

    /// <summary>Networks every engine creates itself; the engine refuses to remove them.</summary>
    public bool IsBuiltIn => Name is "bridge" or "host" or "none" || Ingress || Name == "docker_gwbridge";

    public string? ComposeProject => Labels?.GetValueOrDefault("com.docker.compose.project");

    public string ShortId => Id.Length > 12 ? Id[..12] : Id;

    /// <summary>"172.18.0.0/16 via 172.18.0.1", one per IPAM config, IPv4 first.</summary>
    public string SubnetsText => string.Join(", ", (Ipam?.Config ?? [])
        .Where(c => !string.IsNullOrEmpty(c.Subnet))
        .OrderBy(c => c.Subnet!.Contains(':'))
        .Select(c => string.IsNullOrEmpty(c.Gateway) ? c.Subnet! : $"{c.Subnet} via {c.Gateway}"));
}

public sealed record NetworkIpam
{
    [JsonPropertyName("Driver")] public string? Driver { get; init; }
    [JsonPropertyName("Config")] public NetworkIpamConfig[]? Config { get; init; }
}

public sealed record NetworkIpamConfig
{
    [JsonPropertyName("Subnet")] public string? Subnet { get; init; }
    [JsonPropertyName("Gateway")] public string? Gateway { get; init; }
}

/// <summary>A container's attachment to one network, from the container list.</summary>
public sealed record ContainerNetworkAttachment
{
    [JsonPropertyName("NetworkID")] public string NetworkId { get; init; } = "";
    [JsonPropertyName("IPAddress")] public string? IpAddress { get; init; }
}

public sealed record ContainerNetworkSettings
{
    [JsonPropertyName("Networks")] public Dictionary<string, ContainerNetworkAttachment>? Networks { get; init; }
}

/// <summary>What to create; <c>docker network create</c> with the common options.</summary>
public sealed record NetworkCreateSpec(string Name, string Driver = "bridge", string? Subnet = null, string? Gateway = null, bool Internal = false, bool Attachable = false);

internal sealed record NetworkCreateRequest
{
    public string Name { get; init; } = "";
    public string Driver { get; init; } = "bridge";
    public bool Internal { get; init; }
    public bool Attachable { get; init; }
    public bool CheckDuplicate { get; init; } = true;
    public NetworkIpam? IPAM { get; init; }
}

internal sealed record NetworkCreateResponse
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("Warning")] public string? Warning { get; init; }
}

internal sealed record NetworkPruneResponse
{
    [JsonPropertyName("NetworksDeleted")] public string[]? NetworksDeleted { get; init; }
}
