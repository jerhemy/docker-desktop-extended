using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DockerDesktopExtended.Core.Contexts;

/// <summary>
/// Reads Docker contexts straight from the CLI's own files, so the app and the
/// <c>docker</c> command always agree. Layout:
/// <code>
/// $DOCKER_CONFIG (default ~/.docker)/
///   config.json                          { "currentContext": "..." }
///   contexts/meta/&lt;sha256(name)&gt;/meta.json
///   contexts/tls/&lt;sha256(name)&gt;/docker/{ca,cert,key}.pem
/// </code>
/// This class never writes; it does not change the user's current context.
/// </summary>
public sealed class DockerContextStore
{
    private readonly Func<string, string?> _getEnv;

    public DockerContextStore(string? configDirectory = null, Func<string, string?>? getEnvironmentVariable = null)
    {
        _getEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        ConfigDirectory = configDirectory
            ?? _getEnv("DOCKER_CONFIG")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".docker");
    }

    public string ConfigDirectory { get; }

    private string MetaRoot => Path.Combine(ConfigDirectory, "contexts", "meta");
    private string TlsRoot => Path.Combine(ConfigDirectory, "contexts", "tls");

    /// <summary>All contexts, "default" first, then the rest by name.</summary>
    public IReadOnlyList<DockerContextInfo> LoadAll()
    {
        var current = GetCurrentContextName();
        var result = new List<DockerContextInfo>
        {
            new(DockerContextInfo.DefaultName,
                "Current DOCKER_HOST based configuration",
                GetDefaultEndpoint(),
                current == DockerContextInfo.DefaultName),
        };

        if (Directory.Exists(MetaRoot))
        {
            foreach (var dir in Directory.EnumerateDirectories(MetaRoot))
            {
                var ctx = TryReadMeta(Path.Combine(dir, "meta.json"), current);
                if (ctx is not null && !ctx.IsDefault)
                    result.Add(ctx);
            }
        }

        return [result[0], .. result.Skip(1).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Same precedence as the CLI: DOCKER_CONTEXT, then config.json, then "default".</summary>
    public string GetCurrentContextName()
    {
        var fromEnv = _getEnv("DOCKER_CONTEXT");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        var configPath = Path.Combine(ConfigDirectory, "config.json");
        if (File.Exists(configPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("currentContext", out var cc) &&
                    cc.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(cc.GetString()))
                {
                    return cc.GetString()!;
                }
            }
            catch (JsonException)
            {
                // A broken config.json shouldn't take the app down; fall through to default.
            }
        }

        return DockerContextInfo.DefaultName;
    }

    /// <summary>The implicit "default" context: DOCKER_HOST, or the platform's local engine.</summary>
    public DockerEndpoint GetDefaultEndpoint()
    {
        var host = _getEnv("DOCKER_HOST");
        if (string.IsNullOrWhiteSpace(host))
        {
            host = OperatingSystem.IsWindows()
                ? "npipe:////./pipe/docker_engine"
                : "unix:///var/run/docker.sock";
        }

        var certPath = _getEnv("DOCKER_CERT_PATH");
        var tlsVerify = _getEnv("DOCKER_TLS_VERIFY");
        return new DockerEndpoint(
            host,
            SkipTlsVerify: string.IsNullOrEmpty(tlsVerify) && !string.IsNullOrEmpty(certPath),
            TlsDirectory: string.IsNullOrEmpty(certPath) ? null : certPath);
    }

    /// <summary>
    /// Calls <paramref name="onChanged"/> (on a thread-pool thread, possibly several times per
    /// change) when contexts are added, removed or edited, or the current context changes —
    /// whether by this app or by the docker CLI in a terminal.
    /// </summary>
    public IDisposable? Watch(Action onChanged)
    {
        if (!Directory.Exists(ConfigDirectory)) return null;

        var watcher = new FileSystemWatcher(ConfigDirectory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
        };

        // The config folder also holds buildx state, plugins, etc.; only contexts and config.json matter.
        void Handler(object? _, FileSystemEventArgs e)
        {
            var relative = Path.GetRelativePath(ConfigDirectory, e.FullPath);
            if (relative.Equals("config.json", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("contexts", StringComparison.OrdinalIgnoreCase))
            {
                onChanged();
            }
        }

        watcher.Changed += Handler;
        watcher.Created += Handler;
        watcher.Deleted += Handler;
        watcher.Renamed += (s, e) => Handler(s, e);
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    /// <summary>The directory name the CLI uses for a context: hex SHA-256 of its name.</summary>
    public static string ContextDirectoryName(string contextName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contextName)));

    private DockerContextInfo? TryReadMeta(string metaPath, string currentName)
    {
        if (!File.Exists(metaPath)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
            var root = doc.RootElement;

            var name = root.GetProperty("Name").GetString();
            if (string.IsNullOrEmpty(name)) return null;

            var description = root.TryGetProperty("Metadata", out var md) &&
                              md.ValueKind == JsonValueKind.Object &&
                              md.TryGetProperty("Description", out var d) &&
                              d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? ""
                : "";

            if (!root.TryGetProperty("Endpoints", out var eps) ||
                !eps.TryGetProperty("docker", out var docker) ||
                !docker.TryGetProperty("Host", out var hostEl))
            {
                return null; // Not a Docker context (e.g. a legacy kubernetes-only one).
            }

            var skipTls = docker.TryGetProperty("SkipTLSVerify", out var s) && s.ValueKind == JsonValueKind.True;
            var tlsDir = Path.Combine(TlsRoot, ContextDirectoryName(name), "docker");

            return new DockerContextInfo(
                name,
                description,
                new DockerEndpoint(hostEl.GetString() ?? "", skipTls, Directory.Exists(tlsDir) ? tlsDir : null),
                IsCurrent: name == currentName);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
