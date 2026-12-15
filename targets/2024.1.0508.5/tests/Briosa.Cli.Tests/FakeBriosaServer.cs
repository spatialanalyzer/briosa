using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Briosa.Cli.Engine;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace Briosa.Cli.Tests;

/// <summary>
/// An in-process loopback HTTP/2 server that speaks gRPC framing by hand, so a test
/// controls every byte the CLI sees: the discovery answers, the MP reply, and its
/// trailers, including missing, duplicated, and undecodable ones. It records every
/// RPC it receives with its caller restriction header values.
/// </summary>
internal sealed class FakeBriosaServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _concurrent;
    private int _maximumConcurrent;

    private FakeBriosaServer(WebApplication app, string endpoint)
    {
        _app = app;
        Endpoint = endpoint;
    }

    public string Endpoint { get; }

    public Func<FakeReply>? ServerInfoReply { get; set; }

    public GetServerInfoResponse ServerInfo { get; set; } = DefaultServerInfo();

    public ListCapabilitiesResponse AllCapabilities { get; set; } = ServerProjection.AllCapabilities;

    /// <summary>When set, answers <c>ListCapabilities</c> instead of <see cref="AllCapabilities"/>.</summary>
    public Func<FakeReply>? CapabilitiesReply { get; set; }

    /// <summary>The reply to the next MP call. Discovery is answered from the two properties above.</summary>
    public Func<ReceivedCall, FakeReply> Reply { get; set; } = _ => FakeReply.Status(StatusCode.Unimplemented);

    public ConcurrentQueue<ReceivedCall> Calls { get; } = new();

    /// <summary>Called for each method at handler entry, before reading the request body.</summary>
    public Action<string>? HandlerEntered { get; set; }

    public IReadOnlyList<ReceivedCall> MpCalls => Calls.Where(call => !call.Path.StartsWith(
        "/briosa.DiscoveryService/", StringComparison.Ordinal)).ToArray();

    /// <summary>Completes when an MP call has been received, before it is answered.</summary>
    public TaskCompletionSource MpCallReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Released once for each MP call received, before it is answered.</summary>
    public SemaphoreSlim MpCallArrivals { get; } = new(0);

    /// <summary>The most MP calls this server was answering at the same time.</summary>
    public int MaximumConcurrentMpCalls => Volatile.Read(ref _maximumConcurrent);

    /// <summary>The distinct connections that carried at least one RPC.</summary>
    public int Connections => Calls.Select(call => call.ConnectionId).Distinct(StringComparer.Ordinal).Count();

    /// <summary>
    /// What Server 0.14.0 for this target says about itself. It is the first release the
    /// CLI works with, at the first revision of the compatibility major the CLI requires.
    /// </summary>
    public static GetServerInfoResponse DefaultServerInfo(uint revision = 0) => new()
    {
        Version = new VersionCoordinates
        {
            BriosaVersion = "0.14.0",
            ProtocolPackage = "briosa",
            SpatialAnalyzerTarget = Wire.Target,
            InteropFingerprint = "sha256:fake",
            SourceRevision = new string('a', 40)
        },
        Compatibility = new CompatibilityContract { Major = Wire.CompatibilityMajor, Revision = revision },
        WorkerState = WorkerRuntimeState.Ready,
        SpatialAnalyzerConnectionState = SpatialAnalyzerConnectionState.Connected,
        SpatialAnalyzerExecutionReadinessState = SpatialAnalyzerExecutionReadinessState.ExecutionReady,
        ReadyForMp = true,
        TargetIsolationMode = TargetIsolationMode.SingleTenant,
        ActivatedSdkIdentity = new RuntimeIdentityEvidence
        {
            Version = Wire.Target,
            Source = RuntimeIdentityEvidenceSource.RuntimeVerification,
            MatchState = RuntimeIdentityMatchState.ExactMatch
        },
        ConnectedSpatialAnalyzerIdentity = new RuntimeIdentityEvidence
        {
            Version = Wire.Target,
            Source = RuntimeIdentityEvidenceSource.OperatorAttestation,
            MatchState = RuntimeIdentityMatchState.ExactMatch
        },
        ConfiguredSpatialAnalyzerInteractionMode = ConfiguredSpatialAnalyzerInteractionMode.Silent
    };

    /// <summary>
    /// Starts the fake on a loopback port. <paramref name="keepAliveTimeout"/> replaces
    /// Kestrel's default 130 seconds after which it closes an HTTP/2 connection that
    /// carried no frame.
    /// </summary>
    public static async Task<FakeBriosaServer> StartAsync(int port = 0, TimeSpan? keepAliveTimeout = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            if (keepAliveTimeout is { } timeout)
            {
                options.Limits.KeepAliveTimeout = timeout;
            }

            options.Listen(IPAddress.Loopback, port, listener => listener.Protocols = HttpProtocols.Http2);
        });
        var app = builder.Build();
        FakeBriosaServer? server = null;
        app.Run(context => server!.HandleAsync(context));
        await app.StartAsync().ConfigureAwait(true);
        var address = new Uri(app.Urls.Single());
        server = new FakeBriosaServer(app, $"http://127.0.0.1:{address.Port}");
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(true);
        await _app.DisposeAsync().ConfigureAwait(true);
        MpCallArrivals.Dispose();
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        HandlerEntered?.Invoke(path);
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        var frame = body.ToArray();
        var payload = frame.Length >= 5 ? frame[5..] : [];
        var call = new ReceivedCall(
            path,
            context.Request.Headers[Wire.CallerRestrictionHeader].Select(value => value ?? string.Empty).ToArray(),
            context.Request.Headers.ContainsKey(Wire.CallerRestrictionHeader + "-bin"),
            payload,
            context.Connection.Id);
        Calls.Enqueue(call);
        FakeReply reply;
        switch (path)
        {
            case "/briosa.DiscoveryService/GetServerInfo":
                reply = ServerInfoReply?.Invoke() ?? FakeReply.Ok(ServerInfo);
                break;
            case "/briosa.DiscoveryService/ListCapabilities" when CapabilitiesReply is { } capabilitiesReply:
                reply = capabilitiesReply();
                break;
            case "/briosa.DiscoveryService/ListCapabilities":
                var request = ListCapabilitiesRequest.Parser.ParseFrom(payload);
                var response = AllCapabilities.Clone();
                if (!request.IncludeDenied)
                {
                    var admitted = response.Operations.Where(operation =>
                        operation.Admission == OperationAdmission.Admitted).ToArray();
                    response.Operations.Clear();
                    response.Operations.AddRange(admitted);
                }

                reply = FakeReply.Ok(response);
                break;
            default:
                // The reply is fixed before the arrival is signalled, so a test that reacts
                // to the arrival by changing Reply changes only later calls.
                var fixedReply = Reply(call);
                var concurrent = Interlocked.Increment(ref _concurrent);
                InterlockedMaximum(ref _maximumConcurrent, concurrent);
                try
                {
                    MpCallReceived.TrySetResult();
                    MpCallArrivals.Release();
                    await fixedReply.WriteAsync(context).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _concurrent);
                }

                return;
        }

        await reply.WriteAsync(context).ConfigureAwait(false);
    }

    private static void InterlockedMaximum(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) &&
            Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}

