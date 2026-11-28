using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.Core.Tests;

public class ContextCliArgTests
{
    [Fact]
    public void Host_only() =>
        Assert.Equal("host=ssh://me@box", DockerContextCli.DockerEndpointArg(new ContextSpec("x", "", "ssh://me@box")));

    [Fact]
    public void Tls_files_and_skip_verify()
    {
        var arg = DockerContextCli.DockerEndpointArg(new ContextSpec("x", "", "tcp://h:2376",
            CaFile: @"C:\certs\ca.pem", CertFile: @"C:\certs\cert.pem", KeyFile: @"C:\certs\key.pem", SkipTlsVerify: true));

        Assert.Equal(@"host=tcp://h:2376,ca=C:\certs\ca.pem,cert=C:\certs\cert.pem,key=C:\certs\key.pem,skip-tls-verify=true", arg);
    }

    [Fact]
    public void Fields_with_commas_or_quotes_are_csv_quoted()
    {
        var arg = DockerContextCli.DockerEndpointArg(new ContextSpec("x", "", "tcp://h:2376",
            CaFile: @"C:\my certs, old\ca.pem", CertFile: "C:\\odd \"name\".pem"));

        Assert.Equal("host=tcp://h:2376,\"ca=C:\\my certs, old\\ca.pem\",\"cert=C:\\odd \"\"name\"\".pem\"", arg);
    }
}

public class EndpointFormTests
{
    [Theory]
    [InlineData("jerhemy", "192.168.1.10", null, "ssh://jerhemy@192.168.1.10")]
    [InlineData("", "box.lan", null, "ssh://box.lan")]
    [InlineData("ops", "box.lan", 2222, "ssh://ops@box.lan:2222")]
    [InlineData("ops", "box.lan", 22, "ssh://ops@box.lan")]
    [InlineData("ops", "fe80::1", null, "ssh://ops@[fe80::1]")]
    public void Builds_ssh(string user, string host, int? port, string expected) =>
        Assert.Equal(expected, new EndpointForm { Kind = EndpointKind.Ssh, User = user, Host = host, Port = port }.Build().Url);

    [Theory]
    [InlineData("", "Enter the SSH host.")]
    [InlineData("me@box", "Enter just the host name or IP; put the user in the User field.")]
    [InlineData("ssh://box", "Enter just the host name or IP; put the user in the User field.")]
    public void Rejects_bad_ssh_host(string host, string error) =>
        Assert.Equal(error, new EndpointForm { Kind = EndpointKind.Ssh, Host = host }.Build().Error);

    [Fact]
    public void Builds_tcp_and_requires_port()
    {
        Assert.Equal("tcp://docker.lan:2376", new EndpointForm { Kind = EndpointKind.Tcp, Host = "docker.lan", Port = 2376 }.Build().Url);
        Assert.NotNull(new EndpointForm { Kind = EndpointKind.Tcp, Host = "docker.lan" }.Build().Error);
    }

    [Theory]
    [InlineData("docker_engine", "npipe:////./pipe/docker_engine")]
    [InlineData("//./pipe/dockerDesktopLinuxEngine", "npipe:////./pipe/dockerDesktopLinuxEngine")]
    [InlineData(@"\\.\pipe\docker_engine", "npipe:////./pipe/docker_engine")]
    public void Builds_named_pipe(string name, string expected) =>
        Assert.Equal(expected, new EndpointForm { Kind = EndpointKind.NamedPipe, PipeName = name }.Build().Url);

    [Fact]
    public void Unix_socket_must_be_absolute()
    {
        Assert.Equal("unix:///var/run/docker.sock", new EndpointForm { Kind = EndpointKind.UnixSocket, SocketPath = "/var/run/docker.sock" }.Build().Url);
        Assert.NotNull(new EndpointForm { Kind = EndpointKind.UnixSocket, SocketPath = "docker.sock" }.Build().Error);
    }

    [Theory]
    [InlineData("ssh://jerhemy@192.168.1.10")]
    [InlineData("ssh://ops@box.lan:2222")]
    [InlineData("tcp://docker.lan:2376")]
    [InlineData("unix:///var/run/docker.sock")]
    [InlineData("npipe:////./pipe/dockerDesktopLinuxEngine")]
    public void Round_trips_existing_endpoints(string host) =>
        Assert.Equal(host, EndpointForm.From(new DockerEndpoint(host)).Build().Url);
}
