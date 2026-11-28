using System.Formats.Tar;
using System.Text;

namespace DockerDesktopExtended.Core.Engine;

public enum FileKind { File, Directory, Symlink, Other }

/// <summary>One entry in a container directory listing.</summary>
public sealed record ContainerFileEntry(
    string Name, string Path, FileKind Kind, long Size, DateTimeOffset Modified,
    string Permissions, int Uid, int Gid, string Owner, int Mode)
{
    public bool IsDirectory => Kind == FileKind.Directory;
}

/// <summary>
/// Browsing and changing files in a container. The Engine API can copy files in and out
/// (tar archives) but can't list a directory or delete anything, so those run small POSIX
/// commands in the container (BusyBox and GNU coreutils both support them).
/// </summary>
public sealed class ContainerFiles(DockerEngineClient client, string containerId)
{
    /// <summary>Largest file the editor opens; bigger ones are download-only.</summary>
    public const long MaxEditableBytes = 2 * 1024 * 1024;

    // One stat line per entry: type|size|mtime|perms|uid|gid|user|name. Name last, since it may contain '|'.
    // .[!.]* and ..?* catch dotfiles without matching . and ..; unmatched globs are skipped.
    private const string ListScript =
        "cd -- \"$1\" 2>/dev/null || { echo \"No such directory: $1\" >&2; exit 3; }; " +
        "for f in .[!.]* ..?* *; do [ -e \"$f\" ] || [ -L \"$f\" ] || continue; " +
        "stat -c '%F|%s|%Y|%A|%u|%g|%U|%a|%n' -- \"$f\"; done";

