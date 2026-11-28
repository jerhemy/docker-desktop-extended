using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>One row in the file browser.</summary>
public sealed record FileRow(ContainerFileEntry Entry)
{
    public string Name => Entry.Name;
    public bool IsDirectory => Entry.IsDirectory;
    public bool IsFile => Entry.Kind == FileKind.File;
    public bool IsSymlink => Entry.Kind == FileKind.Symlink;
    public long Size => Entry.IsDirectory ? -1 : Entry.Size;
    public string SizeText => Entry.IsDirectory ? "" : Formatting.Bytes(Entry.Size);
    public DateTimeOffset Modified => Entry.Modified;
    public string ModifiedText => Entry.Modified.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public string Permissions => Entry.Permissions;
    public string Owner => Entry.Owner == Entry.Uid.ToString() ? Entry.Owner : $"{Entry.Owner} ({Entry.Uid})";
}

/// <summary>
/// Browse and change files in one container: navigate, upload, new file/folder, edit text
/// files, rename, download and delete. Listing and changes need the container running.
/// </summary>
public partial class FileBrowserViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public FileBrowserViewModel(MainWindowViewModel main, ContainerViewModel container)
    {
        _main = main;
        Container = container;
    }

    public ContainerViewModel Container { get; }

    private ContainerFiles? Files => Container.Owner.Client is { } c ? new ContainerFiles(c, Container.Id) : null;

    public ObservableCollection<FileRow> Entries { get; } = [];

    [ObservableProperty] public partial string CurrentPath { get; set; } = "/";

    /// <summary>What's typed in the path box; Enter navigates there.</summary>
    [ObservableProperty] public partial string PathInput { get; set; } = "/";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(EditCommand), nameof(RenameCommand), nameof(DeleteCommand))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial FileRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    [ObservableProperty] public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    [ObservableProperty] public partial bool StatusIsError { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);
    public bool HasLoaded { get; private set; }

    public string NotRunningText => $"{Container.Name} isn't running. Start it to browse its files.";

    // ---- Navigation -----------------------------------------------------------

    public Task OpenAsync() => HasLoaded ? Task.CompletedTask : NavigateAsync(CurrentPath);

    [RelayCommand]
    private Task Refresh() => NavigateAsync(CurrentPath);

    [RelayCommand]
    private Task Up() => NavigateAsync(ContainerFiles.ParentOf(CurrentPath));

    [RelayCommand]
    private Task GoToPath() => NavigateAsync(PathInput);

    /// <summary>Double-click: folders open, text files open in the editor.</summary>
    [RelayCommand]
    private Task Activate(FileRow? row) => row switch
    {
        null => Task.CompletedTask,
        { IsDirectory: true } d => NavigateAsync(d.Entry.Path),
        { IsSymlink: true } l => NavigateAsync(l.Entry.Path), // dirs follow; a file link just fails to list
        _ => EditAsync(),
    };

    public async Task NavigateAsync(string path)
    {
        if (!Container.IsRunning) { Fail(NotRunningText); return; }
        if (Files is not { } files) return;

        var target = ContainerFiles.Normalize(path);
        IsBusy = true;
        try
        {
            var listing = await files.ListAsync(target);
            Entries.Clear();
            foreach (var e in listing) Entries.Add(new FileRow(e));
            CurrentPath = target;
            PathInput = target;
            HasLoaded = true;
            Info($"{listing.Count} item(s)");
        }
        catch (Exception ex)
        {
            PathInput = CurrentPath;
            Fail(DockerEngineClient.Describe(ex));
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Changes --------------------------------------------------------------

    [RelayCommand]
    private async Task Upload()
    {
        if (Files is not { } files || _main.PickFilesToOpen is null) return;
        var picked = await _main.PickFilesToOpen($"Upload to {CurrentPath}");
        if (picked.Count == 0) return;

        await RunAsync($"Uploading {picked.Count} file(s)…", async () =>
        {
            var existing = Entries.Select(e => e.Name).ToHashSet();
            var overwrites = picked.Select(Path.GetFileName).Where(n => existing.Contains(n!)).ToList();
            if (overwrites.Count > 0 && !await Ask("Replace files?", $"{string.Join(", ", overwrites)} already exist in {CurrentPath} and will be replaced.", "Replace", true))
                return null;
            var (uid, gid) = await files.OwnerOfAsync(CurrentPath);
            await files.UploadFilesAsync(CurrentPath, picked, uid, gid);
            return $"Uploaded {picked.Count} file(s).";
        });
    }

    [RelayCommand]
    private async Task NewFolder()
    {
        if (Files is not { } files || await PromptName("New folder", "Folder name:", "") is not { } name) return;
        await RunAsync("Creating folder…", async () =>
        {
            await files.CreateDirectoryAsync(ContainerFiles.Join(CurrentPath, name));
            return $"Created {name}/.";
        });
    }

    [RelayCommand]
    private async Task NewFile()
    {
        if (Files is not { } files || await PromptName("New file", "File name:", "") is not { } name) return;
        if (Entries.Any(e => e.Name == name)) { Fail($"{name} already exists."); return; }
        await RunAsync("Creating file…", async () =>
        {
            var (uid, gid) = await files.OwnerOfAsync(CurrentPath);
            await files.CreateEmptyFileAsync(CurrentPath, name, uid, gid);
            return $"Created {name}.";
        });
    }

    private bool CanActOnFile => Selected is { IsFile: true };
    private bool CanActOnAny => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanActOnFile))]
    private async Task EditAsync()
    {
        if (Selected is not { IsFile: true } row || Files is not { } files || _main.ShowDocument is null) return;
        var entry = row.Entry;
        if (entry.Size > ContainerFiles.MaxEditableBytes)
        {
            Fail($"{entry.Name} is {Formatting.Bytes(entry.Size)}, too big to edit here. Download it instead.");
            return;
        }
        _main.ShowDocument(new TextDocumentViewModel(
            entry.Path, $"{Container.Name} · {Container.ContextName} · {entry.Permissions} {row.Owner}",
            () => files.ReadTextAsync(entry),
            async text =>
            {
                await files.WriteTextAsync(entry, text);
                await NavigateAsync(CurrentPath);
            }));
    }

    [RelayCommand(CanExecute = nameof(CanActOnAny))]
    private async Task Download()
    {
        if (Selected is not { } row || Files is not { } files || _main.PickFileToSave is null) return;
        var suggested = row.IsDirectory ? row.Name + ".tar" : row.Name;
        if (await _main.PickFileToSave($"Download {row.Name}", suggested) is not { } local) return;
        await RunAsync($"Downloading {row.Name}…", async () =>
        {
            await files.DownloadAsync(row.Entry, local);
            return $"Saved to {local}.";
        }, refresh: false);
    }

    [RelayCommand(CanExecute = nameof(CanActOnAny))]
    private async Task Rename()
    {
        if (Selected is not { } row || Files is not { } files || await PromptName("Rename", $"New name for {row.Name}:", row.Name) is not { } name) return;
        if (name == row.Name) return;
        await RunAsync("Renaming…", async () =>
        {
            await files.RenameAsync(row.Entry.Path, ContainerFiles.Join(CurrentPath, name));
            return $"Renamed to {name}.";
        });
    }

    [RelayCommand(CanExecute = nameof(CanActOnAny))]
    private async Task Delete()
    {
        if (Selected is not { } row || Files is not { } files) return;
        var what = row.IsDirectory ? $"the folder {row.Entry.Path} and everything in it" : row.Entry.Path;
        if (!await Ask($"Delete {row.Name}?", $"This permanently deletes {what} from {Container.Name}. It can't be undone.", "Delete", true)) return;
        await RunAsync("Deleting…", async () =>
        {
            await files.DeleteAsync(row.Entry.Path);
            return $"Deleted {row.Name}.";
        });
    }

    // ---- Plumbing -------------------------------------------------------------

    private async Task RunAsync(string busyText, Func<Task<string?>> action, bool refresh = true)
    {
        if (!Container.IsRunning) { Fail(NotRunningText); return; }
        IsBusy = true;
        Info(busyText);
        try
        {
            var done = await action();
            if (done is null) { Status = null; return; }
            if (refresh) await NavigateAsync(CurrentPath);
            Info(done);
        }
        catch (Exception ex)
        {
            Fail(DockerEngineClient.Describe(ex));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<string?> PromptName(string title, string message, string initial)
    {
        if (_main.PromptText is null) return null;
        var name = (await _main.PromptText(title, message, initial))?.Trim();
        if (name is null) return null;
        if (Core.Engine.ContainerFiles.ValidateName(name) is { } error) { Fail(error); return null; }
        return name;
    }

    private Task<bool> Ask(string title, string message, string confirm, bool destructive) =>
        _main.Confirm?.Invoke(title, message, confirm, destructive) ?? Task.FromResult(false);

    private void Info(string text) { StatusIsError = false; Status = text; }
    private void Fail(string text) { StatusIsError = true; Status = text; }
}
