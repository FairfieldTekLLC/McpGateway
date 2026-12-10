namespace HQ.MCPGateway.Services;

// Wraps a read-only stream and fails once more than maxBytes have been read.
// Lets JSON and SSE parsers consume the response incrementally while enforcing a size cap.
public sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
{
    private long _total;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
        => Track(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => Track(await inner.ReadAsync(buffer, cancellationToken));

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Track(int read)
    {
        _total += read;

        if (_total > maxBytes)
            throw new InvalidOperationException(
                $"Downstream MCP response exceeded the {maxBytes} byte limit.");

        return read;
    }
}

public static class HttpContentReader
{
    // Reads at most maxChars characters, for error and diagnostic messages.
    public static async Task<string> ReadPreviewAsync(HttpContent content, int maxChars, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var buffer = new char[maxChars];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        return new string(buffer, 0, read);
    }
}