/// <summary>One RPC as the fake received it.</summary>
internal sealed record ReceivedCall(string Path, string[] RestrictionValues, bool BinaryRestrictionPresent, byte[] Payload,
    string ConnectionId = "");

/// <summary>How the fake answers one RPC.</summary>
internal sealed class FakeReply
{
    private readonly Func<HttpContext, Task> _write;

    private FakeReply(Func<HttpContext, Task> write) => _write = write;

    public Task WriteAsync(HttpContext context) => _write(context);

    public static FakeReply Ok(IMessage message) => new(async context =>
    {
        context.Response.ContentType = "application/grpc";
        await context.Response.StartAsync().ConfigureAwait(false);
        await WriteMessageAsync(context, message).ConfigureAwait(false);
        context.Response.AppendTrailer("grpc-status", "0");
    });

    /// <summary>Flushes headers, then lets the test release the message and final status separately.</summary>
    public static FakeReply StagedUnary(IMessage? message, StatusCode status, Task releaseMessage,
        Task? releaseStatus = null, Action? beforeHeaders = null) =>
        new(async context =>
        {
            beforeHeaders?.Invoke();
            context.Response.ContentType = "application/grpc";
            await context.Response.StartAsync().ConfigureAwait(false);
            await context.Response.Body.FlushAsync().ConfigureAwait(false);
            try
            {
                await releaseMessage.WaitAsync(context.RequestAborted).ConfigureAwait(false);
                if (message is not null)
                {
                    await WriteMessageAsync(context, message).ConfigureAwait(false);
                }

                if (releaseStatus is not null)
                {
                    await context.Response.Body.FlushAsync().ConfigureAwait(false);
                    await releaseStatus.WaitAsync(context.RequestAborted).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                return;
            }

            context.Response.AppendTrailer("grpc-status", ((int)status).ToString(CultureInfo.InvariantCulture));
        });

    private static async Task WriteMessageAsync(HttpContext context, IMessage message)
    {
        var bytes = message.ToByteArray();
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(1), (uint)bytes.Length);
        await context.Response.Body.WriteAsync(header).ConfigureAwait(false);
        await context.Response.Body.WriteAsync(bytes).ConfigureAwait(false);
    }

