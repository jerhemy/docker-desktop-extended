using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class ContainerSummaryTests
{
    [Fact]
    public void Name_strips_leading_slash_and_falls_back_to_short_id()
    {
        Assert.Equal("web", new ContainerSummary { Names = ["/web"] }.Name);
        Assert.Equal("0123456789ab", new ContainerSummary { Id = "0123456789abcdef" }.Name);
    }

    [Fact]
    public void Ports_text_collapses_ipv4_and_ipv6_bindings()
    {
        var c = new ContainerSummary
        {
            Ports =
            [
                new() { Ip = "0.0.0.0", PrivatePort = 80, PublicPort = 8080, Type = "tcp" },
                new() { Ip = "::", PrivatePort = 80, PublicPort = 8080, Type = "tcp" },
                new() { PrivatePort = 443, Type = "tcp" },
            ],
        };

        Assert.Equal("443/tcp, 8080->80/tcp", c.PortsText);
    }

    [Theory]
    [InlineData("running", true)]
    [InlineData("restarting", true)]
    [InlineData("exited", false)]
    [InlineData("created", false)]
    public void Running_states(string state, bool running) =>
        Assert.Equal(running, new ContainerSummary { State = state }.IsRunning);

    [Fact]
    public void Reads_compose_project_label() =>
        Assert.Equal("stack", new ContainerSummary
        {
            Labels = new() { ["com.docker.compose.project"] = "stack" },
        }.ComposeProject);
}
