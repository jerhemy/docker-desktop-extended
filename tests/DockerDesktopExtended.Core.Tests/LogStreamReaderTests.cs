using System.Buffers.Binary;
using System.Text;
using DockerDesktopExtended.Core.Engine;

namespace DockerDesktopExtended.Core.Tests;

public class LogStreamReaderTests
{
    private static byte[] Frame(byte stream, string text)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        var frame = new byte[8 + payload.Length];
        frame[0] = stream;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(frame, 8);
        return frame;
    }

    private static async Task<List<LogLine>> ReadAll(byte[] data, bool multiplexed, int chunkSize = int.MaxValue)
    {
        var lines = new List<LogLine>();
        await foreach (var line in LogStreamReader.ReadLinesAsync(new TrickleStream(data, chunkSize), multiplexed))
            lines.Add(line);
        return lines;
    }

    [Fact]
    public async Task Demuxes_stdout_and_stderr_frames()
    {
        byte[] data = [.. Frame(1, "hello\n"), .. Frame(2, "oops\n"), .. Frame(1, "bye\n")];

        var lines = await ReadAll(data, multiplexed: true);

        Assert.Equal(
            [new(LogStream.StdOut, "hello"), new(LogStream.StdErr, "oops"), new(LogStream.StdOut, "bye")],
            lines);
    }

    [Fact]
    public async Task Reassembles_lines_split_across_frames_and_reads()
    {
        byte[] data = [.. Frame(1, "first par"), .. Frame(1, "t\nsecond\r\nthi"), .. Frame(1, "rd")];

        // One byte per read: every header and payload is fragmented.
        var lines = await ReadAll(data, multiplexed: true, chunkSize: 1);

        Assert.Equal(["first part", "second", "third"], lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Keeps_multibyte_utf8_intact_when_split()
    {
        var lines = await ReadAll(Encoding.UTF8.GetBytes("héllo ✓ 世界\n"), multiplexed: false, chunkSize: 1);

        Assert.Equal("héllo ✓ 世界", Assert.Single(lines).Text);
    }

    [Fact]
    public async Task Raw_tty_stream_is_all_stdout()
    {
        var lines = await ReadAll(Encoding.UTF8.GetBytes("a\nb\n"), multiplexed: false);

        Assert.All(lines, l => Assert.Equal(LogStream.StdOut, l.Stream));
        Assert.Equal(["a", "b"], lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Empty_stream_yields_nothing() =>
        Assert.Empty(await ReadAll([], multiplexed: true));

    [Fact]
    public async Task Truncated_header_throws()
    {
        byte[] data = [.. Frame(1, "ok\n"), 1, 0, 0];

        await Assert.ThrowsAsync<EndOfStreamException>(() => ReadAll(data, multiplexed: true));
    }

    [Theory]
    [InlineData("\u001b[32mgreen\u001b[0m text", "green text")]
    [InlineData("\u001b[1;31mERROR\u001b[0m: x", "ERROR: x")]
    [InlineData("plain", "plain")]
    public void Strips_ansi_escapes(string input, string expected) =>
        Assert.Equal(expected, LogStreamReader.StripAnsi(input));

    /// <summary>Returns at most <c>chunkSize</c> bytes per read, like a slow network.</summary>
    private sealed class TrickleStream(byte[] data, int chunkSize) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, chunkSize));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, chunkSize)], ct);
    }
}
