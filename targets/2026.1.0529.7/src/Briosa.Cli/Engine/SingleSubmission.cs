using System.Buffers.Binary;
using System.Net.Http;

namespace Briosa.Cli.Engine;

/// <summary>
/// Makes a second submission of a request impossible below the gRPC client. The
/// gRPC client has no retry policy, but <see cref="SocketsHttpHandler"/> resends a
/// request on its own when the server refuses the HTTP/2 stream or closes the
/// connection before processing it. Every logical request the channel starts
/// permits exactly one new HTTP/2 stream; the connection's outgoing bytes are read
/// frame by frame, and a HEADERS frame that would open a stream beyond the permits
/// is never written. The write fails instead, the connection is torn down, and the
/// call fails without the server receiving a second request.
/// <para>
/// <b>Invariant:</b> a permit is granted to one logical request and never outlives it.
/// When a request ends without a response (it was cancelled before its stream opened,
/// cancelled between the grant and the send, or failed in any other way), every permit
/// that no stream has used is retired. Only one request is in flight on a connection at a
/// time, in the CLI (one RPC after another) and in the MCP session (one tool call after
/// another), so the unused permits are that request's own. Were two requests ever in
/// flight at once, retiring could take the other's permit too; that only refuses a
/// stream, and never lets one more open than requests were granted.
/// </para>
/// <para>
/// <b>Abandoned calls.</b> The guard also records, once and for good, that a request on
/// this connection was abandoned: its stream was opened, and the client stopped before
/// it had read the response to its end. That happens when the caller cancels, a
/// deadline passes, the response is larger than the receive limit or cannot be read,
/// or the stream is reset. The server's runtime can then fail to answer the next call
/// on the same connection (dotnet/aspnetcore#70124), so a connection that carried an
/// abandoned call is not used again by a session that keeps it. Three places record it,
/// so that no call site has to: a call that fails after its stream opened and before
/// its response was read to the end (<see cref="AbandonmentInterceptor"/>, for every
/// RPC on the channel), a request that fails after its stream opened, and an RST_STREAM
/// frame the client writes.
/// </para>
/// </summary>
internal sealed class SubmissionGuard
{
    private readonly Lock _lock = new();
    private int _permitted;
    private int _opened;
    private int _blocked;
    private int _started;
    private int _abandoned;
    private string? _abandonedMethod;
    private GuardedRequest? _current;

    /// <summary>A stream was refused because its request had already opened one.</summary>
    public bool ResendBlocked => Volatile.Read(ref _blocked) > 0;

    /// <summary>A request on this connection was abandoned after its stream was opened.</summary>
    public bool Abandoned => Volatile.Read(ref _abandoned) != 0;

    /// <summary>How many requests have been started on this connection.</summary>
    public int Started => Volatile.Read(ref _started);

    /// <summary>
    /// How many requests have opened their stream on this connection: their HEADERS frame
    /// was let through to be written. Evidence only; nothing is decided by it.
    /// </summary>
    public int Opened => Volatile.Read(ref _opened);

    /// <summary>
    /// The method of the first call that failed once a request on this connection had been
    /// abandoned: with one request at a time, the abandoned call itself. Null when no failed
    /// call has seen the connection abandoned. Evidence only; nothing is decided by it.
    /// </summary>
    public string? AbandonedMethod
    {
        get
        {
            lock (_lock)
            {
                return _abandonedMethod;
            }
        }
    }

    /// <summary>Names the call that failed, if this connection now carries an abandoned request.</summary>
    public void NameAbandoned(string method)
    {
        lock (_lock)
        {
            if (Volatile.Read(ref _abandoned) != 0)
            {
                _abandonedMethod ??= method;
            }
        }
    }

    /// <summary>Grants the next request its one stream and starts tracking it.</summary>
    public GuardedRequest Permit()
    {
        lock (_lock)
        {
            _permitted++;
            var request = new GuardedRequest(++_started, _opened);
            _current = request;
            return request;
        }
    }

    /// <summary>
    /// A call failed. If the request it started opened its stream and its response was
    /// not read to the end, the call was abandoned.
    /// </summary>
    public void CallFailed(int startedBefore)
    {
        lock (_lock)
        {
            if (_current is { } request && request.Number > startedBefore && OpenedStream(request) &&
                !request.ReadToEnd)
            {
                Volatile.Write(ref _abandoned, 1);
            }
        }
    }

    /// <summary>A request failed before its response arrived; abandoned if its stream had opened.</summary>
    public void RequestFailed(GuardedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_lock)
        {
            if (OpenedStream(request))
            {
                Volatile.Write(ref _abandoned, 1);
            }
        }
    }

    /// <summary>The client reset a stream: whatever it was, it was not read to the end.</summary>
    public void StreamReset() => Volatile.Write(ref _abandoned, 1);

    // One request at a time per connection, so a stream opened after a request began is its own.
    private bool OpenedStream(GuardedRequest request) => _opened > request.OpenedBefore;

    /// <summary>Retires every permit that no stream has used, when a request ended without a response.</summary>
    public void RetireUnused()
    {
        lock (_lock)
        {
            _permitted = _opened;
        }
    }

    public bool TryOpenStream()
    {
        lock (_lock)
        {
            if (_opened >= _permitted)
            {
                _blocked++;
                return false;
            }

            _opened++;
            return true;
        }
    }
}

/// <summary>One request the guard tracks: its number, and whether its response was read to the end.</summary>
internal sealed class GuardedRequest(int number, int openedBefore)
{
    private int _readToEnd;

    public int Number { get; } = number;

    /// <summary>How many streams the connection had opened before this request began.</summary>
    public int OpenedBefore { get; } = openedBefore;

