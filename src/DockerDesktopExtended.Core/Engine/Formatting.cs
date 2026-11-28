namespace DockerDesktopExtended.Core.Engine;

public static class Formatting
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>Decimal units, like the docker CLI: 1 KB = 1000 B.</summary>
    public static string Bytes(long bytes)
    {
        if (bytes < 0) return "—";
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:0.##} {Units[unit]}";
    }

    public static string Ago(DateTimeOffset when, DateTimeOffset? now = null)
    {
        var span = (now ?? DateTimeOffset.UtcNow) - when;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        return span switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalHours: < 1 } => Plural((int)span.TotalMinutes, "minute"),
            { TotalDays: < 1 } => Plural((int)span.TotalHours, "hour"),
            { TotalDays: < 14 } => Plural((int)span.TotalDays, "day"),
            { TotalDays: < 60 } => Plural((int)(span.TotalDays / 7), "week"),
            { TotalDays: < 730 } => Plural((int)(span.TotalDays / 30), "month"),
            _ => Plural((int)(span.TotalDays / 365), "year"),
        };

        static string Plural(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")} ago";
    }

    /// <summary>
    /// Splits "registry:5000/app" / "nginx:alpine" / "repo@sha256:…" into the
    /// fromImage/tag pair the pull API wants. No tag means "latest", like the CLI.
    /// </summary>
    public static (string Image, string? Tag) SplitImageReference(string reference)
    {
        reference = reference.Trim();
        if (reference.Contains('@')) return (reference, null); // digest pins the image; no tag
        var lastSlash = reference.LastIndexOf('/');
        var colon = reference.LastIndexOf(':');
        return colon > lastSlash ? (reference[..colon], reference[(colon + 1)..]) : (reference, "latest");
    }
}
