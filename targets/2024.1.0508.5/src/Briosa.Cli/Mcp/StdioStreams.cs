using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Mcp;

/// <summary>
/// Standard output of the MCP server. It holds what the SDK writes until the SDK
/// flushes, which it does after each complete message and its newline, and then writes
/// to the real standard output only complete lines that are each one JSON-RPC 2.0
/// message: valid UTF-8 without a byte order mark, one JSON object with
/// <c>"jsonrpc":"2.0"</c>, and the members of a request, a notification, a result, or an
/// error, and no others. Anything else is dropped and reported on standard error without
/// its content, so standard output never carries anything but JSON-RPC messages, not even
/// part of one that failed to serialize. An error's message is passed on only if it is
/// one of this server's fixed messages, in an error with no other member; any other, which
/// can repeat what the client sent, is replaced by a fixed text for its code. Its data is
/// dropped except for the list of supported protocol revisions of an unsupported-version
/// error, when every entry is a revision this server supports. Once input has ended, a write that nobody reads is
/// abandoned after a grace period, so the process can end.
/// </summary>
internal sealed class JsonRpcOutputStream(Stream inner, Action<string> diagnostic,
    Func<IReadOnlyList<ShownLifecycleGenerations>, Action<bool>>? beginGenerationPublication = null) : Stream
{
    private static readonly JsonDocumentOptions LineOptions = new() { MaxDepth = 256 };
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private static readonly HashSet<string> Members = new(StringComparer.Ordinal)
    {
        "jsonrpc", "id", "method", "params", "result", "error"
    };

    private static readonly HashSet<string> ErrorMembers = new(StringComparer.Ordinal) { "code", "message", "data" };

    private readonly MemoryStream _pending = new();
    private readonly Lock _pendingLock = new();
    // Neither is disposed: a write abandoned at shutdown may still hold the semaphore and
    // wait on the token, and the process ends soon after.
    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "An abandoned write may still use it; see above.")]
    private readonly SemaphoreSlim _writing = new(1, 1);

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed",
        Justification = "An abandoned write may still use it; see above.")]
    private readonly CancellationTokenSource _abandon = new();
    private int _abandonArmed;
    private int _abandonReported;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>
    /// From now on, a write to the real standard output that has not finished within
    /// <paramref name="grace"/> is abandoned, and every later write too.
    /// </summary>
    public void AbandonAfter(TimeSpan grace)
    {
        if (Interlocked.Exchange(ref _abandonArmed, 1) == 0)
        {
            try
            {
                _abandon.CancelAfter(grace);
            }
            catch (ObjectDisposedException)
            {
            }
        }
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

    public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        var abandon = _abandon.Token;
        try
        {
            await _writing.WaitAsync(abandon).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw Abandoned();
        }

        Action<bool>? finishPublication = null;
        var written = false;
        try
        {
            var generations = beginGenerationPublication is null ? null : new List<ShownLifecycleGenerations>();
            var ready = TakeMessages(generations);
            if (generations is { Count: > 0 })
            {
                finishPublication = beginGenerationPublication!(generations);
            }
            if (ready.Length > 0)
            {
                await inner.WriteAsync(ready, abandon).AsTask().WaitAsync(abandon).ConfigureAwait(false);
            }

            await inner.FlushAsync(abandon).WaitAsync(abandon).ConfigureAwait(false);
            written = true;
        }
        catch (OperationCanceledException) when (abandon.IsCancellationRequested)
        {
            throw Abandoned();
        }
        finally
        {
            try
            {
                finishPublication?.Invoke(written);
            }
            finally
            {
                _writing.Release();
            }
        }
    }

    /// <summary>Writes what is complete, unless the write is abandoned; never throws.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Finishing at shutdown must not fail the process; a lost line is reported.")]
    public async Task FinishAsync()
    {
        try
        {
            await FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
    }

    // The real standard output stays open for its owner; nothing is flushed here, because
    // every complete message was flushed when it was written.
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_pendingLock)
            {
                _pending.SetLength(0);
            }
        }

        base.Dispose(disposing);
    }

    private IOException Abandoned()
    {
        if (Interlocked.Exchange(ref _abandonReported, 1) == 0)
        {
            // Shutdown begins when input ends, the process is told to stop, or the server ends
            // for any other reason; the grace is armed once, by the first of them.
            diagnostic("abandoned writing to standard output: a write was not finished within one second after the " +
                "server began to shut down");
        }

        return new IOException("Standard output is no longer read.");
    }

    /// <summary>Whether one line, without its newline, is a single JSON-RPC 2.0 message.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Anything that cannot be read as a message is not one.")]
    internal static bool IsJsonRpcMessage(ReadOnlySpan<byte> line)
    {
        try
        {
            return Inspect(line.ToArray(), out _);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Checks one line and returns the bytes to write for it: the line itself, or the line
    // with its error message replaced by a fixed one.
    private static bool Inspect(byte[] line, out byte[] output, List<ShownLifecycleGenerations>? generations = null)
    {
        output = line;
        if (line.Length == 0 || line.AsSpan().StartsWith(ByteOrderMark) || line[^1] == (byte)'\r' || !Utf8.IsValid(line))
        {
            return false;
        }

        using var document = JsonDocument.Parse(line, LineOptions);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in root.EnumerateObject())
        {
            if (!Members.Contains(member.Name) || !names.Add(member.Name))
            {
                return false;
            }
        }

        if (!root.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String ||
            !version.ValueEquals("2.0"))
        {
            return false;
        }

        var hasId = root.TryGetProperty("id", out var id);
        if (hasId && id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Null))
        {
            return false;
        }

        if (root.TryGetProperty("method", out var method))
        {
            // A request or a notification.
            return method.ValueKind == JsonValueKind.String && !names.Contains("result") && !names.Contains("error") &&
                (!hasId || id.ValueKind != JsonValueKind.Null) &&
                (!root.TryGetProperty("params", out var parameters) ||
                    parameters.ValueKind is JsonValueKind.Object or JsonValueKind.Array);
        }

        // A response: an id, and exactly one of result and error.
        if (!hasId || names.Contains("params") || names.Contains("result") == names.Contains("error"))
        {
            return false;
        }

        if (!root.TryGetProperty("error", out var error))
        {
            if (generations is not null && ShownLifecycleGenerations.Read(root.GetProperty("result")) is { } shown)
            {
                generations.Add(shown);
            }

            return true;
        }

        if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("code", out var code) ||
            code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var number) ||
            !error.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        // An error is always rebuilt from its checked parts. Its message is kept only when it
        // is one of the server's fixed messages in an error with no member but code and
        // message, each once; any other message is replaced by the fixed text for the code.
        var members = new HashSet<string>(StringComparer.Ordinal);
        var plain = error.EnumerateObject().All(member => ErrorMembers.Contains(member.Name) && members.Add(member.Name));
        var text = message.GetString();
        var hasData = members.Contains("data");
        var fixedError = new JsonObject
        {
            ["code"] = number,
            ["message"] = plain && !hasData && text is not null && McpProtocolMessages.Ours.Contains(text)
                ? text
                : McpProtocolMessages.ForCode(number)
        };
        // Data is kept only for an unsupported protocol version: its list of supported
        // revisions, when every entry is one this server supports.
        if (plain && hasData && number == McpProtocolMessages.UnsupportedProtocolVersionCode &&
            error.GetProperty("data") is { ValueKind: JsonValueKind.Object } data &&
            data.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.Array &&
            supported.EnumerateArray().All(item =>
                item.ValueKind == JsonValueKind.String && McpProtocolMessages.SupportedRevisions.Contains(item.GetString()!)))
        {
            fixedError["data"] = new JsonObject
            {
                ["supported"] = new JsonArray(supported.EnumerateArray().Select(item => (JsonNode)item.GetString()!).ToArray())
            };
        }

        output = BridgeEnvelope.Serialize(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = JsonNode.Parse(id.GetRawText()),
            ["error"] = fixedError
        });
        return true;
    }

    // Every complete, well-formed line written since the last flush. Whatever follows the
    // last newline is part of a message that was never finished, and is dropped.
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A line that cannot be checked is dropped like any other that is not a message.")]
    private byte[] TakeMessages(List<ShownLifecycleGenerations>? generations)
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
            var line = pending[start..newline];
            bool accepted;
            byte[] output;
            try
            {
                accepted = Inspect(line, out output, generations);
            }
            catch (Exception)
            {
                accepted = false;
                output = [];
            }

            if (accepted)
            {
                ready.Write(output);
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
