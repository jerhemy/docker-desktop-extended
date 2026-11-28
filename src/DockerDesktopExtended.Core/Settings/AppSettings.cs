using System.Text.Json;
using System.Text.Json.Serialization;

namespace DockerDesktopExtended.Core.Settings;

/// <summary>Everything the app remembers between runs. All fields are optional: missing means "default".</summary>
public sealed class AppSettings
{
    public WindowSettings? Window { get; set; }

    /// <summary>Width of the contexts sidebar, in pixels.</summary>
    public double? SidebarWidth { get; set; }

    /// <summary>Height of the logs/shell pane when open, in pixels.</summary>
    public double? PaneHeight { get; set; }

    /// <summary>Context name selected in the sidebar; null means "All contexts".</summary>
    public string? SelectedContext { get; set; }

    public int SelectedTab { get; set; }
    public bool ShowStopped { get; set; } = true;

    /// <summary>Containers tab sort column (SortMemberPath), or null for the default order.</summary>
    public string? ContainerSortKey { get; set; }
    public bool ContainerSortDescending { get; set; }

    /// <summary>Per grid ("containers", "images", …): each column's width and position, keyed by header.</summary>
    public Dictionary<string, List<ColumnSettings>> Columns { get; set; } = [];
}

public sealed class WindowSettings
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

public sealed class ColumnSettings
{
    public string Header { get; set; } = "";
    /// <summary>Width value; its meaning depends on <see cref="Unit"/> (pixels, or a star weight).</summary>
    public double Width { get; set; }
    /// <summary>"Pixel", "Star", "Auto", … (Avalonia's DataGridLengthUnitType name).</summary>
    public string Unit { get; set; } = "Pixel";
    public int DisplayIndex { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Reads and writes settings.json in the user's app-data folder
/// (%APPDATA%\DockerDesktopExtended on Windows, ~/.config/DockerDesktopExtended on Linux,
/// ~/Library/Application Support/DockerDesktopExtended on macOS).
/// </summary>
public sealed class SettingsStore
{
    private static string AppDataFile(string folder) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), folder, "settings.json");

    /// <param name="path">Where settings live; defaults to the app-data folder.</param>
    /// <param name="legacyPath">
    /// Read when <paramref name="path"/> doesn't exist yet. Defaults to the folder used before the
    /// app was renamed (DockerContexts), so an upgrade keeps its layout; the next save moves it over.
    /// </param>
    public SettingsStore(string? path = null, string? legacyPath = null)
    {
        FilePath = path ?? AppDataFile("DockerDesktopExtended");
        LegacyFilePath = legacyPath ?? (path is null ? AppDataFile("DockerContexts") : null);
    }

    public string FilePath { get; }
    public string? LegacyFilePath { get; }

    /// <summary>Never throws: a missing, unreadable or corrupt file just means defaults.</summary>
    public AppSettings Load()
    {
        try
        {
            var source = File.Exists(FilePath) ? FilePath
                : LegacyFilePath is { } legacy && File.Exists(legacy) ? legacy
                : null;
            if (source is null) return new AppSettings();
            return JsonSerializer.Deserialize(File.ReadAllText(source), SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// Writes to a temp file and swaps it in, so a crash mid-write can't leave a half-written
    /// file behind. Failures are swallowed: losing layout is better than failing to close.
    /// </summary>
    public bool Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsJsonContext.Default.AppSettings));
            File.Move(temp, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
