using System.Collections.ObjectModel;
using System.Threading.Channels;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.App.ViewModels;

/// <summary>A container that can be added to the merged log view.</summary>
public partial class LogSourceViewModel(ContainerViewModel container, Action<LogSourceViewModel> toggled) : ObservableObject
{
    public ContainerViewModel Container { get; } = container;
    public string Name => Container.Name;
    public string ContextName => Container.ContextName;
    public bool IsRunning => Container.IsRunning;

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial IBrush Color { get; set; } = Brushes.Gray;

    internal CancellationTokenSource? Stream { get; set; }

    partial void OnIsSelectedChanged(bool value) => toggled(this);
}

public sealed record MergedLogLine(DateTimeOffset? Time, LogSourceViewModel Source, string Text, bool IsStdErr)
{
    public string TimeText => Time is { } t ? t.LocalDateTime.ToString("HH:mm:ss.fff") : "";
    public string SourceName => Source.Name;
    public IBrush SourceColor => Source.Color;
}

/// <summary>
/// The Logs page: live logs from several containers (any contexts) interleaved by timestamp,
/// each line tagged with a coloured container name, with a text filter.
/// </summary>
public partial class MergedLogsViewModel : ObservableObject, IDisposable
{
    private const int MaxLines = 20_000;
    private const int InitialTail = 200;
    private const int MaxSources = 12;

    private static readonly IBrush[] Palette = new[]
    {
        "#2563EB", "#16A34A", "#D97706", "#9333EA", "#DC2626", "#0891B2", "#DB2777", "#65A30D", "#7C3AED", "#EA580C", "#0D9488", "#4F46E5",
    }.Select(c => (IBrush)new SolidColorBrush(Avalonia.Media.Color.Parse(c))).ToArray();

    private readonly Channel<MergedLogLine> _incoming = Channel.CreateUnbounded<MergedLogLine>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<MergedLogLine> _all = [];
    private readonly CancellationTokenSource _lifetime = new();
    private int _nextColor;

    public MergedLogsViewModel() => _ = PumpAsync(_lifetime.Token);

    public ObservableCollection<LogSourceViewModel> Sources { get; } = [];

    /// <summary>Lines passing the filter, in time order.</summary>
    public ObservableCollection<MergedLogLine> Lines { get; } = [];

    /// <summary>Raised after lines are added; the view scrolls to the end when following.</summary>
    public event EventHandler? LinesAppended;

    [ObservableProperty] public partial bool Follow { get; set; } = true;

    [ObservableProperty] public partial string Filter { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    public bool HasStatus => !string.IsNullOrEmpty(Status);

    public int SelectedCount => Sources.Count(s => s.IsSelected);
    public bool HasSelection => SelectedCount > 0;
    public string Summary => HasSelection ? $"{SelectedCount} container(s) · {Lines.Count:N0} lines" : "Pick containers on the left to stream their logs here.";

    partial void OnFilterChanged(string value) => ApplyFilter();

    /// <summary>Keeps the source list in step with the containers in scope (selection survives).</summary>
    public void SyncSources(IEnumerable<ContainerViewModel> containers)
    {
        var wanted = containers.OrderByDescending(c => c.IsRunning).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var byContainer = Sources.ToDictionary(s => s.Container);
        foreach (var gone in Sources.Where(s => !wanted.Contains(s.Container)).ToList())
        {
            gone.IsSelected = false;
            Sources.Remove(gone);
        }
        var ordered = wanted.Select(c => byContainer.TryGetValue(c, out var s) ? s : new LogSourceViewModel(c, OnToggled)).ToList();
        CollectionSync.InPlace(Sources, ordered);
        RaiseSummary();
    }

    [RelayCommand]
    private void SelectRunning()
    {
        foreach (var s in Sources.Where(s => s.IsRunning).Take(MaxSources)) s.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var s in Sources.Where(s => s.IsSelected)) s.IsSelected = false;
    }

    [RelayCommand]
    private void Clear()
    {
        _all.Clear();
        Lines.Clear();
        RaiseSummary();
    }

