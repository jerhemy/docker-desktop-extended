using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

public partial class NetworkViewModel : ObservableObject, ICheckableRow
{
    public NetworkViewModel(ContextViewModel owner, NetworkSummary summary)
    {
        Owner = owner;
        Summary = summary;
    }

    public ContextViewModel Owner { get; }

    /// <summary>Ticked for bulk actions.</summary>
    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    /// <summary>Built-in networks (bridge, host, none) can't be removed.</summary>
    public bool CanCheck => CanRemove;

    public string Id => Summary.Id;
    public string ContextName => Owner.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(Driver), nameof(Scope), nameof(SubnetsText), nameof(ComposeProject),
        nameof(IsBuiltIn), nameof(CanRemove), nameof(CanCheck), nameof(FlagsText), nameof(Created), nameof(CreatedText), nameof(ShortId))]
    [NotifyCanExecuteChangedFor(nameof(AskRemoveCommand))]
    public partial NetworkSummary Summary { get; set; }

    /// <summary>"container (ip)" for each attached container, from the container list.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsedByText), nameof(UsedByTooltip), nameof(IsInUse))]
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
    public string ShortId => Summary.ShortId;
    public string Driver => Summary.Driver;
    public string Scope => Summary.Scope;
    public string SubnetsText => Summary.SubnetsText;
    public string? ComposeProject => Summary.ComposeProject;
    public bool IsBuiltIn => Summary.IsBuiltIn;
    public DateTimeOffset Created => Summary.Created ?? DateTimeOffset.MinValue;
    public string CreatedText => Summary.Created is { } c && c.Year > 1 ? Formatting.Ago(c) : "";

    public string FlagsText => string.Join(", ", new[]
    {
        IsBuiltIn ? "built-in" : null,
        Summary.Internal ? "internal" : null,
        Summary.Attachable ? "attachable" : null,
        Summary.EnableIPv6 ? "IPv6" : null,
    }.Where(f => f is not null));

    public bool IsInUse => UsedBy.Count > 0;
    public bool CanRemove => !IsBuiltIn;
    public string UsedByText => UsedBy.Count switch
    {
        0 => "",
        1 => UsedBy[0],
        _ => $"{UsedBy[0]} +{UsedBy.Count - 1}",
    };
    public string UsedByTooltip => string.Join("\n", UsedBy);

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool ShowActions => !IsConfirmingRemove;

    public bool Matches(string filter) =>
        string.IsNullOrWhiteSpace(filter) ||
        Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Driver.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        SubnetsText.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        (ComposeProject?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false) ||
        UsedBy.Any(u => u.Contains(filter, StringComparison.OrdinalIgnoreCase)) ||
        ContextName.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private bool CanAskRemove => !IsBusy && CanRemove;
    private bool NotBusy => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAskRemove))]
    private void AskRemove() => IsConfirmingRemove = true;

    [RelayCommand]
    private void CancelRemove() => IsConfirmingRemove = false;

    /// <summary>The engine refuses while containers are attached; that message is shown on the row.</summary>
    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task RemoveAsync()
    {
        IsConfirmingRemove = false;
        if (Owner.Client is not { } client) return;

        IsBusy = true;
        Error = null;
        try
        {
            await client.RemoveNetworkAsync(Id);
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }

        await Owner.RefreshNetworksAsync(CancellationToken.None);
    }
}