    public bool ReadToEnd => Volatile.Read(ref _readToEnd) != 0;

    public void Complete() => Volatile.Write(ref _readToEnd, 1);
}

/// <summary>
/// Grants one stream to each request the gRPC channel sends, retires the grant if the
/// request ends without a response, and observes whether each response is read to its
/// end.
/// </summary>
internal sealed class SubmissionHandler(SubmissionGuard guard, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The response owns its content and disposes the observed content, which disposes the original.")]
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var tracked = guard.Permit();
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            guard.RequestFailed(tracked);
            guard.RetireUnused();
            throw;
        }

        return Observe(response, tracked);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The response owns its content and disposes the observed content, which disposes the original.")]
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tracked = guard.Permit();
        HttpResponseMessage response;
        try
        {
            response = base.Send(request, cancellationToken);
        }
        catch
        {
            guard.RequestFailed(tracked);
            guard.RetireUnused();
            throw;
        }

        return Observe(response, tracked);
    }

    // A gRPC response whose status is in its headers (trailers-only) has no body to read;
    // any other is read to its end only when a read returns no more bytes.
    private static HttpResponseMessage Observe(HttpResponseMessage response, GuardedRequest tracked)
    {
        if (response.Headers.Contains("grpc-status"))
        {
            tracked.Complete();
            return response;
        }

        response.Content = new EndObservingContent(response.Content, tracked);
        return response;
    }

    private sealed class EndObservingContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly GuardedRequest _tracked;

        public EndObservingContent(HttpContent inner, GuardedRequest tracked)
        {
            _inner = inner;
            _tracked = tracked;
            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
        {
            var source = await CreateContentReadStreamAsync().ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                await source.CopyToAsync(stream).ConfigureAwait(false);
            }
        }

        protected override async Task<Stream> CreateContentReadStreamAsync() =>
            new EndObservingStream(await _inner.ReadAsStreamAsync().ConfigureAwait(false), _tracked);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            new EndObservingStream(await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), _tracked);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class EndObservingStream(Stream inner, GuardedRequest tracked) : Stream
    {
        public override bool CanRead => inner.CanRead;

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

        public override int Read(Span<byte> buffer) => Ended(inner.Read(buffer), buffer.Length);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Ended(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);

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

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        private int Ended(int read, int requested)
        {
            if (read == 0 && requested > 0)
            {
                tracked.Complete();
            }

            return read;
        }
    }
}

/// <summary>
/// The connection stream, reading the client's outgoing HTTP/2 frames. Only the
/// frame headers are inspected: a HEADERS frame (type 1) on a stream identifier
/// higher than any before opens a new stream, and needs a permit; an RST_STREAM frame
/// (type 3) abandons a stream.
/// </summary>
internal sealed class SubmissionGuardStream(Stream inner, SubmissionGuard guard) : Stream
{
    private const int PrefaceLength = 24;
    private const int FrameHeaderLength = 9;
    private const byte HeadersFrame = 0x1;
    private const byte RstStreamFrame = 0x3;

    private readonly byte[] _header = new byte[FrameHeaderLength];
    private int _prefaceRemaining = PrefaceLength;
    private int _headerFilled;
    private long _payloadRemaining;
    private uint _highestStream;
    private bool _poisoned;

    public override bool CanRead => inner.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => inner.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) => inner.Read(buffer);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        inner.ReadAsync(buffer, offset, count, cancellationToken);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        inner.ReadAsync(buffer, cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var allowed = Inspect(buffer);
        inner.Write(buffer[..allowed]);
        ThrowIfBlocked(allowed, buffer.Length);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var allowed = Inspect(buffer.Span);
        await inner.WriteAsync(buffer[..allowed], cancellationToken).ConfigureAwait(false);
        ThrowIfBlocked(allowed, buffer.Length);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private void ThrowIfBlocked(int allowed, int length)
    {
        if (allowed < length || _poisoned)
        {
            _poisoned = true;
            throw new IOException("A second submission of the same request was blocked.");
        }
    }

    // Returns how many leading bytes may be written: all of them, or the bytes before
    // the first frame header that would open an unpermitted stream.
    private int Inspect(ReadOnlySpan<byte> buffer)
    {
        if (_poisoned)
        {
            return 0;
        }

        var index = 0;
        while (index < buffer.Length)
        {
            if (_prefaceRemaining > 0)
            {
                var take = Math.Min(_prefaceRemaining, buffer.Length - index);
                _prefaceRemaining -= take;
                index += take;
                continue;
            }

            if (_payloadRemaining > 0)
            {
                var take = (int)Math.Min(_payloadRemaining, buffer.Length - index);
                _payloadRemaining -= take;
                index += take;
                continue;
            }

            var headerStart = index - _headerFilled;
            var copy = Math.Min(FrameHeaderLength - _headerFilled, buffer.Length - index);
            buffer.Slice(index, copy).CopyTo(_header.AsSpan(_headerFilled));
            _headerFilled += copy;
            index += copy;
            if (_headerFilled < FrameHeaderLength)
            {
                continue;
            }

            _headerFilled = 0;
            _payloadRemaining = (_header[0] << 16) | (_header[1] << 8) | _header[2];
            var stream = BinaryPrimitives.ReadUInt32BigEndian(_header.AsSpan(5)) & 0x7FFF_FFFF;
            if (_header[3] == RstStreamFrame)
            {
                guard.StreamReset();
            }

            if (_header[3] == HeadersFrame && stream > _highestStream)
            {
                if (!guard.TryOpenStream())
                {
                    _poisoned = true;
                    return Math.Max(0, headerStart);
                }

                _highestStream = stream;
            }
        }

        return buffer.Length;
    }
}
