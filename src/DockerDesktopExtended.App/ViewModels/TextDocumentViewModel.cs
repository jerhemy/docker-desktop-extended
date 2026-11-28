using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>
/// A text window: read-only (build logs) or editable (a file in a container). Editable
/// when a save function is given.
/// </summary>
public partial class TextDocumentViewModel : ObservableObject
{
    private readonly Func<Task<string>> _load;
    private readonly Func<string, Task>? _save;
    private string _savedText = "";

    public TextDocumentViewModel(string title, string subtitle, Func<Task<string>> load, Func<string, Task>? save = null)
    {
        Title = title;
        Subtitle = subtitle;
        _load = load;
        _save = save;
    }

    public string Title { get; }
    public string Subtitle { get; }
    public bool IsEditable => _save is not null;
    public bool IsReadOnly => !IsEditable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(WindowTitle))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Text { get; set; } = "";

    public bool IsDirty => IsEditable && Text != _savedText;
    public string WindowTitle => (IsDirty ? "● " : "") + Title;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsBusy { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    [ObservableProperty] public partial bool StatusIsError { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    /// <summary>Set by the window: closes it.</summary>
    public Action? Close { get; set; }

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            var text = await _load();
            _savedText = text;
            Text = text;
            Status = null;
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            Status = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanSave => IsDirty && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_save is null) return;
        IsBusy = true;
        try
        {
            await _save(Text);
            _savedText = Text;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(WindowTitle));
            StatusIsError = false;
            Status = $"Saved {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            StatusIsError = true;
            Status = $"Save failed: {DockerEngineClient.Describe(ex)}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CloseWindow() => Close?.Invoke();
}
