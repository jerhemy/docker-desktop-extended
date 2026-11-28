using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// A row in the containers grid: either a compose project (parent) or a container.
/// The grid is a flattened tree — a project row is followed by its containers when
/// expanded — which keeps one set of resizable columns for both kinds of row.
/// </summary>
public abstract partial class ContainerRow : ObservableObject
{
    public abstract string Name { get; }
    public abstract string ContextName { get; }
    public abstract string Image { get; }
    public abstract string StatusText { get; }
    public abstract string PortsText { get; }
    public abstract bool IsRunning { get; }

    /// <summary>Null until the first stats sample arrives (or for stopped containers).</summary>
    public abstract double? CpuPercent { get; }
    public abstract ulong? MemoryUsage { get; }
    public abstract ulong? MemoryLimit { get; }

    public double? MemoryPercent => MemoryUsage is { } u && MemoryLimit is > 0 and var l ? u * 100.0 / l : null;

    public string CpuText => CpuPercent is { } c ? $"{c:0.00}%" : "";
    public virtual string MemoryText => MemoryUsage is { } u && MemoryLimit is { } l
        ? $"{Core.Engine.Formatting.Bytes((long)u)} / {Core.Engine.Formatting.Bytes((long)l)}"
        : "";
    public string MemoryPercentText => MemoryPercent is { } p ? $"{p:0.00}%" : "";

    /// <summary>Containers inside an expanded project are indented under it.</summary>
    public virtual Thickness NameIndent => new(0);

    protected void NotifyStatsChanged()
    {
        OnPropertyChanged(nameof(CpuPercent));
        OnPropertyChanged(nameof(MemoryUsage));
        OnPropertyChanged(nameof(MemoryLimit));
        OnPropertyChanged(nameof(MemoryPercent));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(MemoryText));
        OnPropertyChanged(nameof(MemoryPercentText));
    }
}
