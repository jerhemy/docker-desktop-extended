using DockerDesktopExtended.Core.Engine;
using Porta.Pty;

namespace DockerDesktopExtended.App.Terminal;

/// <summary>
/// Presents a Docker exec session as a PTY, so the terminal control can drive it exactly
/// like a local shell. The exec's hijacked connection is one two-way stream: reads are the
/// container's TTY output, writes go to the shell's stdin.
/// </summary>
public sealed class DockerExecPtyConnection : IPtyConnection
{
    private readonly DockerEngineClient _client;
    private readonly string _execId;
    private readonly Stream _stream;
    private int _exited;

    private DockerExecPtyConnection(DockerEngineClient client, string execId, Stream stream)
    {
        _client = client;
        _execId = execId;
        _stream = stream;
        ReaderStream = new ReadSide(stream, OnEndOfStream);
        WriterStream = new WriteSide(stream);
    }

    /// <summary>Creates and starts the exec, returning a connection ready to attach.</summary>
    public static async Task<DockerExecPtyConnection> StartAsync(
        DockerEngineClient client, string containerId, string[] command, int cols, int rows, CancellationToken ct)
    {
        var execId = await client.CreateExecAsync(containerId, command, cols, rows, ct);
        var stream = await client.StartExecAsync(execId, ct);
        return new DockerExecPtyConnection(client, execId, stream);
    }

    public event EventHandler<PtyExitedEventArgs>? ProcessExited;

    public Stream ReaderStream { get; }
    public Stream WriterStream { get; }
    public bool SupportsCancellableRead => true;

    /// <summary>The exec has no PID on this machine; the container-side PID isn't meaningful here.</summary>
    public int Pid => 0;
    public int ExitCode { get; private set; }
    public int ExitSignal => 0;
    public bool HasExited => Volatile.Read(ref _exited) == 1;

    private (int Cols, int Rows) _size;

    public void Resize(int cols, int rows)
    {
        if (HasExited || cols <= 0 || rows <= 0 || _size == (cols, rows)) return;
        _size = (cols, rows);
        // Fire and forget: the terminal calls this on every layout change and must not block.
        _ = Task.Run(async () =>
        {
            try { await _client.ResizeExecAsync(_execId, cols, rows); }
            catch { /* the exec may have just exited */ }
        });
    }

    /// <summary>
    /// The Engine API has no "kill exec". Closing the connection closes the shell's stdin and
    /// TTY, which ends an interactive shell (SIGHUP); a program that ignores that keeps running.
    /// </summary>
    public void Kill() => _stream.Dispose();

    public Task KillAsync(bool entireProcessTree, TimeSpan? grace)
    {
        Kill();
        return Task.CompletedTask;
    }

    public bool WaitForExit(int milliseconds) => SpinWait.SpinUntil(() => HasExited, milliseconds);

    public void Dispose() => _stream.Dispose();

    /// <summary>Output ended: look up the exit code, then report the exit exactly once.</summary>
    private void OnEndOfStream()
    {
        if (Interlocked.Exchange(ref _exited, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                // The engine can take a moment to record the exit code after the stream closes.
                for (var i = 0; i < 10; i++)
                {
                    var inspect = await _client.InspectExecAsync(_execId);
                    if (!inspect.Running) { ExitCode = inspect.ExitCode ?? 0; break; }
                    await Task.Delay(100);
                }
            }
            catch
            {
                ExitCode = -1; // container gone or engine unreachable
            }
            ProcessExited?.Invoke(this, NewExitedArgs(ExitCode));
        });
    }

    // Porta.Pty only exposes this constructor internally (its own PTYs raise the event);
    // UnsafeAccessor calls it directly, with no reflection, so it stays trim/AOT-safe.
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]
    private static extern PtyExitedEventArgs NewExitedArgs(int exitCode);

    private sealed class ReadSide(Stream inner, Action onEnd) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int read;
            try { read = await inner.ReadAsync(buffer, ct); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { read = 0; }
            if (read == 0) onEnd();
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class WriteSide(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanWrite => true;
        public override bool CanSeek => false;

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            try
            {
                await inner.WriteAsync(buffer, ct);
                await inner.FlushAsync(ct);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // Typing into a session that just ended: drop it rather than crash the terminal.
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
