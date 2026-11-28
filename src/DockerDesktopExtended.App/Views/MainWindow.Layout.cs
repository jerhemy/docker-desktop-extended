using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DockerDesktopExtended.App.ViewModels;
using DockerDesktopExtended.Core.Settings;

namespace DockerDesktopExtended.App.Views;

/// <summary>
/// Column behaviour (tree-aware sorting, pinned checkbox and Actions columns) and saving /
/// restoring the window layout between runs.
/// </summary>
public partial class MainWindow
{
    /// <summary>Where layout is saved on close. Null (e.g. in tests) means don't save.</summary>
    public SettingsStore? Settings { get; set; }

    private const string SelectColumnKey = "Select";
    private const string ActionsColumnKey = "Actions";

    private IEnumerable<(string Key, DataGrid Grid)> Grids =>
    [
        ("containers", ContainerGrid), ("images", ImageGrid), ("volumes", VolumeGrid), ("networks", NetworkGrid), ("builds", BuildGrid),
    ];

    /// <summary>Header text without the sort arrow, remembered per column.</summary>
    private readonly Dictionary<DataGridColumn, string> _baseHeaders = new();

    /// <summary>
    /// A stable identity for a column: its sort key, else its header text. The checkbox
    /// column's header is a CheckBox, not text, so it gets a fixed key.
    /// </summary>
    private string ColumnKey(DataGridColumn column) =>
        column.SortMemberPath is { Length: > 0 } path ? path
        : column.Header is string ? BaseHeader(column)
        : SelectColumnKey;

    /// <summary>The original header text, captured before any arrow icon replaces the header.</summary>
    private string BaseHeader(DataGridColumn column)
    {
        if (!_baseHeaders.TryGetValue(column, out var text))
            _baseHeaders[column] = text = column.Header as string ?? "";
        return text;
    }

