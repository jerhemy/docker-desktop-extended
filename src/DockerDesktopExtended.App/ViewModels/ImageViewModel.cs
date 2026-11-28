using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public partial class ImageViewModel : ObservableObject, ICheckableRow
{
    public ImageViewModel(ContextViewModel owner, ImageSummary summary)
    {
        Owner = owner;
        Summary = summary;
    }

    public ContextViewModel Owner { get; }

    /// <summary>Ticked for bulk actions.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    public bool CanCheck => true;

    public string Id => Summary.Id;
    public string ContextName => Owner.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(ShortId), nameof(Size), nameof(SizeText), nameof(Created),
        nameof(CreatedText), nameof(IsDangling), nameof(TagsTooltip))]
    public partial ImageSummary Summary { get; set; }

    /// <summary>Names of containers (running or not) created from this image.</summary>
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

    public string Name => Summary.DisplayName;
    public string ShortId => Summary.ShortId;
    public long Size => Summary.Size;
    public string SizeText => Formatting.Bytes(Summary.Size);
    public DateTimeOffset Created => Summary.CreatedAt;
    public string CreatedText => Formatting.Ago(Summary.CreatedAt);
    public bool IsDangling => Summary.IsDangling;
    public string TagsTooltip => Summary.Tags.Count > 0 ? string.Join("\n", Summary.Tags) : Summary.Id;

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
        Summary.Tags.Any(t => t.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
        Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        ShortId.StartsWith(filter, StringComparison.OrdinalIgnoreCase) ||
        ContextName.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    /// <summary>
    /// Removes by ID. Not forced: the engine refuses if a container uses the image,
    /// and that message is shown on the row rather than deleting a container's image.
    /// </summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task RemoveAsync()
    {
        IsConfirmingRemove = false;
        if (Owner.Client is not { } client) return;

        IsBusy = true;
        Error = null;
        try
        {
            // An ID shared by several tags needs force to untag them all; containers still block it.
            await client.RemoveImageAsync(Id, force: Summary.Tags.Count > 1 && IsUnused);
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }

        await Owner.RefreshImagesAsync(CancellationToken.None);
    }
}
