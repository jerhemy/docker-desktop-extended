using System.Text;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class FormattingTests
{
    [Theory]
    [InlineData(-1, "—")]
    [InlineData(512, "512 B")]
    [InlineData(1_500, "1.5 KB")]
    [InlineData(187_654_321, "187.65 MB")]
    [InlineData(2_000_000_000, "2 GB")]
    public void Bytes_uses_decimal_units_like_the_cli(long bytes, string expected) =>
        Assert.Equal(expected, Formatting.Bytes(bytes));

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(90, "1 hour ago")]
    [InlineData(60 * 24 * 3, "3 days ago")]
    [InlineData(60 * 24 * 35, "5 weeks ago")]
    [InlineData(60 * 24 * 400, "13 months ago")]
    public void Ago(double minutes, string expected)
    {
        var now = DateTimeOffset.Parse("2026-11-27T12:00:00Z");
        Assert.Equal(expected, Formatting.Ago(now.AddMinutes(-minutes), now));
    }

    [Theory]
    [InlineData("nginx", "nginx", "latest")]
    [InlineData("nginx:alpine", "nginx", "alpine")]
    [InlineData("registry.local:5000/team/app", "registry.local:5000/team/app", "latest")]
    [InlineData("registry.local:5000/team/app:1.2", "registry.local:5000/team/app", "1.2")]
    [InlineData("nginx@sha256:abc", "nginx@sha256:abc", null)]
    public void Splits_image_references(string reference, string image, string? tag) =>
        Assert.Equal((image, tag), Formatting.SplitImageReference(reference));
}

public class ImageVolumeModelTests
{
    [Fact]
    public void Untagged_image_is_dangling_with_placeholder_name()
    {
        var img = new ImageSummary { Id = "sha256:0123456789abcdef0123", RepoTags = ["<none>:<none>"] };

        Assert.True(img.IsDangling);
        Assert.Equal("<none>", img.DisplayName);
        Assert.Equal("0123456789ab", img.ShortId);
    }

    [Fact]
    public void Digest_only_image_shows_repository()
    {
        var img = new ImageSummary { RepoTags = [], RepoDigests = ["redis@sha256:abc"] };

        Assert.Equal("redis (untagged)", img.DisplayName);
    }

    [Fact]
    public void Tagged_image_uses_first_tag() =>
        Assert.Equal("nginx:alpine", new ImageSummary { RepoTags = ["nginx:alpine", "nginx:1.27-alpine"] }.DisplayName);

    [Fact]
    public void Anonymous_volume_detection()
    {
        var anon = new VolumeSummary { Name = new string('a', 32) + new string('0', 32) };
        var named = new VolumeSummary { Name = "aria_pgdata" };

        Assert.True(anon.IsAnonymous);
        Assert.StartsWith("aaaaaaaaaaaa…", anon.DisplayName);
        Assert.False(named.IsAnonymous);
        Assert.Equal("aria_pgdata", named.DisplayName);
    }
}

public class PullProgressTests
{
    private static Stream Lines(params string[] lines) => new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", lines)));

    [Fact]
    public async Task Reads_progress_lines()
    {
        var items = new List<PullProgress>();
        await foreach (var p in DockerEngineClient.ReadPullProgressAsync(Lines(
            """{"status":"Pulling from library/nginx","id":"alpine"}""",
            "",
            """{"status":"Downloading","progressDetail":{"current":1,"total":2},"progress":"[=>  ]","id":"abc"}""",
            """{"status":"Status: Downloaded newer image for nginx:alpine"}""")))
            items.Add(p);

        Assert.Equal(3, items.Count);
        Assert.Equal("Downloading", items[1].Status);
        Assert.Equal("abc", items[1].Id);
    }

    [Fact]
    public async Task Error_line_throws_with_engine_message()
    {
        var ex = await Assert.ThrowsAsync<DockerApiException>(async () =>
        {
            await foreach (var _ in DockerEngineClient.ReadPullProgressAsync(Lines(
                """{"status":"Pulling"}""",
                """{"errorDetail":{"message":"manifest unknown"},"error":"manifest unknown"}"""))) { }
        });

        Assert.Equal("manifest unknown", ex.Message);
    }
}

public class ContainerStatsTests
{
    private static ContainerStatsResponse Sample(ulong cpuNow, ulong cpuBefore, ulong sysNow, ulong sysBefore, uint cpus,
        ulong usage, ulong limit, Dictionary<string, ulong>? stats = null) => new()
    {
        CpuStats = new CpuStats { CpuUsage = new CpuUsage { TotalUsage = cpuNow }, SystemCpuUsage = sysNow, OnlineCpus = cpus },
        PreCpuStats = new CpuStats { CpuUsage = new CpuUsage { TotalUsage = cpuBefore }, SystemCpuUsage = sysBefore },
        MemoryStats = new MemoryStats { Usage = usage, Limit = limit, Stats = stats },
    };

    [Fact]
    public void Cpu_percent_scales_by_cpu_count()
    {
        // Container used 1/8 of all host CPU time on an 8-CPU host = one full core = 100%.
        var s = ContainerStatsSnapshot.From(Sample(1_100, 1_000, 1_800, 1_000, cpus: 8, usage: 0, limit: 1));

        Assert.Equal(100, s.CpuPercent!.Value, precision: 6);
    }

    [Fact]
    public void Cpu_percent_is_null_without_previous_sample()
    {
        var s = ContainerStatsSnapshot.From(Sample(1_100, 0, 1_800, 0, cpus: 8, usage: 0, limit: 1));

        Assert.Null(s.CpuPercent);
    }

    [Fact]
    public void Memory_excludes_inactive_file_cache_cgroup_v2()
    {
        var s = ContainerStatsSnapshot.From(Sample(0, 0, 0, 0, 1, usage: 300, limit: 1000,
            stats: new() { ["inactive_file"] = 100 }));

        Assert.Equal(200UL, s.MemoryUsage);
        Assert.Equal(20, s.MemoryPercent!.Value, precision: 6);
    }

    [Fact]
    public void Memory_excludes_total_inactive_file_cgroup_v1()
    {
        var s = ContainerStatsSnapshot.From(Sample(0, 0, 0, 0, 1, usage: 300, limit: 1000,
            stats: new() { ["total_inactive_file"] = 50, ["inactive_file"] = 999 }));

        Assert.Equal(250UL, s.MemoryUsage);
    }
}
