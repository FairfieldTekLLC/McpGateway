namespace HQ.MCPGateway.Services;

/// <summary>
/// A read-only, forward-only <see cref="Stream"/> wrapper that enforces a maximum number of bytes.
/// Lets JSON and SSE parsers consume a downstream response incrementally while capping its size.
/// </summary>
/// <remarks>
/// Once the cumulative byte count exceeds <paramref name="maxBytes"/>, <see cref="Track"/> throws an
/// <see cref="InvalidOperationException"/>. Seeking, positioning, and writing are not supported.
/// </remarks>
/// <param name="inner">The underlying stream to read from.</param>
/// <param name="maxBytes">The maximum number of bytes that may be read in total.</param>
/// <seealso cref="HttpContentReader"/>
public sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
{
    /// <summary>
    /// Running total of bytes read so far.
    /// </summary>
    private long _total;

    /// <summary>Always <c>true</c>; the stream can be read.</summary>
    public override bool CanRead => true;

    /// <summary>Always <c>false</c>; seeking is not supported.</summary>
    public override bool CanSeek => false;

    /// <summary>Always <c>false</c>; the stream is read-only.</summary>
    public override bool CanWrite => false;

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override long Length => throw new NotSupportedException();

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>No-op; there is nothing buffered to flush.</summary>
    public override void Flush() { }

    /// <summary>
    /// Reads from the inner stream and counts the bytes against the limit.
    /// </summary>
    /// <param name="buffer">Destination buffer.</param>
    /// <param name="offset">Offset in <paramref name="buffer"/> to start writing.</param>
    /// <param name="count">Maximum number of bytes to read.</param>
    /// <returns>The number of bytes read.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the byte limit is exceeded.</exception>
    public override int Read(byte[] buffer, int offset, int count)
        => Track(inner.Read(buffer, offset, count));

    /// <summary>
    /// Asynchronously reads from the inner stream and counts the bytes against the limit.
    /// </summary>
    /// <param name="buffer">Destination memory block.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of bytes read.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the byte limit is exceeded.</exception>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        => Track(await inner.ReadAsync(buffer, cancellationToken));

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <summary>Not supported.</summary>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Not supported; the stream is read-only.</summary>
    /// <exception cref="NotSupportedException">Always thrown.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>
    /// Adds <paramref name="read"/> to the running total and enforces the limit.
    /// </summary>
    /// <param name="read">Number of bytes just read.</param>
    /// <returns>The same <paramref name="read"/> value, passed through.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the total exceeds the configured maximum.</exception>
    private int Track(int read)
    {
        _total += read;

        if (_total > maxBytes)
            throw new InvalidOperationException(
                $"Downstream MCP response exceeded the {maxBytes} byte limit.");

        return read;
    }
}

/// <summary>
/// Helper for reading a bounded preview of an <see cref="HttpContent"/> body, used in error and diagnostic messages.
/// </summary>
/// <seealso cref="BoundedReadStream"/>
public static class HttpContentReader
{
    /// <summary>
    /// Reads up to <paramref name="maxChars"/> characters from the response body.
    /// </summary>
    /// <param name="content">The HTTP content to read.</param>
    /// <param name="maxChars">The maximum number of characters to return.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The leading characters of the body, which may be shorter than <paramref name="maxChars"/>.</returns>
    public static async Task<string> ReadPreviewAsync(HttpContent content, int maxChars, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var buffer = new char[maxChars];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        return new string(buffer, 0, read);
    }
}
