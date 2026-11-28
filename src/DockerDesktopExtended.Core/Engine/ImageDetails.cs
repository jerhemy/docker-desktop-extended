using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One entry from <c>GET /images/{name}/history</c> (newest first from the engine).</summary>
public sealed record ImageHistoryItem
{
    /// <summary>The layer's image ID, or "&lt;missing&gt;" for layers built elsewhere (normal for pulled images).</summary>
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("Created")] public long Created { get; init; }
    [JsonPropertyName("CreatedBy")] public string CreatedBy { get; init; } = "";
    [JsonPropertyName("Tags")] public string[]? Tags { get; init; }
    [JsonPropertyName("Size")] public long Size { get; init; }
    [JsonPropertyName("Comment")] public string Comment { get; init; } = "";

    public DateTimeOffset CreatedAt => DateTimeOffset.FromUnixTimeSeconds(Created);

    /// <summary>Metadata-only steps (ENV, CMD, LABEL, …) add no filesystem data.</summary>
    public bool IsEmpty => Size == 0;

    /// <summary>The Dockerfile-style instruction, without the shell wrapper the engine records.</summary>
    public string Instruction => ImageHistory.CleanInstruction(CreatedBy);
}

/// <summary>The parts of <c>GET /images/{name}/json</c> the layers window shows.</summary>
public sealed record ImageInspect
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
    [JsonPropertyName("RepoTags")] public string[]? RepoTags { get; init; }
    [JsonPropertyName("RepoDigests")] public string[]? RepoDigests { get; init; }
    [JsonPropertyName("Created")] public DateTimeOffset? Created { get; init; }
    [JsonPropertyName("Size")] public long Size { get; init; }
    [JsonPropertyName("Architecture")] public string Architecture { get; init; } = "";
    [JsonPropertyName("Os")] public string Os { get; init; } = "";
    [JsonPropertyName("Variant")] public string? Variant { get; init; }
    [JsonPropertyName("Config")] public ImageConfig? Config { get; init; }
    [JsonPropertyName("RootFS")] public ImageRootFs? RootFs { get; init; }
}

public sealed record ImageConfig
{
    [JsonPropertyName("Env")] public string[]? Env { get; init; }
    [JsonPropertyName("Cmd")] public string[]? Cmd { get; init; }
    [JsonPropertyName("Entrypoint")] public string[]? Entrypoint { get; init; }
    [JsonPropertyName("WorkingDir")] public string? WorkingDir { get; init; }
    [JsonPropertyName("User")] public string? User { get; init; }
    [JsonPropertyName("ExposedPorts")] public Dictionary<string, object?>? ExposedPorts { get; init; }
    [JsonPropertyName("Labels")] public Dictionary<string, string>? Labels { get; init; }
}

public sealed record ImageRootFs
{
    [JsonPropertyName("Type")] public string Type { get; init; } = "";
    /// <summary>Content digests of the filesystem layers, base first.</summary>
    [JsonPropertyName("Layers")] public string[]? Layers { get; init; }
}

public static class ImageHistory
{
    /// <summary>
    /// The engine records the classic builder's steps as "/bin/sh -c #(nop)  CMD [...]" (metadata)
    /// or "/bin/sh -c apt-get …" (a RUN); BuildKit records "RUN /bin/sh -c … # buildkit".
    /// Turn all of these back into what the Dockerfile said.
    /// </summary>
    public static string CleanInstruction(string createdBy)
    {
        var s = createdBy.Trim();
        if (s.EndsWith("# buildkit", StringComparison.Ordinal)) s = s[..^"# buildkit".Length].TrimEnd();

        const string nop = "/bin/sh -c #(nop)";
        if (s.StartsWith(nop, StringComparison.Ordinal)) return s[nop.Length..].Trim();

        const string shell = "/bin/sh -c ";
        if (s.StartsWith(shell, StringComparison.Ordinal)) return "RUN " + s[shell.Length..].Trim();

        // BuildKit's "RUN /bin/sh -c cmd" → "RUN cmd"
        if (s.StartsWith("RUN " + shell, StringComparison.Ordinal)) return "RUN " + s[("RUN " + shell).Length..].Trim();

        return s;
    }

    /// <summary>"[\"nginx\", \"-g\", \"daemon off;\"]" style arrays rendered the way a shell user reads them.</summary>
    public static string JoinCommand(string[]? parts) =>
        parts is null || parts.Length == 0 ? "" : string.Join(" ", parts.Select(p => p.Contains(' ') ? $"\"{p}\"" : p));
}
