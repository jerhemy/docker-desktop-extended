namespace DockerDesktopExtended.Core.Contexts;

/// <summary>A single Docker context as the CLI sees it.</summary>
public sealed record DockerContextInfo(
    string Name,
    string Description,
    DockerEndpoint Endpoint,
    bool IsCurrent)
{
    public const string DefaultName = "default";

    public bool IsDefault => Name == DefaultName;
}
