using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class ImageHistoryTests
{
    [Theory]
    // Classic builder metadata step
    [InlineData("/bin/sh -c #(nop)  CMD [\"nginx\" \"-g\" \"daemon off;\"]", "CMD [\"nginx\" \"-g\" \"daemon off;\"]")]
    // Classic builder RUN
    [InlineData("/bin/sh -c apt-get update && apt-get install -y curl", "RUN apt-get update && apt-get install -y curl")]
    // BuildKit RUN
    [InlineData("RUN /bin/sh -c apk add --no-cache bash # buildkit", "RUN apk add --no-cache bash")]
    // BuildKit metadata / COPY
    [InlineData("ENV PATH=/usr/local/bin:/usr/bin", "ENV PATH=/usr/local/bin:/usr/bin")]
    [InlineData("COPY . /app # buildkit", "COPY . /app")]
    // Base image import
    [InlineData("/bin/sh -c #(nop) ADD file:abc123 in / ", "ADD file:abc123 in /")]
    public void Cleans_instructions(string createdBy, string expected) =>
        Assert.Equal(expected, ImageHistory.CleanInstruction(createdBy));

    [Fact]
    public void Joins_commands_quoting_parts_with_spaces() =>
        Assert.Equal("nginx -g \"daemon off;\"", ImageHistory.JoinCommand(["nginx", "-g", "daemon off;"]));

    [Fact]
    public void Empty_layers_are_metadata_only()
    {
        Assert.True(new ImageHistoryItem { Size = 0 }.IsEmpty);
        Assert.False(new ImageHistoryItem { Size = 12 }.IsEmpty);
    }
}
