using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>A grid row with a selection checkbox.</summary>
public interface ICheckableRow : INotifyPropertyChanged
{
    bool IsChecked { get; set; }

    /// <summary>False for rows that can't be acted on (a built-in network, a running build).</summary>
    bool CanCheck { get; }
}

/// <summary>
/// Checkbox selection for one page's grid (images, volumes, networks, builds): the header's
/// select-all box, the "N selected" bar, and removing the selected rows.
/// </summary>
public sealed partial class RowSelection : ObservableObject
{
    private readonly string _singular;
    private readonly string _plural;
    private readonly Func<IReadOnlyList<ICheckableRow>, Task<int>> _remove;
    private readonly Func<Func<string, string, string, bool, Task<bool>>?> _confirm;
    private List<ICheckableRow> _shown = [];

    /// <param name="remove">Removes the rows; returns how many failed (their rows show why).</param>
    /// <param name="confirm">The window's confirm dialog, read at call time.</param>
    public RowSelection(string singular, string plural, Func<IReadOnlyList<ICheckableRow>, Task<int>> remove,
        Func<Func<string, string, string, bool, Task<bool>>?> confirm)
    {
        _singular = singular;
        _plural = plural;
        _remove = remove;
        _confirm = confirm;
    }

    /// <summary>
    /// Call when the shown rows change. Rows that dropped out (filtered away, removed, other
    /// context) are unchecked, so an action never touches something you can't see.
    /// </summary>
    public void Sync(IEnumerable<ICheckableRow> shown)
    {
        var next = shown.ToList();
        var keep = next.ToHashSet();
        foreach (var row in _shown)
        {
            row.PropertyChanged -= OnRowChanged;
            if (!keep.Contains(row)) row.IsChecked = false;
        }
        foreach (var row in next) row.PropertyChanged += OnRowChanged;
        _shown = next;
        Update();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ICheckableRow.IsChecked) or nameof(ICheckableRow.CanCheck) or "") Update();
    }

    private List<ICheckableRow> Checked => _shown.Where(r => r.IsChecked && r.CanCheck).ToList();
    private List<ICheckableRow> Checkable => _shown.Where(r => r.CanCheck).ToList();

    public int CheckedCount => Checked.Count;
    public bool HasChecked => CheckedCount > 0;

    public string SelectionText => $"{CheckedCount} {(CheckedCount == 1 ? _singular : _plural)} selected";

    /// <summary>The header checkbox: every checkable shown row, none, or some (null).</summary>
    public bool? AllChecked
    {
        get
        {
            var checkable = Checkable.Count;
            var count = CheckedCount;
            return checkable == 0 || count == 0 ? false : count == checkable ? true : null;
        }
        set
        {
            var check = value ?? true;
            foreach (var row in Checkable) row.IsChecked = check;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    private bool CanRemove => HasChecked && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync()
    {
        var rows = Checked;
        if (rows.Count == 0) return;
        var noun = rows.Count == 1 ? _singular : _plural;
        if (_confirm() is { } confirm && !await confirm(
                $"Remove {rows.Count} {noun}?",
                $"This removes {rows.Count} {noun} from their engines and can't be undone.",
                "Remove", true))
            return;

        IsBusy = true;
        Status = $"Removing {rows.Count} {noun}…";
        try
        {
            var failed = await _remove(rows);
            Status = failed == 0
                ? $"Removed {rows.Count} {noun}."
                : $"Removed {rows.Count - failed} of {rows.Count}; {failed} couldn't be removed (see the rows for why).";
            foreach (var row in rows) row.IsChecked = false;
        }
        catch (Exception ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Clear()
    {
        foreach (var row in _shown) row.IsChecked = false;
    }

    private void Update()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(HasChecked));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(AllChecked));
        RemoveCommand.NotifyCanExecuteChanged();
    }
}
