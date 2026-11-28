using System.Text.Json;
using DockerDesktopExtended.Core.Contexts;

namespace DockerDesktopExtended.Core.Tests;

public sealed class DockerContextStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dockerctx-tests-").FullName;
    private readonly Dictionary<string, string?> _env = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DockerContextStore Store() => new(_dir, name => _env.GetValueOrDefault(name));

    private void WriteContext(string name, string host, string? description = null, bool withTls = false)
    {
        var hash = DockerContextStore.ContextDirectoryName(name);
        var metaDir = Directory.CreateDirectory(Path.Combine(_dir, "contexts", "meta", hash)).FullName;
        object metadata = description is null ? new { } : new { Description = description };
        File.WriteAllText(Path.Combine(metaDir, "meta.json"), JsonSerializer.Serialize(new
        {
            Name = name,
            Metadata = metadata,
            Endpoints = new { docker = new { Host = host, SkipTLSVerify = false } },
        }));

        if (withTls)
        {
            var tlsDir = Directory.CreateDirectory(Path.Combine(_dir, "contexts", "tls", hash, "docker")).FullName;
            File.WriteAllText(Path.Combine(tlsDir, "ca.pem"), "x");
        }
    }

    private void WriteConfig(string json) => File.WriteAllText(Path.Combine(_dir, "config.json"), json);

    [Fact]
    public void Directory_name_is_sha256_of_context_name()
    {
        // Matches the directory the docker CLI created for "desktop-linux".
        Assert.Equal("fe9c6bd7a66301f49ca9b6a70b217107cd1284598bfc254700c989b916da791e",
            DockerContextStore.ContextDirectoryName("desktop-linux"));
    }

    [Fact]
    public void Empty_config_yields_only_default_context_as_current()
    {
        var all = Store().LoadAll();

        var only = Assert.Single(all);
        Assert.True(only.IsDefault);
        Assert.True(only.IsCurrent);
    }

    [Fact]
    public void Loads_contexts_default_first_then_sorted_by_name()
    {
        WriteContext("zeta", "ssh://me@zeta");
        WriteContext("alpha", "tcp://alpha:2376", description: "Alpha box");

        var names = Store().LoadAll().Select(c => c.Name).ToArray();

        Assert.Equal(["default", "alpha", "zeta"], names);
    }

    [Fact]
    public void Reads_description_endpoint_and_tls_directory()
    {
        WriteContext("secure", "tcp://secure:2376", description: "Prod", withTls: true);

        var ctx = Store().LoadAll().Single(c => c.Name == "secure");

        Assert.Equal("Prod", ctx.Description);
        Assert.Equal(EndpointKind.Tcp, ctx.Endpoint.Kind);
        Assert.True(ctx.Endpoint.HasTls);
        Assert.NotNull(ctx.Endpoint.CaPath);
    }

    [Fact]
    public void Current_context_comes_from_config_json()
    {
        WriteContext("remote", "ssh://me@remote");
        WriteConfig("""{"auths":{},"currentContext":"remote"}""");

        var all = Store().LoadAll();

        Assert.True(all.Single(c => c.Name == "remote").IsCurrent);
        Assert.False(all.Single(c => c.IsDefault).IsCurrent);
    }

    [Fact]
    public void DOCKER_CONTEXT_overrides_config_json()
    {
        WriteConfig("""{"currentContext":"remote"}""");
        _env["DOCKER_CONTEXT"] = "other";

        Assert.Equal("other", Store().GetCurrentContextName());
    }

    [Fact]
    public void DOCKER_HOST_sets_the_default_endpoint()
    {
        _env["DOCKER_HOST"] = "tcp://10.0.0.5:2375";

        Assert.Equal("tcp://10.0.0.5:2375", Store().GetDefaultEndpoint().Host);
    }

    [Fact]
    public void Corrupt_files_are_skipped_not_fatal()
    {
        WriteContext("good", "ssh://me@good");
        var badDir = Directory.CreateDirectory(Path.Combine(_dir, "contexts", "meta", "bad")).FullName;
        File.WriteAllText(Path.Combine(badDir, "meta.json"), "{ not json");
        WriteConfig("{ also not json");

        var all = Store().LoadAll();

        Assert.Equal(["default", "good"], all.Select(c => c.Name));
    }
}
