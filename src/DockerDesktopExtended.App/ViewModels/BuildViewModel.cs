using CommunityToolkit.Mvvm.ComponentModel;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public enum BuildState { Completed, Running, Failed, Canceled }

/// <summary>One build from <c>docker buildx history</c> on one context.</summary>
public partial class BuildViewModel(ContextViewModel owner, BuildRecord record) : ObservableObject, ICheckableRow
{
    public ContextViewModel Owner { get; } = owner;
    public BuildRecord Record { get; private set; } = record;

    /// <summary>Ticked for bulk actions.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    /// <summary>A build that's still running can't be removed from history.</summary>
    public bool CanCheck => !IsRunning;

    public string Id => Record.Id;
    public string Name => string.IsNullOrWhiteSpace(Record.Name) ? Record.Id : Record.Name;
    public string ContextName => Owner.Name;

    public BuildState State => Record.Status switch
    {
        "Running" => BuildState.Running,
        "Error" or "Failed" => BuildState.Failed,
        "Canceled" or "Cancelled" => BuildState.Canceled,
        _ => BuildState.Completed,
    };

    public bool IsCompleted => State == BuildState.Completed;
    public bool IsRunning => State == BuildState.Running;
    public bool IsFailed => State == BuildState.Failed;

    public string StatusText => State switch
    {
        BuildState.Running => "Running",
        BuildState.Failed => "Failed",
        BuildState.Canceled => "Canceled",
        _ => "Completed",
    };

    public DateTimeOffset Created => Record.CreatedAt ?? DateTimeOffset.MinValue;
    public string CreatedText => Record.CreatedAt is { } c ? Formatting.Ago(c) : "";
    public TimeSpan DurationSort => Record.Duration ?? TimeSpan.Zero;
    public string DurationText => Record.Duration is { } d ? BuildRecord.FormatDuration(d) : IsRunning ? "…" : "";

    public string StepsText => Record.TotalSteps == 0
        ? ""
        : $"{Record.CompletedSteps}/{Record.TotalSteps}" + (Record.CachedSteps > 0 ? $"  ({Record.CachedSteps} cached)" : "");

    public string? ErrorText => Record.Error;

    public bool Matches(string filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        StatusText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        ContextName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Id.StartsWith(filter, StringComparison.OrdinalIgnoreCase);

    public void Update(BuildRecord record)
    {
        if (record == Record) return;
        Record = record;
        OnPropertyChanged(string.Empty); // everything derives from the record
    }
}
