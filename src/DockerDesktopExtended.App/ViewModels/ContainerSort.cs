namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// Sorting for the containers tree. A DataGrid's own sort would reorder the flattened rows
/// and pull containers away from their project, so the view model sorts instead: top-level
/// rows (projects and standalone containers) among themselves, and each project's
/// containers within it. Keys are the columns' SortMemberPath values.
/// </summary>
public static class ContainerSort
{
    /// <summary>Columns whose first click sorts highest-first (you usually want the busiest on top).</summary>
    public static bool StartsDescending(string key) => key is "CpuPercent" or "MemoryUsage" or "MemoryPercent";

    public static bool IsStatsKey(string? key) => key is "CpuPercent" or "MemoryUsage" or "MemoryPercent";

    public static List<T> Apply<T>(IEnumerable<T> rows, string? key, bool descending) where T : ContainerRow
    {
        var list = rows.ToList();
        list.Sort((a, b) => Compare(a, b, key, descending));
        return list;
    }

    private static int Compare(ContainerRow a, ContainerRow b, string? key, bool descending)
    {
        int primary = key switch
        {
            null => b.IsRunning.CompareTo(a.IsRunning), // default: running first
            "Name" => Text(a.Name, b.Name, descending),
            "ContextName" => Text(a.ContextName, b.ContextName, descending),
            "Image" => Text(a.Image, b.Image, descending),
            "PortsText" => Text(a.PortsText, b.PortsText, descending),
            // Status text ("Up 3 hours", "Exited (0)…") reads best grouped by running/stopped first.
            "StatusText" => Direction(b.IsRunning.CompareTo(a.IsRunning), descending) is var r and not 0
                ? r
                : Text(a.StatusText, b.StatusText, descending),
            "CpuPercent" => Number(a.CpuPercent, b.CpuPercent, descending),
            "MemoryUsage" => Number(a.MemoryUsage, b.MemoryUsage, descending),
            "MemoryPercent" => Number(a.MemoryPercent, b.MemoryPercent, descending),
            _ => 0,
        };
        if (primary != 0) return primary;

        // Stable tie-breakers so rows don't shuffle between refreshes.
        var byName = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return byName != 0 ? byName : string.Compare(a.ContextName, b.ContextName, StringComparison.OrdinalIgnoreCase);
    }

    private static int Direction(int comparison, bool descending) => descending ? -comparison : comparison;

    /// <summary>Empty values sort last in both directions.</summary>
    private static int Text(string a, string b, bool descending)
    {
        var (ea, eb) = (string.IsNullOrEmpty(a), string.IsNullOrEmpty(b));
        if (ea || eb) return ea == eb ? 0 : ea ? 1 : -1;
        return Direction(string.Compare(a, b, StringComparison.OrdinalIgnoreCase), descending);
    }

    /// <summary>Missing values (stopped containers have no CPU) sort last in both directions.</summary>
    private static int Number<TValue>(TValue? a, TValue? b, bool descending) where TValue : struct, IComparable<TValue>
    {
        if (a is null || b is null) return (a is null) == (b is null) ? 0 : a is null ? 1 : -1;
        return Direction(a.Value.CompareTo(b.Value), descending);
    }
}
