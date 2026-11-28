using DockerDesktopExtended.Core.Settings;

namespace DockerDesktopExtended.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dockerctx-settings-").FullName;
    private string PathIn(string name) => Path.Combine(_dir, name);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var s = new SettingsStore(PathIn("none/settings.json")).Load();

        Assert.Null(s.Window);
        Assert.True(s.ShowStopped);
        Assert.Empty(s.Columns);
    }

    [Fact]
    public void Corrupt_file_gives_defaults()
    {
        File.WriteAllText(PathIn("settings.json"), "{ this is not json");

        Assert.True(new SettingsStore(PathIn("settings.json")).Load().ShowStopped);
    }

    [Fact]
    public void Round_trips_everything_and_creates_the_folder()
    {
        var store = new SettingsStore(PathIn("nested/dir/settings.json"));
        var saved = new AppSettings
        {
            Window = new WindowSettings { X = 10, Y = 20, Width = 1400, Height = 900, Maximized = true },
            SidebarWidth = 320,
            PaneHeight = 410,
            SelectedContext = "ai-server",
            SelectedTab = 2,
            ShowStopped = false,
            Columns = new()
            {
                ["containers"] = [new ColumnSettings { Header = "Image", Width = 270, Unit = "Pixel", DisplayIndex = 3 }],
            },
        };

        Assert.True(store.Save(saved));
        var loaded = store.Load();

        Assert.Equal(1400, loaded.Window!.Width);
        Assert.True(loaded.Window.Maximized);
        Assert.Equal(320, loaded.SidebarWidth);
        Assert.Equal(410, loaded.PaneHeight);
        Assert.Equal("ai-server", loaded.SelectedContext);
        Assert.Equal(2, loaded.SelectedTab);
        Assert.False(loaded.ShowStopped);
        var col = Assert.Single(loaded.Columns["containers"]);
        Assert.Equal(("Image", 270d, "Pixel", 3), (col.Header, col.Width, col.Unit, col.DisplayIndex));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Older_file_with_fewer_fields_still_loads()
    {
        File.WriteAllText(PathIn("settings.json"), """{ "SelectedTab": 1 }""");

        var s = new SettingsStore(PathIn("settings.json")).Load();

        Assert.Equal(1, s.SelectedTab);
        Assert.True(s.ShowStopped);
        Assert.Empty(s.Columns);
    }

    [Fact]
    public void Settings_from_before_the_rename_are_read_until_the_first_save()
    {
        Directory.CreateDirectory(PathIn("old"));
        File.WriteAllText(PathIn("old/settings.json"), """{ "SelectedTab": 3, "ShowStopped": false }""");
        var store = new SettingsStore(PathIn("new/settings.json"), PathIn("old/settings.json"));

        var s = store.Load();
        Assert.Equal(3, s.SelectedTab);
        Assert.False(s.ShowStopped);

        s.SelectedTab = 4;
        Assert.True(store.Save(s));
        Assert.True(File.Exists(store.FilePath));
        Assert.Equal(4, store.Load().SelectedTab); // the new file wins once it exists
    }

    [Fact]
    public void An_explicit_path_has_no_legacy_fallback()
    {
        Assert.Null(new SettingsStore(PathIn("settings.json")).LegacyFilePath);
        Assert.EndsWith(Path.Combine("DockerDesktopExtended", "settings.json"), new SettingsStore().FilePath);
        Assert.EndsWith(Path.Combine("DockerContexts", "settings.json"), new SettingsStore().LegacyFilePath);
    }
}
