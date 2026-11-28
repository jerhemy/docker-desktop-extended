using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DockerDesktopExtended.Core.Engine;

/// <summary>
/// Turns a container log stream into lines.
/// <para>
/// Containers without a TTY send a multiplexed stream: each frame is an 8-byte header
/// <c>[stream, 0, 0, 0, size (uint32 big-endian)]</c> followed by <c>size</c> bytes.
/// Containers with a TTY send raw bytes (stdout only). Frames don't align with lines,
/// and lines don't align with reads, so both are reassembled here.
/// </para>
/// </summary>
public static partial class LogStreamReader
{
    private const int HeaderSize = 8;

    public static async IAsyncEnumerable<LogLine> ReadLinesAsync(
        Stream stream, bool multiplexed, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var stdout = new LineAssembler(LogStream.StdOut);
        var stderr = new LineAssembler(LogStream.StdErr);
        var pending = new List<LogLine>();

        if (!multiplexed)
        {
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                stdout.Append(buffer.AsSpan(0, read), pending);
                foreach (var line in Drain(pending)) yield return line;
            }
        }
        else
        {
            var header = new byte[HeaderSize];
            var payload = new byte[16 * 1024];
            while (await ReadExactlyOrEndAsync(stream, header, ct).ConfigureAwait(false))
            {
                var target = header[0] == 2 ? stderr : stdout; // 0 stdin, 1 stdout, 2 stderr
                var remaining = (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                while (remaining > 0)
                {
                    var chunk = Math.Min(remaining, payload.Length);
                    await stream.ReadExactlyAsync(payload.AsMemory(0, chunk), ct).ConfigureAwait(false);
                    target.Append(payload.AsSpan(0, chunk), pending);
                    remaining -= chunk;
                }
                foreach (var line in Drain(pending)) yield return line;
            }
        }

        // Stream ended: emit any final line that had no trailing newline.
        stdout.Flush(pending);
        stderr.Flush(pending);
        foreach (var line in Drain(pending)) yield return line;
    }

    /// <summary>
    /// Splits the "2026-11-27T21:34:01.360123456Z " prefix the engine adds with timestamps=true.
    /// Returns a null time if the line has no (parseable) prefix.
    /// </summary>
    public static (DateTimeOffset? Time, string Text) SplitTimestamp(string line)
    {
        var space = line.IndexOf(' ');
        if (space is < 20 or > 40) return (null, line);
        var stamp = line.AsSpan(0, space);
        // .NET parses at most 7 fractional digits; the engine sends 9 (nanoseconds).
        var dot = stamp.IndexOf('.');
        if (dot > 0)
        {
            var end = stamp.IndexOfAny('Z', '+', '-' ) is var i && i > dot ? i : stamp.Length;
            var fraction = stamp[(dot + 1)..end];
            if (fraction.Length > 7)
                stamp = string.Concat(stamp[..(dot + 8)], stamp[end..]).AsSpan();
        }
        return DateTimeOffset.TryParse(stamp, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var t)
            ? (t, line[(space + 1)..])
            : (null, line);
    }

    /// <summary>Removes ANSI colour/cursor escape sequences so logs render as plain text.</summary>
    public static string StripAnsi(string text) =>
        text.Contains('\u001b') ? AnsiRegex().Replace(text, "") : text;

    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])")]
    private static partial Regex AnsiRegex();

    private static List<LogLine> Drain(List<LogLine> pending)
    {
        if (pending.Count == 0) return pending;
        var copy = new List<LogLine>(pending);
        pending.Clear();
        return copy;
    }

    /// <summary>False on a clean end-of-stream before the first byte; throws if a frame header is cut off.</summary>
    private static async Task<bool> ReadExactlyOrEndAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (read == 0)
            {
                if (total == 0) return false;
                throw new EndOfStreamException("Log stream ended in the middle of a frame header.");
            }
            total += read;
        }
        return true;
    }

    /// <summary>Accumulates bytes for one stream and emits complete UTF-8 lines.</summary>
    private sealed class LineAssembler(LogStream kind)
    {
        private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
        private readonly StringBuilder _line = new();
        private char[] _chars = new char[4096];

        public void Append(ReadOnlySpan<byte> bytes, List<LogLine> output)
        {
            var needed = _decoder.GetCharCount(bytes, flush: false);
            if (_chars.Length < needed) _chars = new char[needed];
            var count = _decoder.GetChars(bytes, _chars, flush: false);

            var span = _chars.AsSpan(0, count);
            int newline;
            while ((newline = span.IndexOf('\n')) >= 0)
            {
                _line.Append(span[..newline]);
                Emit(output);
                span = span[(newline + 1)..];
            }
            _line.Append(span);
        }

        public void Flush(List<LogLine> output)
        {
            if (_line.Length > 0) Emit(output);
        }

        private void Emit(List<LogLine> output)
        {
            if (_line.Length > 0 && _line[^1] == '\r') _line.Length--;
            output.Add(new LogLine(kind, StripAnsi(_line.ToString())));
            _line.Clear();
        }
    }
}
