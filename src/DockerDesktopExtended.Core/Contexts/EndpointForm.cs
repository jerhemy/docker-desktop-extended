namespace DockerDesktopExtended.Core.Contexts;

/// <summary>
/// The fields of the "add / edit context" form, and the conversion to and from the
/// endpoint URL the CLI stores (<c>ssh://user@host:port</c>, <c>tcp://host:port</c>, …).
/// </summary>
public sealed record EndpointForm
{
    public EndpointKind Kind { get; init; } = EndpointKind.Ssh;

    public string User { get; init; } = "";
    public string Host { get; init; } = "";
    public int? Port { get; init; }

    public string SocketPath { get; init; } = "/var/run/docker.sock";
    public string PipeName { get; init; } = "docker_engine";

    /// <summary>The endpoint URL for <c>--docker host=…</c>, or an error message if the form is incomplete.</summary>
    public (string? Url, string? Error) Build()
    {
        switch (Kind)
        {
            case EndpointKind.Ssh:
            {
                var host = Host.Trim();
                if (host.Length == 0) return (null, "Enter the SSH host.");
                if (host.Contains("://") || host.Contains('@') || host.Contains(' '))
                    return (null, "Enter just the host name or IP; put the user in the User field.");
                var user = User.Trim();
                if (user.Contains('@') || user.Contains(' ')) return (null, "The user name can't contain '@' or spaces.");
                if (Port is < 1 or > 65535) return (null, "Port must be between 1 and 65535.");
                var userPart = user.Length > 0 ? $"{Uri.EscapeDataString(user)}@" : "";
                var portPart = Port is { } p && p != 22 ? $":{p}" : "";
                return ($"ssh://{userPart}{FormatHost(host)}{portPart}", null);
            }

            case EndpointKind.Tcp:
            {
                var host = Host.Trim();
                if (host.Length == 0) return (null, "Enter the host name or IP.");
                if (host.Contains("://") || host.Contains(' ')) return (null, "Enter just the host name or IP.");
                if (Port is not { } p) return (null, "Enter the port (2376 for TLS, 2375 without).");
                if (p is < 1 or > 65535) return (null, "Port must be between 1 and 65535.");
                return ($"tcp://{FormatHost(host)}:{p}", null);
            }

            case EndpointKind.UnixSocket:
            {
                var path = SocketPath.Trim();
                if (!path.StartsWith('/')) return (null, "Enter an absolute socket path, e.g. /var/run/docker.sock.");
                return ($"unix://{path}", null);
            }

            case EndpointKind.NamedPipe:
            {
                // Accept "docker_engine", "//./pipe/docker_engine" or "\\.\pipe\docker_engine".
                var name = PipeName.Trim().Replace('\\', '/').TrimStart('/');
                if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                if (name.StartsWith("pipe/", StringComparison.OrdinalIgnoreCase)) name = name[5..];
                if (name.Length == 0 || name.Contains(' ')) return (null, "Enter the pipe name, e.g. docker_engine.");
                return ($"npipe:////./pipe/{name}", null);
            }

            default:
                return (null, "Choose a connection type.");
        }
    }

    /// <summary>Fills the form from an existing endpoint URL (for editing).</summary>
    public static EndpointForm From(DockerEndpoint endpoint)
    {
        try
        {
            switch (endpoint.Kind)
            {
                case EndpointKind.Ssh:
                    var (user, host, port) = endpoint.ParseSsh();
                    return new EndpointForm { Kind = EndpointKind.Ssh, User = user ?? "", Host = host, Port = port };
                case EndpointKind.Tcp:
                    var (tcpHost, tcpPort) = endpoint.ParseTcp();
                    return new EndpointForm { Kind = EndpointKind.Tcp, Host = tcpHost, Port = tcpPort };
                case EndpointKind.UnixSocket:
                    return new EndpointForm { Kind = EndpointKind.UnixSocket, SocketPath = endpoint.ParseUnixSocketPath() };
                case EndpointKind.NamedPipe:
                    return new EndpointForm { Kind = EndpointKind.NamedPipe, PipeName = endpoint.ParseNamedPipe().PipeName };
            }
        }
        catch (FormatException)
        {
            // Fall through to a blank form of the same kind.
        }
        return new EndpointForm { Kind = endpoint.Kind == EndpointKind.Unknown ? EndpointKind.Ssh : endpoint.Kind };
    }

    /// <summary>IPv6 literals need brackets in a URL.</summary>
    private static string FormatHost(string host) =>
        host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
}
