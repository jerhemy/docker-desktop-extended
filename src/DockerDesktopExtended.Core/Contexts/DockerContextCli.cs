using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DockerDesktopExtended.Core.Contexts;

/// <summary>What to save for a context: the docker endpoint plus optional TLS files.</summary>
public sealed record ContextSpec(
    string Name,
    string Description,
    string Host,
    string? CaFile = null,
    string? CertFile = null,
    string? KeyFile = null,
    bool SkipTlsVerify = false);

/// <summary>
/// Changes contexts through the <c>docker context</c> CLI rather than writing its files
/// directly: the CLI validates input, copies TLS files into place and stays the single
/// owner of that format. Arguments are passed as a list, never through a shell.
/// </summary>
public sealed class DockerContextCli(string configDirectory, string dockerExecutable = "docker")
{
    public Task CreateAsync(ContextSpec spec, CancellationToken ct = default) =>
        RunAsync(["context", "create", spec.Name, "--description", spec.Description, "--docker", DockerEndpointArg(spec)], ct);

    /// <summary>Updates description and endpoint. Docker has no rename; the name is fixed.</summary>
    public Task UpdateAsync(ContextSpec spec, CancellationToken ct = default) =>
        RunAsync(["context", "update", spec.Name, "--description", spec.Description, "--docker", DockerEndpointArg(spec)], ct);

    /// <param name="force">Needed to remove the CLI's current context (the CLI then falls back to "default").</param>
    public Task RemoveAsync(string name, bool force, CancellationToken ct = default) =>
        RunAsync(force ? ["context", "rm", "--force", name] : ["context", "rm", name], ct);

    /// <summary>Makes <paramref name="name"/> the context the docker CLI uses (writes config.json).</summary>
    public Task UseAsync(string name, CancellationToken ct = default) =>
        RunAsync(["context", "use", name], ct);

    /// <summary>
    /// The <c>--docker</c> value is a CSV record of key=value fields. A field containing a
    /// comma or quote (a Windows path can) is quoted, CSV-style, so it isn't split apart.
    /// </summary>
    public static string DockerEndpointArg(ContextSpec spec)
    {
        var fields = new List<string> { $"host={spec.Host}" };
        if (!string.IsNullOrWhiteSpace(spec.CaFile)) fields.Add($"ca={spec.CaFile}");
        if (!string.IsNullOrWhiteSpace(spec.CertFile)) fields.Add($"cert={spec.CertFile}");
        if (!string.IsNullOrWhiteSpace(spec.KeyFile)) fields.Add($"key={spec.KeyFile}");
        if (spec.SkipTlsVerify) fields.Add("skip-tls-verify=true");
        return string.Join(",", fields.Select(CsvField));
    }

    private static string CsvField(string field) =>
        field.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{field.Replace("\"", "\"\"")}\"" : field;

    private async Task RunAsync(string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(dockerExecutable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // Point the CLI at the same config folder the app reads, and don't let a
        // DOCKER_CONTEXT override in the app's environment change what "use" does.
        psi.Environment["DOCKER_CONFIG"] = configDirectory;
        psi.Environment.Remove("DOCKER_CONTEXT");

        Process process;
        try
        {
            process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start docker.");
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("The docker CLI wasn't found on PATH. It's needed to change contexts.", ex);
        }

        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var err = (await stderr.ConfigureAwait(false)).Trim();
            _ = await stdout.ConfigureAwait(false);

            if (process.ExitCode != 0)
                throw new DockerCliException(string.IsNullOrEmpty(err) ? $"docker {args[0]} {args[1]} failed (exit {process.ExitCode})." : err);
        }
    }
}

public sealed class DockerCliException(string message) : Exception(message);
