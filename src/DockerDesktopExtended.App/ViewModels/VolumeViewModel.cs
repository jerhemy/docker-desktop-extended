using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public partial class VolumeViewModel : ObservableObject, ICheckableRow
{
    public VolumeViewModel(ContextViewModel owner, VolumeSummary summary)
    {
        Owner = owner;
        Summary = summary;
    }

    public ContextViewModel Owner { get; }

    /// <summary>Ticked for bulk actions.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public bool CanCheck => true;

    public string ContextName => Owner.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(DisplayName), nameof(Driver), nameof(ComposeProject),
        nameof(Created), nameof(CreatedText), nameof(IsAnonymous))]
    public partial VolumeSummary Summary { get; set; }

    /// <summary>Bytes, or null until sizes are calculated (it's an expensive engine call).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText), nameof(SizeSort))]
    public partial long? Size { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsedByText), nameof(IsInUse), nameof(IsUnused))]
    public partial IReadOnlyList<string> UsedBy { get; set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand), nameof(AskRemoveCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsConfirmingRemove { get; set; }

    public string Name => Summary.Name;
    public string DisplayName => Summary.DisplayName;
    public string Driver => Summary.Driver;
    public string? ComposeProject => Summary.ComposeProject;
    public bool IsAnonymous => Summary.IsAnonymous;
    public DateTimeOffset Created => Summary.CreatedAt ?? DateTimeOffset.MinValue;
    public string CreatedText => Summary.CreatedAt is { } c ? Formatting.Ago(c) : "";
    public string SizeText => Size is { } s ? Formatting.Bytes(s) : "";
    public long SizeSort => Size ?? -1;

    public bool IsInUse => UsedBy.Count > 0;
    public bool IsUnused => !IsInUse;
    public string UsedByText => UsedBy.Count switch
    {
        0 => "",
        1 => UsedBy[0],
        _ => $"{UsedBy[0]} +{UsedBy.Count - 1}",
    };

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool ShowActions => !IsConfirmingRemove;

    public bool Matches(string filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        (ComposeProject?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
        UsedBy.Any(u => u.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
        ContextName.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    /// <summary>Not forced: the engine refuses while any container (even stopped) uses the volume.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task RemoveAsync()
    {
        IsConfirmingRemove = false;
        if (Owner.Client is not { } client) return;

        IsBusy = true;
        Error = null;
        try
        {
            await client.RemoveVolumeAsync(Name);
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }

        await Owner.RefreshVolumesAsync(CancellationToken.None);
    }
}
