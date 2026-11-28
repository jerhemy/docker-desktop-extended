using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class BuildsTests
{
    [Fact]
    public void Parses_buildx_history_lines()
    {
        // Two real lines from `docker buildx history ls --format json`, plus noise.
        const string output = """
            {"cached_steps":4,"completed_at":"2026-11-27T23:55:06.843243326Z","completed_steps":19,"created_at":"2026-11-27T23:53:36.009352713Z","name":"local-ai-router/packaging/linux (export)","ref":"desktop-linux/desktop-linux/81848tti3fkbfdugei9pjkgam","status":"Completed","total_steps":19}
            WARNING: something
            {"cached_steps":0,"created_at":"2026-11-27T23:00:00Z","name":"broken","ref":"x/x/abc","status":"Error","total_steps":5,"completed_steps":2,"error":"process did not complete successfully"}
            """;

        var builds = BuildHistoryCli.Parse(output);

        Assert.Equal(2, builds.Count);
        var b = builds[0];
        Assert.Equal("local-ai-router/packaging/linux (export)", b.Name);
        Assert.Equal("Completed", b.Status);
        Assert.Equal((19, 19, 4), (b.CompletedSteps, b.TotalSteps, b.CachedSteps));
        Assert.Equal("81848tti3fkbfdugei9pjkgam", b.Id);
        Assert.Equal("1m 30s", BuildRecord.FormatDuration(b.Duration!.Value));
        Assert.Equal("Error", builds[1].Status);
        Assert.Null(builds[1].Duration);
        Assert.Equal("process did not complete successfully", builds[1].Error);
    }

    [Theory]
    [InlineData(5.42, "5.4s")]
    [InlineData(95, "1m 35s")]
    [InlineData(3725, "1h 02m")]
    public void Formats_durations(double seconds, string expected) =>
        Assert.Equal(expected, BuildRecord.FormatDuration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Build_cache_reclaimable_excludes_in_use_and_shared() =>
        Assert.Equal(new BuildCacheSummary(3, 600, 100), BuildCacheSummary.From(
        [
            new BuildCacheEntry { Size = 100 },
            new BuildCacheEntry { Size = 200, InUse = true },
            new BuildCacheEntry { Size = 300, Shared = true },
        ]));
}

public class LogTimestampTests
{
    [Fact]
    public void Splits_nanosecond_timestamp()
    {
        var (time, text) = LogStreamReader.SplitTimestamp("2026-11-27T21:34:01.360123456Z * DB saved on disk");

        Assert.Equal(new DateTimeOffset(2026, 11, 27, 21, 34, 1, TimeSpan.Zero).AddTicks(3601234), time);
        Assert.Equal("* DB saved on disk", text);
    }

    [Fact]
    public void Line_without_timestamp_is_unchanged()
    {
        var (time, text) = LogStreamReader.SplitTimestamp("plain line with spaces");

        Assert.Null(time);
        Assert.Equal("plain line with spaces", text);
    }

    [Fact]
    public void Empty_message_after_timestamp()
    {
        var (time, text) = LogStreamReader.SplitTimestamp("2026-11-27T21:34:01Z ");

        Assert.NotNull(time);
        Assert.Equal("", text);
    }
}
