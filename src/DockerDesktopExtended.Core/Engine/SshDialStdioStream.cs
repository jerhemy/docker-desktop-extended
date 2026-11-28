using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>
/// Runs <c>ssh [opts] host docker system dial-stdio</c> and exposes the process's
/// stdout/stdin as one duplex stream. This is exactly how the Docker CLI reaches
/// <c>ssh://</c> contexts, so it reuses the user's ssh config, keys and agent.
/// </summary>
internal sealed class SshDialStdioStream : Stream
{
    private readonly Process _process;
    private readonly Stream _stdout;
    private readonly Stream _stdin;
    private readonly StringBuilder _stderr = new();
    private bool _disposed;

    private SshDialStdioStream(Process process)
    {
        _process = process;
        _stdout = process.StandardOutput.BaseStream;
        _stdin = process.StandardInput.BaseStream;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (_stderr) _stderr.AppendLine(e.Data);
        };
        process.BeginErrorReadLine();
    }

    public static SshDialStdioStream Start(string? user, string host, int? port, int connectTimeoutSeconds = 10)
    {
        var psi = new ProcessStartInfo("ssh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // BatchMode: never block on a password/passphrase prompt nobody can see.
        // Auth has to come from keys or the ssh agent, as with any non-interactive tool.
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add("BatchMode=yes");
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add($"ConnectTimeout={connectTimeoutSeconds}");
        psi.ArgumentList.Add("-T");
        if (user is not null) { psi.ArgumentList.Add("-l"); psi.ArgumentList.Add(user); }
        if (port is not null) { psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(port.Value.ToString()); }
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(host);
        psi.ArgumentList.Add("docker");
        psi.ArgumentList.Add("system");
        psi.ArgumentList.Add("dial-stdio");

        try
        {
            var process = Process.Start(psi) ?? throw new IOException("Failed to start ssh.");
            return new SshDialStdioStream(process);
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Could not run 'ssh'. Install an OpenSSH client and make sure it is on PATH.", ex);
        }
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = await _stdout.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (read == 0) await ThrowIfSshFailedAsync().ConfigureAwait(false);
        return read;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            await _stdin.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            await _stdin.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await ThrowIfSshFailedAsync().ConfigureAwait(false);
            throw;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => _stdin.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _stdin.FlushAsync(cancellationToken);

    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>When the pipe closes, turn ssh's stderr into a readable error.</summary>
    private async Task ThrowIfSshFailedAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; } // still running: a clean EOF, not a failure

        if (_process.ExitCode == 0) return;

        string message;
        lock (_stderr) message = _stderr.ToString().Trim();
        throw new IOException(string.IsNullOrEmpty(message)
            ? $"ssh exited with code {_process.ExitCode}."
            : message);
    }

    protected override void Dispose(bool disposing)
    {
        if (_disposed) return;
        _disposed = true;
        if (disposing)
        {
            try { _stdin.Dispose(); } catch { /* already gone */ }
            try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            _process.Dispose();
        }
        base.Dispose(disposing);
    }
}