    public static FakeReply Error(StatusCode status, OperationError error) =>
        WithTrailers(status, (Wire.OperationErrorTrailer, Convert.ToBase64String(error.ToByteArray())));

    public static FakeReply Status(StatusCode status) => WithTrailers(status);

    /// <summary>Raw trailer entries, so a test can send a malformed or duplicated error trailer.</summary>
    public static FakeReply WithTrailers(StatusCode status, params (string Name, string Value)[] trailers) =>
        new(context =>
        {
            context.Response.ContentType = "application/grpc";
            context.Response.AppendTrailer("grpc-status", ((int)status).ToString(CultureInfo.InvariantCulture));
            context.Response.AppendTrailer("grpc-message", "The request is invalid.");
            foreach (var (name, value) in trailers)
            {
                context.Response.AppendTrailer(name, value);
            }

            return Task.CompletedTask;
        });

    /// <summary>Exactly the status, text, and trailers a server-side exception carries.</summary>
    public static FakeReply FromRpcException(RpcException exception) => new(context =>
    {
        context.Response.ContentType = "application/grpc";
        context.Response.AppendTrailer("grpc-status", ((int)exception.StatusCode).ToString(CultureInfo.InvariantCulture));
        context.Response.AppendTrailer("grpc-message", exception.Status.Detail);
        foreach (var entry in exception.Trailers)
        {
            context.Response.AppendTrailer(entry.Key, entry.IsBinary ? Convert.ToBase64String(entry.ValueBytes) : entry.Value);
        }

        return Task.CompletedTask;
    });

    /// <summary>An OK response that also carries extra trailers, such as an error trailer.</summary>
    public static FakeReply OkWithTrailers(IMessage message, params (string Name, string Value)[] trailers) => new(async context =>
    {
        context.Response.ContentType = "application/grpc";
        await context.Response.StartAsync().ConfigureAwait(false);
        await WriteMessageAsync(context, message).ConfigureAwait(false);
        context.Response.AppendTrailer("grpc-status", "0");
        foreach (var (name, value) in trailers)
        {
            context.Response.AppendTrailer(name, value);
        }
    });

    /// <summary>
    /// Refuses the HTTP/2 stream with RST_STREAM REFUSED_STREAM before reading the
    /// request, as a server does that has not processed it.
    /// </summary>
    public static FakeReply RefuseStream() => new(context =>
    {
        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResetFeature>()!.Reset(0x7);
        return Task.CompletedTask;
    });

    /// <summary>Holds the call open until the client gives up.</summary>
    public static FakeReply Hang() => new(async context =>
    {
        try
        {
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    });

    /// <summary>Waits, then answers as <paramref name="reply"/> does.</summary>
    public static FakeReply Delayed(TimeSpan delay, FakeReply reply) => new(async context =>
    {
        await Task.Delay(delay, context.RequestAborted).ConfigureAwait(false);
        await reply.WriteAsync(context).ConfigureAwait(false);
    });

    /// <summary>Drops the stream after the request arrived, with no status and no trailers.</summary>
    public static FakeReply Drop() => new(context =>
    {
        context.Abort();
        return Task.CompletedTask;
    });

    /// <summary>
    /// Starts the response, sends only its first <paramref name="bytes"/> bytes of the framed
    /// message, signals <paramref name="sent"/>, and then holds the call open until the
    /// client gives up: a response that starts and then stalls.
    /// </summary>
    public static FakeReply Stall(IMessage message, int bytes, TaskCompletionSource? sent = null) => new(async context =>
    {
        context.Response.ContentType = "application/grpc";
        await context.Response.StartAsync().ConfigureAwait(false);
        var payload = message.ToByteArray();
        var framed = new byte[5 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(framed.AsSpan(1), (uint)payload.Length);
        payload.CopyTo(framed, 5);
        await context.Response.Body.WriteAsync(framed.AsMemory(0, Math.Min(bytes, framed.Length))).ConfigureAwait(false);
        await context.Response.Body.FlushAsync().ConfigureAwait(false);
        sent?.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    });
}
