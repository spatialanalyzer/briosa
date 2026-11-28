using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;

namespace Briosa.Cli.Engine;

/// <summary>
/// How long one connection lives. A CLI command uses its connection for a few RPCs and
/// closes it. The MCP server keeps one connection for a whole attachment, possibly for
/// hours with long pauses between tool calls, so it never closes the connection for
/// idleness and sends HTTP/2 PING frames while it is open: the server closes an HTTP/2
/// connection that has carried no frame for its keep-alive timeout (Kestrel's default
/// is 130 seconds), and a PING both resets that timer and shows that the server still
/// answers. A PING is not an RPC: it reaches no service, and the server neither logs
/// nor admits it.
/// </summary>
internal sealed record ConnectionOptions(TimeSpan? KeepAlivePingDelay, TimeSpan KeepAlivePingTimeout)
{
    /// <summary>One CLI command: the HTTP client's defaults, no PING frames.</summary>
    public static ConnectionOptions Command { get; } = new(null, TimeSpan.FromSeconds(20));

    /// <summary>One MCP attachment: a PING after 30 seconds without a frame, answered within 20.</summary>
    public static ConnectionOptions Attachment { get; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20));
}

/// <summary>
/// One gRPC channel to one loopback server, over exactly one TCP connection. The
/// session is bound to the server it verified: if that connection is lost, the
/// channel never opens another, so a server that restarted on the same port, which
/// could be older and ignore the caller restriction, never receives a call that was
/// checked against its predecessor. It never retries: no service config is set, so
/// the client has no retry or hedging policy, and a <see cref="SubmissionGuard"/>
/// stops the HTTP stack from resending a request on the same connection. It never
/// calls a lifecycle RPC; the only RPCs it sends are the two discovery reads and one
/// MP call.
/// </summary>
internal sealed class BriosaConnection : IDisposable
{
    private readonly GrpcChannel _channel;
    private readonly DiscoveryService.DiscoveryServiceClient _discovery;
    private readonly SubmissionGuard _submissions = new();
    private readonly ReceiveEvidence _received = new();
    private int _connectAttempts;
    private int _lost;
    private int _verified;

    public BriosaConnection(LoopbackEndpoint endpoint)
        : this(endpoint, ConnectionOptions.Command)
    {
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The channel owns the handler chain and disposes it with itself (DisposeHttpClient).")]
    public BriosaConnection(LoopbackEndpoint endpoint, ConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(options);
        Endpoint = endpoint;
        var handler = new SocketsHttpHandler
        {
            // Loopback only: never route through a system proxy and never follow a
            // redirect somewhere else.
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = BridgeContract.ConnectTimeout,
            EnableMultipleHttp2Connections = false,
            // Every response fits the stream window, so the server never waits on it.
            InitialHttp2StreamWindowSize = BridgeContract.ClientStreamWindowBytes,
            // Connect to the parsed loopback address itself, never to a resolved name,
            // and at most once per session.
            ConnectCallback = ConnectOnceAsync
        };
        if (options.KeepAlivePingDelay is { } delay)
        {
            // Closing an idle connection would end the attachment: the channel never
            // opens another one.
            handler.PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan;
            handler.KeepAlivePingDelay = delay;
            handler.KeepAlivePingTimeout = options.KeepAlivePingTimeout;
            handler.KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always;
        }

        _channel = GrpcChannel.ForAddress(endpoint.Uri, new GrpcChannelOptions
        {
            HttpHandler = new SubmissionHandler(_submissions,
                new ReceiveEvidenceHandler(_received, BridgeContract.ClientReceiveLimitBytes, handler)),
            DisposeHttpClient = true,
            MaxReceiveMessageSize = BridgeContract.ClientReceiveLimitBytes,
            MaxSendMessageSize = BridgeContract.ServerReceiveLimitBytes,
            ThrowOperationCanceledOnCancellation = false
        });
        // Every call, discovery and MP alike, is observed for abandonment.
        Invoker = _channel.CreateCallInvoker().Intercept(new AbandonmentInterceptor(_submissions));
        _discovery = new DiscoveryService.DiscoveryServiceClient(Invoker);
    }

    public LoopbackEndpoint Endpoint { get; }

    public CallInvoker Invoker { get; }

    /// <summary>The verified connection was lost and the channel refused to open another.</summary>
    public bool ReconnectRefused => Volatile.Read(ref _connectAttempts) > 1;

    /// <summary>The HTTP stack tried to submit a request a second time and was stopped.</summary>
    public bool ResendBlocked => _submissions.ResendBlocked;

    /// <summary>A response declared a message larger than this CLI's receive limit.</summary>
    public bool ReceiveLimitExceeded => _received.LimitExceeded;

    /// <summary>
    /// The one TCP connection was opened and has since ended: the server closed it or
    /// stopped answering, it failed, or the HTTP client tore it down. Nothing can be
    /// sent on this channel any more.
    /// </summary>
    public bool ConnectionLost => Volatile.Read(ref _lost) != 0;

    /// <summary>
    /// A call on this connection was abandoned after it was sent, before its response was
    /// read to the end. The server's runtime can then fail to answer the next call on the
    /// connection; see <see cref="SubmissionGuard"/>.
    /// </summary>
    public bool CallAbandoned => _submissions.Abandoned;

    /// <summary>
    /// How many requests have been written on this connection, each on its own stream.
    /// Evidence for the texts that say what a call sent; nothing is decided by it.
    /// </summary>
    public int RequestsWritten => _submissions.Opened;

    /// <summary>
    /// The full method name of the call that was abandoned on this connection, when a failed
    /// call found it so, for example <c>/briosa.DiscoveryService/ListCapabilities</c>.
    /// Evidence for the texts that report it; nothing is decided by it.
    /// </summary>
    public string? AbandonedMethod => _submissions.AbandonedMethod;

    /// <summary>A command verified the server on this connection in full: identity, target, compatibility, and listing.</summary>
    public bool Verified => Volatile.Read(ref _verified) != 0;

    /// <summary>Records that a command verified the server on this connection in full.</summary>
    public void MarkVerified() => Interlocked.Exchange(ref _verified, 1);

    /// <summary>
    /// Whether this channel can no longer carry a call to the server it verified: its
    /// connection ended, a reconnect was refused, or a resend was blocked, which tears
    /// the connection down; or a call on it was abandoned. A CLI command ends after any
    /// failed RPC, so only a session that keeps the connection reads this.
    /// </summary>
    public bool Unusable => ConnectionLost || ReconnectRefused || ResendBlocked || CallAbandoned;

    /// <summary>
    /// Starts a new command on a connection that an attachment shares between
    /// commands, so that evidence one command observed is not read as another's.
    /// </summary>
    public void BeginCommand() => _received.Reset();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The returned stream owns the socket; on failure the socket is disposed here.")]
    private async ValueTask<Stream> ConnectOnceAsync(SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _connectAttempts) > 1)
        {
            throw new IOException("The verified connection is gone, and this session does not reconnect.");
        }

