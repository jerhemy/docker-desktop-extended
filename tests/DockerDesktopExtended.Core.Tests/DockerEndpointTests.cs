using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.Core.Tests;

public class DockerEndpointTests
{
    [Theory]
    [InlineData("npipe:////./pipe/docker_engine", EndpointKind.NamedPipe)]
    [InlineData("unix:///var/run/docker.sock", EndpointKind.UnixSocket)]
    [InlineData("tcp://host:2376", EndpointKind.Tcp)]
    [InlineData("ssh://user@host", EndpointKind.Ssh)]
    [InlineData("bogus", EndpointKind.Unknown)]
    public void Detects_kind_from_scheme(string host, EndpointKind expected) =>
        Assert.Equal(expected, new DockerEndpoint(host).Kind);

    [Fact]
    public void Parses_docker_desktop_named_pipe()
    {
        var (server, pipe) = new DockerEndpoint("npipe:////./pipe/dockerDesktopLinuxEngine").ParseNamedPipe();

        Assert.Equal(".", server);
        Assert.Equal("dockerDesktopLinuxEngine", pipe);
    }

    [Fact]
    public void Parses_unix_socket_path() =>
        Assert.Equal("/var/run/docker.sock", new DockerEndpoint("unix:///var/run/docker.sock").ParseUnixSocketPath());

    [Theory]
    [InlineData("ssh://jerhemy@192.168.1.10", "jerhemy", "192.168.1.10", null)]
    [InlineData("ssh://host.example", null, "host.example", null)]
    [InlineData("ssh://ops@host:2222", "ops", "host", 2222)]
    public void Parses_ssh(string host, string? user, string expectedHost, int? port)
    {
        var parsed = new DockerEndpoint(host).ParseSsh();

        Assert.Equal(user, parsed.User);
        Assert.Equal(expectedHost, parsed.Host);
        Assert.Equal(port, parsed.Port);
    }

    [Fact]
    public void Tcp_keeps_explicit_port() =>
        Assert.Equal(("docker.lan", 2376), new DockerEndpoint("tcp://docker.lan:2376").ParseTcp());
}
