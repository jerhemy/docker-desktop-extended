using System.Text.Json;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class NetworkTests
{
    [Theory]
    [InlineData("bridge", false, true)]
    [InlineData("host", false, true)]
    [InlineData("none", false, true)]
    [InlineData("ingress", true, true)]
    [InlineData("aria_default", false, false)]
    public void Built_in_networks(string name, bool ingress, bool builtIn) =>
        Assert.Equal(builtIn, new NetworkSummary { Name = name, Ingress = ingress }.IsBuiltIn);

    [Fact]
    public void Subnets_text_lists_ipv4_first_with_gateways()
    {
        var n = new NetworkSummary
        {
            Ipam = new NetworkIpam
            {
                Config =
                [
                    new NetworkIpamConfig { Subnet = "fd00::/64" },
                    new NetworkIpamConfig { Subnet = "172.18.0.0/16", Gateway = "172.18.0.1" },
                ],
            },
        };

        Assert.Equal("172.18.0.0/16 via 172.18.0.1, fd00::/64", n.SubnetsText);
    }

    [Fact]
    public void Container_network_attachments_deserialize()
    {
        // Trimmed from a real /containers/json entry.
        const string json = """
            {"Id":"abc","Names":["/web"],"NetworkSettings":{"Networks":{"aria_default":{"NetworkID":"n1","IPAddress":"172.18.0.4"}}}}
            """;
        var c = JsonSerializer.Deserialize<ContainerSummary>(json, new JsonSerializerOptions { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() })!;

        var (name, att) = Assert.Single(c.NetworkSettings!.Networks!);
        Assert.Equal("aria_default", name);
        Assert.Equal("n1", att.NetworkId);
        Assert.Equal("172.18.0.4", att.IpAddress);
    }
}