        var socket = new Socket(Endpoint.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(Endpoint.Address, Endpoint.Port), cancellationToken)
                .ConfigureAwait(false);
            return new SubmissionGuardStream(
                new LifetimeObservingStream(new NetworkStream(socket, ownsSocket: true), MarkLost), _submissions);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private void MarkLost() => Interlocked.Exchange(ref _lost, 1);

    public async Task<GetServerInfoResponse> GetServerInfoAsync(CancellationToken cancellationToken)
    {
        using var call = _discovery.GetServerInfoAsync(new GetServerInfoRequest(),
            deadline: DateTime.UtcNow.Add(BridgeContract.DiscoveryDeadline),
            cancellationToken: cancellationToken);
        return await call.ResponseAsync.ConfigureAwait(false);
    }

    public async Task<ListCapabilitiesResponse> ListCapabilitiesAsync(bool includeDenied,
        CancellationToken cancellationToken)
    {
        using var call = _discovery.ListCapabilitiesAsync(new ListCapabilitiesRequest { IncludeDenied = includeDenied },
            deadline: DateTime.UtcNow.Add(BridgeContract.DiscoveryDeadline),
            cancellationToken: cancellationToken);
        return await call.ResponseAsync.ConfigureAwait(false);
    }

    public void Dispose() => _channel.Dispose();

    /// <summary>
    /// Passes every byte through unchanged and reports, once, that the connection has
    /// ended: the server closed it (a read returns no bytes), a read or write failed,
    /// or the HTTP client disposed it, which it does whenever it gives a connection up.
    /// </summary>
    private sealed class LifetimeObservingStream(Stream inner, Action ended) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => Observe(inner.Flush);

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            ObserveAsync(() => inner.FlushAsync(cancellationToken));

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int read;
            try
            {
                read = inner.Read(buffer);
            }
            catch
            {
                ended();
                throw;
            }

            return Ended(read, buffer.Length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read;
            try
            {
                read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                ended();
                throw;
            }

            return Ended(read, buffer.Length);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try
            {
                inner.Write(buffer);
            }
            catch
            {
                ended();
                throw;
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                ended();
                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ended();
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            ended();
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        // A read into an empty buffer returns no bytes without the connection ending.
        private int Ended(int read, int requested)
        {
            if (read == 0 && requested > 0)
            {
                ended();
            }

            return read;
        }

        private void Observe(Action action)
        {
            try
            {
                action();
            }
            catch
            {
                ended();
                throw;
            }
        }

        private async Task ObserveAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch
            {
                ended();
                throw;
            }
        }
    }
}
