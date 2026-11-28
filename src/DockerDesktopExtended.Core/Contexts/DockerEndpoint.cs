namespace DockerDesktopExtended.Core.Contexts;

public enum EndpointKind
{
    NamedPipe,
    UnixSocket,
    Tcp,
    Ssh,
    Unknown,
}

/// <summary>
/// The "docker" endpoint of a context: where the engine lives and how to reach it.
/// </summary>
/// <param name="Host">Raw host string, e.g. <c>ssh://user@host</c> or <c>npipe:////./pipe/docker_engine</c>.</param>
/// <param name="SkipTlsVerify">Mirrors the context's <c>SkipTLSVerify</c> flag (tcp only).</param>
/// <param name="TlsDirectory">Folder holding ca.pem / cert.pem / key.pem for this context, if any.</param>
public sealed record DockerEndpoint(string Host, bool SkipTlsVerify = false, string? TlsDirectory = null)
{
    public EndpointKind Kind => SchemeOf(Host) switch
    {
        "npipe" => EndpointKind.NamedPipe,
        "unix" => EndpointKind.UnixSocket,
        "tcp" or "http" or "https" => EndpointKind.Tcp,
        "ssh" => EndpointKind.Ssh,
        _ => EndpointKind.Unknown,
    };

    public string? CaPath => TlsFile("ca.pem");
    public string? CertPath => TlsFile("cert.pem");
    public string? KeyPath => TlsFile("key.pem");

    /// <summary>True when the context carries TLS material, which is what makes the CLI use TLS for tcp.</summary>
    public bool HasTls => CaPath is not null || (CertPath is not null && KeyPath is not null);

    /// <summary>For <c>npipe:////./pipe/docker_engine</c> returns (".", "docker_engine").</summary>
    public (string Server, string PipeName) ParseNamedPipe()
    {
        // npipe:////./pipe/docker_engine  ->  //./pipe/docker_engine
        var rest = Host["npipe://".Length..].TrimStart('/');
        var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // parts: [".", "pipe", "docker_engine"]
        if (parts.Length >= 3 && parts[1].Equals("pipe", StringComparison.OrdinalIgnoreCase))
            return (parts[0], string.Join('/', parts[2..]));
        throw new FormatException($"Unrecognised named pipe endpoint: {Host}");
    }

    public string ParseUnixSocketPath()
    {
        var path = Host["unix://".Length..];
        return path.Length == 0 ? throw new FormatException($"Unrecognised unix endpoint: {Host}") : path;
    }

    public (string? User, string Host, int? Port) ParseSsh()
    {
        var uri = new Uri(Host);
        var user = string.IsNullOrEmpty(uri.UserInfo) ? null : Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        int? port = uri.IsDefaultPort || uri.Port <= 0 ? null : uri.Port;
        return (user, uri.Host, port);
    }

    public (string Host, int Port) ParseTcp()
    {
        var uri = new Uri(Host);
        var port = uri.Port > 0 ? uri.Port : (HasTls ? 2376 : 2375);
        return (uri.Host, port);
    }

    private string? TlsFile(string name)
    {
        if (TlsDirectory is null) return null;
        var path = Path.Combine(TlsDirectory, name);
        return File.Exists(path) ? path : null;
    }

    private static string SchemeOf(string host)
    {
        var i = host.IndexOf("://", StringComparison.Ordinal);
        return i <= 0 ? "" : host[..i].ToLowerInvariant();
    }
}