    /// <summary>
    /// The select-all checkbox sits in a narrow column, but the header template pads its
    /// content and keeps a 32 px slot for the sort arrow, which leaves the box no room.
    /// These columns never sort, so drop both for the header that holds the checkbox.
    /// </summary>
    private void OnHeaderCheckBoxLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.FindAncestorOfType<DataGridColumnHeader>() is not { } header) return;
        header.Padding = new Thickness(0);
        header.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        foreach (var grid in header.GetVisualDescendants().OfType<Grid>())
            if (grid.ColumnDefinitions.Count == 2 && grid.GetVisualDescendants().Contains(box))
                foreach (var column in grid.ColumnDefinitions.Where(c => c.Width.IsAuto))
                    column.MinWidth = 0;
    }

    // ---- Sorting the containers tree ------------------------------------------

    /// <summary>The grid's own sort would break the compose tree; the view model sorts instead.</summary>
    private void OnContainerSorting(object? sender, DataGridColumnEventArgs e)
    {
        e.Handled = true;
        if (_vm is null || e.Column.SortMemberPath is not { Length: > 0 } key) return;
        _vm.CycleContainerSort(key);
        UpdateSortArrows();
    }

    /// <summary>
    /// The sorted column's header gets a drawn arrow icon. (Text arrows like ▼ or ↓ don't
    /// render in the UI font, and the grid's own sort indicator would need its own sorting.)
    /// </summary>
    private void UpdateSortArrows()
    {
        foreach (var column in ContainerGrid.Columns)
        {
            if (column.SortMemberPath is not { Length: > 0 } key) continue;
            var text = BaseHeader(column);
            if (_vm?.ContainerSortKey != key)
            {
                column.Header = text;
                continue;
            }

            var icon = Avalonia.Application.Current?.FindResource(_vm.ContainerSortDescending ? "IconArrowDown" : "IconArrowUp") as Avalonia.Media.Geometry;
            column.Header = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                    new PathIcon { Data = icon, Width = 10, Height = 10, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                },
            };
        }
    }

    /// <summary>Checkbox column stays first and Actions stays last, whatever is dragged around them.</summary>
    private void OnColumnReordered(object? sender, DataGridColumnEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        Dispatcher.UIThread.Post(() => PinEdgeColumns(grid));
    }

    private void PinEdgeColumns(DataGrid grid)
    {
        if (grid.Columns.FirstOrDefault(c => ColumnKey(c) == SelectColumnKey) is { DisplayIndex: not 0 } select)
            select.DisplayIndex = 0;
        if (grid.Columns.FirstOrDefault(c => ColumnKey(c) == ActionsColumnKey) is { } actions && actions.DisplayIndex != grid.Columns.Count - 1)
            actions.DisplayIndex = grid.Columns.Count - 1;
    }

    // ---- Settings -----------------------------------------------------------------

    /// <summary>Call before the window is shown.</summary>
    public void ApplySettings(AppSettings s)
    {
        if (s.Window is { Width: > 200, Height: > 200 } w)
        {
            Width = w.Width;
            Height = w.Height;
            // Only restore the position if it's still on a connected screen.
            var center = new PixelPoint(w.X + (int)(w.Width / 2), w.Y + (int)(w.Height / 2));
            if (Screens.All.Any(sc => sc.WorkingArea.Contains(center)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(w.X, w.Y);
            }
            if (w.Maximized) WindowState = WindowState.Maximized;
        }

        if (s.SidebarWidth is > 150 and < 800 and var sidebar)
            RootGrid.ColumnDefinitions[0].Width = new GridLength(sidebar);
        if (s.PaneHeight is > 80 and var pane) _paneHeight = pane;

        foreach (var (key, grid) in Grids)
        {
            if (!s.Columns.TryGetValue(key, out var saved)) continue;
            var byKey = grid.Columns.ToDictionary(ColumnKey);

            foreach (var c in saved)
            {
                // Actions and the checkbox column size themselves; everything else is the user's.
                if (c.Header is SelectColumnKey or ActionsColumnKey || !byKey.TryGetValue(c.Header, out var column)) continue;
                if (Enum.TryParse<DataGridLengthUnitType>(c.Unit, out var unit) && c.Width > 0)
                    column.Width = new DataGridLength(c.Width, unit);
            }
            foreach (var c in saved.OrderBy(c => c.DisplayIndex))
            {
                if (byKey.TryGetValue(c.Header, out var column) && c.DisplayIndex < grid.Columns.Count)
                    column.DisplayIndex = c.DisplayIndex;
            }
            PinEdgeColumns(grid);
        }

        if (_vm is not null) _vm.ApplySettings(s);
        UpdateSortArrows();
    }

    private AppSettings CaptureSettings()
    {
        var s = Settings?.Load() ?? new AppSettings();

        var maximized = WindowState == WindowState.Maximized;
        // When maximized, keep the last normal size so un-maximizing next time looks right.
        s.Window = maximized && s.Window is not null
            ? new WindowSettings { X = s.Window.X, Y = s.Window.Y, Width = s.Window.Width, Height = s.Window.Height, Maximized = true }
            : new WindowSettings { X = Position.X, Y = Position.Y, Width = Bounds.Width, Height = Bounds.Height, Maximized = maximized };

        s.SidebarWidth = RootGrid.ColumnDefinitions[0].ActualWidth;
        var paneRow = MainArea.RowDefinitions[3];
        s.PaneHeight = paneRow.ActualHeight > 80 ? paneRow.ActualHeight : _paneHeight;

        s.Columns = Grids.ToDictionary(g => g.Key, g => g.Grid.Columns.Select(c => new ColumnSettings
        {
            Header = ColumnKey(c),
            Width = c.Width.Value,
            Unit = c.Width.UnitType.ToString(),
            DisplayIndex = c.DisplayIndex,
        }).ToList());

        _vm?.CaptureSettings(s);
        return s;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) Settings?.Save(CaptureSettings());
    }
}
