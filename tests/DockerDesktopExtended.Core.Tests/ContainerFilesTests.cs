using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class ContainerFilesTests
{
    [Fact]
    public void Parses_stat_listing_dirs_first()
    {
        // Lines as produced by: stat -c '%F|%s|%Y|%A|%u|%g|%U|%a|%n'
        const string output =
            "regular file|1024|1764200000|-rw-r--r--|101|101|nginx|644|nginx.conf\n" +
            "directory|4096|1764100000|drwxr-xr-x|0|0|root|755|conf.d\n" +
            "symbolic link|11|1764000000|lrwxrwxrwx|0|0|root|777|current\n" +
            "regular empty file|0|1764000000|-rw-------|0|0|root|600|.secret|with|pipes\n" +
            "garbage line\n";

        var entries = ContainerFiles.ParseListing("/etc/nginx", output);

        Assert.Equal(["conf.d", ".secret|with|pipes", "current", "nginx.conf"], entries.Select(e => e.Name));
        var conf = entries.Single(e => e.Name == "nginx.conf");
        Assert.Equal((FileKind.File, 1024L, 101, 101, "nginx", 420), (conf.Kind, conf.Size, conf.Uid, conf.Gid, conf.Owner, conf.Mode));
        Assert.Equal("/etc/nginx/nginx.conf", conf.Path);
        Assert.Equal(FileKind.Directory, entries[0].Kind);
        Assert.Equal(FileKind.Symlink, entries.Single(e => e.Name == "current").Kind);
        Assert.Equal(FileKind.File, entries.Single(e => e.Name.StartsWith(".secret")).Kind);
    }

    [Theory]
    [InlineData("/", "etc", "/etc")]
    [InlineData("/etc", "nginx", "/etc/nginx")]
    [InlineData("/etc/", "nginx", "/etc/nginx")]
    public void Joins_paths(string dir, string name, string expected) =>
        Assert.Equal(expected, ContainerFiles.Join(dir, name));

    [Theory]
    [InlineData("/etc/nginx/nginx.conf", "/etc/nginx")]
    [InlineData("/etc", "/")]
    [InlineData("/", "/")]
    public void Parent_of(string path, string expected) =>
        Assert.Equal(expected, ContainerFiles.ParentOf(path));

    [Theory]
    [InlineData("/etc/../usr//bin/", "/usr/bin")]
    [InlineData("relative/./path", "/relative/path")]
    [InlineData("/../..", "/")]
    [InlineData(@"\var\log", "/var/log")]
    public void Normalizes(string path, string expected) =>
        Assert.Equal(expected, ContainerFiles.Normalize(path));

    [Theory]
    [InlineData("ok.txt", null)]
    [InlineData("", "Enter a name.")]
    [InlineData("..", "That name isn't allowed.")]
    [InlineData("a/b", "Names can't contain '/'.")]
    public void Validates_names(string name, string? error) =>
        Assert.Equal(error, ContainerFiles.ValidateName(name));
}
