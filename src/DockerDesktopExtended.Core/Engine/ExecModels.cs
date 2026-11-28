using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Engine;

internal sealed record ExecCreateRequest
{
    public bool AttachStdin { get; init; }
    public bool AttachStdout { get; init; }
    public bool AttachStderr { get; init; }
    public bool Tty { get; init; }
    public string[] Cmd { get; init; } = [];
    public string[]? Env { get; init; }
    /// <summary>[rows, cols]. API 1.42+; older engines ignore it and take the size from the first resize.</summary>
    public int[]? ConsoleSize { get; init; }
}

internal sealed record ExecCreateResponse
{
    [JsonPropertyName("Id")] public string Id { get; init; } = "";
}

internal sealed record ExecStartRequest
{
    public bool Detach { get; init; }
    public bool Tty { get; init; }
}

/// <summary>From <c>GET /exec/{id}/json</c>.</summary>
public sealed record ExecInspect
{
    [JsonPropertyName("Running")] public bool Running { get; init; }
    [JsonPropertyName("ExitCode")] public int? ExitCode { get; init; }
    [JsonPropertyName("Pid")] public int Pid { get; init; }
}

/// <summary>Output of a non-interactive exec.</summary>
public sealed record ExecResult(int ExitCode, string StdOut, string StdErr);

public static class ExecShell
{
    /// <summary>
    /// Starts the best shell the image has: bash, then ash (Alpine/BusyBox), then sh.
    /// Images with no shell at all (distroless, scratch) fail to start; that error is shown to the user.
    /// </summary>
    public static readonly string[] AutoDetect =
    [
        "/bin/sh", "-c",
        "if command -v bash >/dev/null 2>&1; then exec bash; " +
        "elif command -v ash >/dev/null 2>&1; then exec ash; " +
        "else exec sh; fi",
    ];
}
