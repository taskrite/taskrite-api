namespace TaskRite.Api.Infrastructure.Cdn;

/// <summary>
/// Write-only wrapper that fails once more than <c>maximum</c> bytes are written, so a wrong size in the request
/// cannot fill the disk. The inner stream stays open and belongs to the caller.
/// </summary>
internal sealed class BoundedWriteStream(Stream inner, long maximum) : Stream
{
    private long _written;

    public override bool CanRead => false;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => _written;

    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Reserve(count);
        inner.Write(buffer, offset, count);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Reserve(buffer.Length);
        await inner.WriteAsync(buffer, cancellationToken);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private void Reserve(int count)
    {
        if (count < 0 || _written > maximum - count)
            throw new IOException("Upload size limit exceeded.");
        _written += count;
    }
}
