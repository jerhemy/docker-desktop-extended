using System.Text;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class DockerEventTests
{
    private static async Task<List<DockerEvent>> Read(params string[] lines)
    {
        var events = new List<DockerEvent>();
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));
        await foreach (var e in DockerEventReader.ReadAsync(stream)) events.Add(e);
        return events;
    }

    [Fact]
    public async Task Parses_event_lines_and_skips_bad_ones()
    {
        var events = await Read(
            """{"Type":"container","Action":"start","Actor":{"ID":"abc","Attributes":{"name":"web","image":"nginx"}},"scope":"local","time":1764200000}""",
            "{ not json",
            "",
            """{"Type":"volume","Action":"create","Actor":{"ID":"data","Attributes":{"driver":"local"}},"time":1764200001}""");

        Assert.Equal(2, events.Count);
        Assert.Equal("web", events[0].Name);
        Assert.Equal(DockerEventKind.Container, events[0].Kind);
        Assert.Equal(DockerEventKind.Volume, events[1].Kind);
    }

    [Theory]
    [InlineData("container", "start", DockerEventKind.Container)]
    [InlineData("container", "die", DockerEventKind.Container)]
    [InlineData("container", "health_status: healthy", DockerEventKind.Container)]
    [InlineData("container", "destroy", DockerEventKind.Container)]
    [InlineData("container", "exec_create: bash", DockerEventKind.Ignored)]
    [InlineData("container", "exec_die", DockerEventKind.Ignored)]
    [InlineData("container", "top", DockerEventKind.Ignored)]
    [InlineData("container", "resize", DockerEventKind.Ignored)]
    [InlineData("image", "pull", DockerEventKind.Image)]
    [InlineData("image", "delete", DockerEventKind.Image)]
    [InlineData("volume", "create", DockerEventKind.Volume)]
    [InlineData("volume", "mount", DockerEventKind.Ignored)]
    [InlineData("network", "create", DockerEventKind.Network)]
    [InlineData("network", "connect", DockerEventKind.Network)]
    [InlineData("network", "destroy", DockerEventKind.Network)]
    [InlineData("daemon", "reload", DockerEventKind.Ignored)]
    public void Classifies_events(string type, string action, DockerEventKind expected) =>
        Assert.Equal(expected, new DockerEvent { Type = type, Action = action }.Kind);
}
