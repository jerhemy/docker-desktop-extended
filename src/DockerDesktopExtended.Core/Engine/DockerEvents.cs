using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>One message from <c>GET /events</c>.</summary>
public sealed record DockerEvent
{
    [JsonPropertyName("Type")] public string Type { get; init; } = "";
    [JsonPropertyName("Action")] public string Action { get; init; } = "";
    [JsonPropertyName("Actor")] public DockerEventActor? Actor { get; init; }
    [JsonPropertyName("time")] public long Time { get; init; }

    public string? Name => Actor?.Attributes?.GetValueOrDefault("name");

    /// <summary>
    /// What changed, for deciding what to reload. Exec and "top" events don't change any
    /// list (and this app's own shells produce exec events), so they're ignored.
    /// </summary>
    public DockerEventKind Kind => Type switch
    {
        "container" when Action.StartsWith("exec_", StringComparison.Ordinal) || Action is "top" or "attach" or "resize" or "export" or "copy" or "archive-path" or "extract-to-dir"
            => DockerEventKind.Ignored,
        "container" => DockerEventKind.Container,
        "image" => DockerEventKind.Image,
        "volume" when Action is "mount" or "unmount" => DockerEventKind.Ignored, // mounts already show up as container changes
        "volume" => DockerEventKind.Volume,
        // create/destroy change the list; connect/disconnect change which containers use it.
        "network" => DockerEventKind.Network,
        _ => DockerEventKind.Ignored,
    };
}

public sealed record DockerEventActor
{
    [JsonPropertyName("ID")] public string Id { get; init; } = "";
    [JsonPropertyName("Attributes")] public Dictionary<string, string>? Attributes { get; init; }
}

public enum DockerEventKind { Ignored, Container, Image, Volume, Network }

public static class DockerEventReader
{
    /// <summary>The engine sends one JSON object per line and keeps the connection open.</summary>
    public static async IAsyncEnumerable<DockerEvent> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            DockerEvent? evt;
            try { evt = JsonSerializer.Deserialize(line, EngineJsonContext.Default.DockerEvent); }
            catch (JsonException) { continue; } // skip a malformed line rather than drop the stream
            if (evt is not null) yield return evt;
        }
    }
}
