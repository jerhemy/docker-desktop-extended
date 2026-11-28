using Avalonia.Data.Converters;

namespace DockerDesktopExtended.App.ViewModels;

public static class EditorConverters
{
    /// <summary>SSH defaults to 22; TCP has no safe default (2376 with TLS, 2375 without).</summary>
    public static readonly IValueConverter PortPlaceholder =
        new FuncValueConverter<bool, string>(isSsh => isSsh ? "22" : "2376");
}
