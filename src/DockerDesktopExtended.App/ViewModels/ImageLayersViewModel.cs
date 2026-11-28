using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>One row in the layers window (one build step of the image).</summary>
public sealed record LayerRow(int Step, ImageHistoryItem Item)
{
    public long Size => Item.Size;
    public string SizeText => Item.IsEmpty ? "—" : Formatting.Bytes(Item.Size);
    public DateTimeOffset Created => Item.CreatedAt;
    public string CreatedText => Item.Created > 0 ? Formatting.Ago(Item.CreatedAt) : "";
    public string Instruction => Item.Instruction;
    /// <summary>First word of the instruction (RUN, COPY, ENV, …), for a quick scan down the list.</summary>
    public string Kind => Instruction.Split(' ', 2)[0] is var k && k.Length > 0 && k.All(char.IsUpper) ? k : "";
    public bool IsEmpty => Item.IsEmpty;
    public string Comment => Item.Comment;
}

/// <summary>The "image layers" window: build steps from <c>docker history</c> plus key config from inspect.</summary>
public partial class ImageLayersViewModel : ObservableObject
{
    private readonly DockerEngineClient _client;
    private readonly string _imageRef;

    public ImageLayersViewModel(DockerEngineClient client, string imageRef, string displayName, string contextName)
    {
        _client = client;
        _imageRef = imageRef;
        DisplayName = displayName;
        ContextName = contextName;
    }

    public string DisplayName { get; }
    public string ContextName { get; }
    public string Title => $"{DisplayName} · {ContextName}";

    public ObservableCollection<LayerRow> Layers { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty] public partial bool IsLoading { get; set; } = true;

    // Summary
    [ObservableProperty] public partial string ShortId { get; set; } = "";
    [ObservableProperty] public partial string SizeText { get; set; } = "";
    [ObservableProperty] public partial string CreatedText { get; set; } = "";
    [ObservableProperty] public partial string Platform { get; set; } = "";
    [ObservableProperty] public partial string LayersText { get; set; } = "";
    [ObservableProperty] public partial string Entrypoint { get; set; } = "";
    [ObservableProperty] public partial string Command { get; set; } = "";
    [ObservableProperty] public partial string WorkingDir { get; set; } = "";
    [ObservableProperty] public partial string User { get; set; } = "";
    [ObservableProperty] public partial string Ports { get; set; } = "";
    [ObservableProperty] public partial string Tags { get; set; } = "";
    [ObservableProperty] public partial string EnvText { get; set; } = "";

    /// <summary>The layer picked in the list; its full instruction is shown below it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedLayer))]
    public partial LayerRow? SelectedLayer { get; set; }

    public bool HasSelectedLayer => SelectedLayer is not null;

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var inspectTask = _client.InspectImageAsync(_imageRef);
            var historyTask = _client.GetImageHistoryAsync(_imageRef);
            await Task.WhenAll(inspectTask, historyTask);
            var inspect = inspectTask.Result;
            var history = historyTask.Result;

            ShortId = inspect.Id.StartsWith("sha256:", StringComparison.Ordinal) ? inspect.Id[7..19] : inspect.Id;
            SizeText = Formatting.Bytes(inspect.Size);
            CreatedText = inspect.Created is { } c ? $"{Formatting.Ago(c)} ({c.LocalDateTime:yyyy-MM-dd HH:mm})" : "";
            Platform = string.Join("/", new[] { inspect.Os, inspect.Architecture, inspect.Variant }.Where(p => !string.IsNullOrEmpty(p)));
            Entrypoint = ImageHistory.JoinCommand(inspect.Config?.Entrypoint);
            Command = ImageHistory.JoinCommand(inspect.Config?.Cmd);
            WorkingDir = inspect.Config?.WorkingDir ?? "";
            User = inspect.Config?.User is { Length: > 0 } u ? u : "root (default)";
            Ports = string.Join(", ", (inspect.Config?.ExposedPorts ?? []).Keys.Order());
            Tags = string.Join(", ", inspect.RepoTags ?? []);
            EnvText = string.Join("\n", inspect.Config?.Env ?? []);

            // The engine lists newest first; show base-first, like reading the Dockerfile.
            var steps = history.Reverse().ToList();
            Layers.Clear();
            for (var i = 0; i < steps.Count; i++) Layers.Add(new LayerRow(i + 1, steps[i]));
            var withData = steps.Count(s => !s.IsEmpty);
            LayersText = $"{steps.Count} steps · {withData} with data ({inspect.RootFs?.Layers?.Length ?? withData} filesystem layers)";
            SelectedLayer = Layers.LastOrDefault(l => !l.IsEmpty) ?? Layers.LastOrDefault();
        }
        catch (Exception ex)
        {
            Error = DockerEngineClient.Describe(ex);
        }
        finally
        {
            IsLoading = false;
        }
    }
}