    public async Task<IReadOnlyList<ContainerFileEntry>> ListAsync(string directory, CancellationToken ct = default)
    {
        var result = await client.RunExecAsync(containerId, ["sh", "-c", ListScript, "sh", directory], ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(FirstLine(result.StdErr) ?? $"Listing failed (exit {result.ExitCode}).");
        return ParseListing(directory, result.StdOut);
    }

    public static IReadOnlyList<ContainerFileEntry> ParseListing(string directory, string output)
    {
        var entries = new List<ContainerFileEntry>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('|', 9);
            if (parts.Length < 9) continue;
            var kind = parts[0] switch
            {
                "directory" => FileKind.Directory,
                "symbolic link" => FileKind.Symlink,
                "regular file" or "regular empty file" => FileKind.File,
                _ => FileKind.Other,
            };
            long.TryParse(parts[1], out var size);
            long.TryParse(parts[2], out var mtime);
            int.TryParse(parts[4], out var uid);
            int.TryParse(parts[5], out var gid);
            var mode = Convert.ToInt32(parts[7].Length is > 0 and <= 4 && parts[7].All(char.IsAsciiDigit) ? parts[7] : "644", 8);
            var name = parts[8];
            entries.Add(new ContainerFileEntry(name, Join(directory, name), kind, size,
                DateTimeOffset.FromUnixTimeSeconds(mtime), parts[3], uid, gid, parts[6], mode));
        }
        return entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task DeleteAsync(string path, CancellationToken ct = default) =>
        RunChecked(["rm", "-rf", "--", RequireNotRoot(path)], ct);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        RunChecked(["mkdir", "-p", "--", path], ct);

    public Task RenameAsync(string from, string to, CancellationToken ct = default) =>
        RunChecked(["mv", "-n", "--", RequireNotRoot(from), to], ct);

    /// <summary>Copies a file or directory out. A single file is unpacked; a directory stays a .tar.</summary>
    public async Task DownloadAsync(ContainerFileEntry entry, string localPath, CancellationToken ct = default)
    {
        await using var tar = await client.GetArchiveAsync(containerId, entry.Path, ct).ConfigureAwait(false);
        await using var output = File.Create(localPath);
        if (entry.IsDirectory)
        {
            await tar.CopyToAsync(output, ct).ConfigureAwait(false);
            return;
        }
        var file = await FirstRegularFileAsync(tar, ct).ConfigureAwait(false)
                   ?? throw new InvalidDataException($"{entry.Path} came back with no file content.");
        await file.CopyToAsync(output, ct).ConfigureAwait(false);
    }

    /// <summary>Reads a text file for the editor. Fails for binary or oversized files.</summary>
    public async Task<string> ReadTextAsync(ContainerFileEntry entry, CancellationToken ct = default)
    {
        if (entry.Size > MaxEditableBytes)
            throw new InvalidOperationException($"{entry.Name} is {Formatting.Bytes(entry.Size)}; files over {Formatting.Bytes(MaxEditableBytes)} can be downloaded but not edited here.");

        await using var tar = await client.GetArchiveAsync(containerId, entry.Path, ct).ConfigureAwait(false);
        var data = await FirstRegularFileAsync(tar, ct).ConfigureAwait(false)
                   ?? throw new InvalidDataException($"{entry.Path} came back with no file content.");
        using var buffer = new MemoryStream();
        await data.CopyToAsync(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();
        if (Array.IndexOf(bytes, (byte)0) >= 0)
            throw new InvalidOperationException($"{entry.Name} looks like a binary file; download it instead.");
        return new UTF8Encoding(false).GetString(bytes);
    }

    /// <summary>Writes text back, keeping the file's owner and permissions.</summary>
    public Task WriteTextAsync(ContainerFileEntry entry, string text, CancellationToken ct = default) =>
        UploadBytesAsync(ParentOf(entry.Path), entry.Name, new UTF8Encoding(false).GetBytes(text), entry.Mode, entry.Uid, entry.Gid, ct);

    /// <summary>
    /// Uploads local files into <paramref name="directory"/>, owned like the directory itself
    /// (so an app user can still read them), mode 0644.
    /// </summary>
    public async Task UploadFilesAsync(string directory, IEnumerable<string> localFiles, int ownerUid, int ownerGid, CancellationToken ct = default)
    {
        using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var local in localFiles)
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, Path.GetFileName(local))
                {
                    Mode = (UnixFileMode)Convert.ToInt32("644", 8),
                    Uid = ownerUid,
                    Gid = ownerGid,
                    ModificationTime = File.GetLastWriteTimeUtc(local),
                    DataStream = File.OpenRead(local),
                };
                await writer.WriteEntryAsync(entry, ct).ConfigureAwait(false);
                await entry.DataStream!.DisposeAsync().ConfigureAwait(false);
            }
        }
        tar.Position = 0;
        await client.PutArchiveAsync(containerId, directory, tar, keepOwnership: true, ct).ConfigureAwait(false);
    }

    public Task CreateEmptyFileAsync(string directory, string name, int ownerUid, int ownerGid, CancellationToken ct = default) =>
        UploadBytesAsync(directory, name, [], Convert.ToInt32("644", 8), ownerUid, ownerGid, ct);

    /// <summary>The uid/gid that owns a directory, for files created in it.</summary>
    public async Task<(int Uid, int Gid)> OwnerOfAsync(string directory, CancellationToken ct = default)
    {
        var r = await client.RunExecAsync(containerId, ["stat", "-c", "%u|%g", "--", directory], ct).ConfigureAwait(false);
        var parts = r.StdOut.Trim().Split('|');
        return r.ExitCode == 0 && parts.Length == 2 && int.TryParse(parts[0], out var u) && int.TryParse(parts[1], out var g) ? (u, g) : (0, 0);
    }

    // ---- Paths ------------------------------------------------------------------

    /// <summary>Joins POSIX paths: Join("/etc", "nginx") = "/etc/nginx", Join("/", "etc") = "/etc".</summary>
    public static string Join(string directory, string name) =>
        directory.EndsWith('/') ? directory + name : $"{directory}/{name}";

    public static string ParentOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "/" : trimmed[..slash];
    }

    /// <summary>"/etc/../usr//bin/" → "/usr/bin". Paths are always absolute.</summary>
    public static string Normalize(string path)
    {
        var stack = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..") { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); continue; }
            stack.Add(part);
        }
        return "/" + string.Join('/', stack);
    }

    /// <summary>A name the user typed for a new file/folder or a rename: one path segment, no slashes.</summary>
    public static string? ValidateName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "Enter a name."
        : name is "." or ".." ? "That name isn't allowed."
        : name.Contains('/') || name.Contains('\0') ? "Names can't contain '/'."
        : null;

    // ---- Plumbing ---------------------------------------------------------------

    private async Task UploadBytesAsync(string directory, string name, byte[] data, int mode, int uid, int gid, CancellationToken ct)
    {
        using var tar = new MemoryStream();
        await using (var writer = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                Mode = (UnixFileMode)mode,
                Uid = uid,
                Gid = gid,
                ModificationTime = DateTimeOffset.UtcNow,
                DataStream = new MemoryStream(data),
            };
            await writer.WriteEntryAsync(entry, ct).ConfigureAwait(false);
        }
        tar.Position = 0;
        await client.PutArchiveAsync(containerId, directory, tar, keepOwnership: true, ct).ConfigureAwait(false);
    }

    private async Task RunChecked(string[] cmd, CancellationToken ct)
    {
        var r = await client.RunExecAsync(containerId, cmd, ct).ConfigureAwait(false);
        if (r.ExitCode != 0) throw new InvalidOperationException(FirstLine(r.StdErr) ?? $"{cmd[0]} failed (exit {r.ExitCode}).");
    }

    private static string RequireNotRoot(string path) =>
        Normalize(path) == "/" ? throw new InvalidOperationException("Refusing to touch the container's root directory.") : path;

    private static async Task<Stream?> FirstRegularFileAsync(Stream tar, CancellationToken ct)
    {
        var reader = new TarReader(tar);
        while (await reader.GetNextEntryAsync(copyData: true, ct).ConfigureAwait(false) is { } e)
            if (e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && e.DataStream is { } s)
                return s;
        return null;
    }

    private static string? FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}
