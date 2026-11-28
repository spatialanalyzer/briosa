using System.Text.Json;

namespace Briosa.Cli.Mcp;

/// <summary>
/// Standard output of the MCP server. It holds what the SDK writes until the SDK
/// flushes, which it does after each complete message and its newline, and then writes
/// to the real standard output only complete lines that are each one well-formed
/// JSON-RPC 2.0 object in UTF-8 without a byte order mark, in one write. Bytes without a
/// newline at a flush, and any line that is not such an object, are dropped and reported
/// on standard error without their content. So standard output never carries anything
/// but JSON-RPC messages, not even part of one that failed to serialize.
/// </summary>
internal sealed class JsonRpcOutputStream(Stream inner, Action<string> diagnostic) : Stream
{
    private static readonly JsonDocumentOptions LineOptions = new() { MaxDepth = 256 };
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private readonly MemoryStream _pending = new();
    private readonly Lock _pendingLock = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private int _disposed;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        lock (_pendingLock)
        {
            _pending.Write(buffer);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Write(buffer.AsSpan(offset, count));
        return Task.CompletedTask;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void Flush()
    {
        _writing.Wait();
        try
        {
            var ready = TakeMessages();
            if (ready.Length > 0)
            {
                inner.Write(ready);
            }

            inner.Flush();
        }
        finally
        {
            _writing.Release();
        }
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        await _writing.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var ready = TakeMessages();
            if (ready.Length > 0)
            {
                await inner.WriteAsync(ready, CancellationToken.None).ConfigureAwait(false);
            }

            await inner.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    // Writes what is complete; the real standard output stays open for its owner.
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Flush();
            _writing.Dispose();
            _pending.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Whether one line, without its newline, is a single JSON-RPC 2.0 object.</summary>
    internal static bool IsJsonRpcMessage(ReadOnlySpan<byte> line)
    {
        if (line.IsEmpty || line.StartsWith(ByteOrderMark) || line[^1] == (byte)'\r')
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(line.ToArray(), LineOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("jsonrpc", out var version) &&
                version.ValueKind == JsonValueKind.String && version.ValueEquals("2.0");
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // Every complete, well-formed line written since the last flush. Whatever follows the
    // last newline is part of a message that was never finished, and is dropped.
    private byte[] TakeMessages()
    {
        byte[] pending;
        lock (_pendingLock)
        {
            pending = _pending.ToArray();
            _pending.SetLength(0);
        }

        var end = Array.LastIndexOf(pending, (byte)'\n');
        if (end + 1 < pending.Length)
        {
            diagnostic("dropped an incomplete outgoing message");
        }

        using var ready = new MemoryStream();
        var start = 0;
        while (start <= end)
        {
            var newline = Array.IndexOf(pending, (byte)'\n', start);
            var line = pending.AsSpan(start, newline - start);
            if (IsJsonRpcMessage(line))
            {
                ready.Write(line);
                ready.WriteByte((byte)'\n');
            }
            else
            {
                diagnostic("dropped an outgoing message that was not well-formed JSON-RPC");
            }

            start = newline + 1;
        }

        return ready.ToArray();
    }
}

/// <summary>
/// Standard input of the MCP server. It passes every byte through and reports, once,
/// that input has ended: a read returned no bytes or failed.
/// </summary>
internal sealed class EndOfInputStream(Stream inner, Action ended) : Stream
{
    private int _ended;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return Observe(inner.Read(buffer), buffer.Length);
        }
        catch
        {
            End();
            throw;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return Observe(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The reader stopped waiting; input has not ended.
            throw;
        }
        catch
        {
            End();
            throw;
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Observe(int read, int requested)
    {
        if (read == 0 && requested > 0)
        {
            End();
        }

        return read;
    }

    private void End()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            ended();
        }
    }
}