    private void OnToggled(LogSourceViewModel source)
    {
        if (source.IsSelected)
        {
            if (SelectedCount > MaxSources)
            {
                Status = $"Up to {MaxSources} containers at once (each is a live connection).";
                source.IsSelected = false;
                return;
            }
            Status = null;
            source.Color = Palette[_nextColor++ % Palette.Length];
            StartStream(source);
        }
        else
        {
            source.Stream?.Cancel();
            source.Stream = null;
            // Drop that container's lines so the view shows only what's selected.
            _all.RemoveAll(l => l.Source == source);
            ApplyFilter();
        }
        RaiseSummary();
    }

    private void StartStream(LogSourceViewModel source)
    {
        if (source.Container.Owner.Client is not { } client) return;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        source.Stream = cts;
        var id = source.Container.Id;
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var line in client.StreamLogsAsync(id, InitialTail, follow: true, cts.Token, timestamps: true))
                {
                    var (time, text) = LogStreamReader.SplitTimestamp(line.Text);
                    _incoming.Writer.TryWrite(new MergedLogLine(time, source, text, line.IsStdErr));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _incoming.Writer.TryWrite(new MergedLogLine(DateTimeOffset.UtcNow, source, $"[log stream error: {DockerEngineClient.Describe(ex)}]", true));
            }
        });
    }

    /// <summary>UI-thread consumer: batches lines ~10×/s and inserts each in time order.</summary>
    private async Task PumpAsync(CancellationToken ct)
    {
        var batch = new List<MergedLogLine>(512);
        try
        {
            while (await _incoming.Reader.WaitToReadAsync(ct))
            {
                await Task.Delay(100, ct); // let a burst (e.g. the initial tail of several containers) arrive
                batch.Clear();
                while (batch.Count < 5_000 && _incoming.Reader.TryRead(out var l))
                    if (l.Source.IsSelected) batch.Add(l);
                if (batch.Count > 0) Append(batch);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Append(List<MergedLogLine> batch)
    {
        batch.Sort(CompareTime);
        var filter = Filter.Trim();
        var appendedAtEnd = true;
        foreach (var line in batch)
        {
            // Usually newest: append. Initial tails of older lines get inserted in place.
            var at = InsertIndex(_all, line);
            _all.Insert(at, line);
            if (!Matches(line, filter)) continue;
            var viewAt = InsertIndex(Lines, line);
            if (viewAt != Lines.Count) appendedAtEnd = false;
            Lines.Insert(viewAt, line);
        }

        var overflow = _all.Count - MaxLines;
        if (overflow > 0)
        {
            var dropped = _all.Take(overflow).ToHashSet();
            _all.RemoveRange(0, overflow);
            while (Lines.Count > 0 && dropped.Contains(Lines[0])) Lines.RemoveAt(0);
        }

        RaiseSummary();
        if (appendedAtEnd || Follow) LinesAppended?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyFilter()
    {
        var filter = Filter.Trim();
        Lines.Clear();
        foreach (var l in _all.Where(l => Matches(l, filter))) Lines.Add(l);
        RaiseSummary();
        LinesAppended?.Invoke(this, EventArgs.Empty);
    }

    private static bool Matches(MergedLogLine l, string filter) =>
        filter.Length == 0 ||
        l.Text.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        l.Source.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

    private static int CompareTime(MergedLogLine a, MergedLogLine b) =>
        (a.Time ?? DateTimeOffset.MaxValue).CompareTo(b.Time ?? DateTimeOffset.MaxValue);

    /// <summary>Position after the last line not newer than <paramref name="line"/> (scanning from the end).</summary>
    private static int InsertIndex(IList<MergedLogLine> list, MergedLogLine line)
    {
        var i = list.Count;
        while (i > 0 && CompareTime(list[i - 1], line) > 0) i--;
        return i;
    }

    private void RaiseSummary()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(Summary));
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        foreach (var s in Sources) s.Stream?.Cancel();
    }
}
