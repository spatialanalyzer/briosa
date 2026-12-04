using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Briosa.Cli.Tests.Mcp;
using Google.Protobuf;
using Grpc.Core;
using static Briosa.Cli.Tests.ApplicationLifecycleCommandTests;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;

namespace Briosa.Cli.Tests;

public sealed class LifecycleRequestTimingTests
{
    private const string Info = "/briosa.DiscoveryService/GetServerInfo";
    private const string Capabilities = "/briosa.DiscoveryService/ListCapabilities";

    [Fact]
    public async Task AnUnrecognizedLifecycleCommandKeepsTheOrdinaryUsagePayload()
    {
        var run = await CliRun.RunAsync(["lifecycle", "unknown"]);

        Assert.Equal(2, run.ExitCode);
        Assert.Equal("usage", Assert.Single(run.Data).Key);
    }

    [Fact]
    public async Task CliAndMcpReportDiscoveryChangeAndRefreshInDispatchOrder()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var clock = new HandlerClock(server);
        var environment = TestEnvironment.Shared.Environment with { Time = clock };
        server.Reply = call => call.Path switch
        {
            Launch => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Running() }),
            Close => FakeReply.Ok(new CloseOwnedSpatialAnalyzerResponse { State = NotRunning() }),
            Read => SdkRead(State(SpatialAnalyzerSdkState.Stopped)),
            _ => throw new InvalidOperationException("Unexpected method.")
        };
        string[] launchCalls = [Info, Capabilities, Launch, Info, Read];
        string[] closeCalls = [Info, Capabilities, Close, Info, Read];

        var cli = await CliRun.RunAsync(
            ApplicationLifecycleCommandTests.Arguments(LaunchCommand, server, "--start-minimized"), environment);
        Assert.Equal(0, cli.ExitCode);
        Assert.Equal(launchCalls, clock.Methods);
        AssertTimings(cli.Data, launchCalls);

        await using var mcp = McpRun.Start(server.Endpoint, environment, allowed: [Grant]);
        await mcp.InitializeAsync();
        var launched = await mcp.ToolAsync(2, "briosa_launch_spatial_analyzer", """{"start_minimized":true}""");
        Assert.Equal("succeeded", launched.Outcome);
        Assert.Equal(launchCalls.Concat(launchCalls), clock.Methods);
        AssertTimings(launched.Data, launchCalls, offset: 5);

        var refused = await mcp.ToolAsync(3, "briosa_close_owned_spatial_analyzer", """{"expected_application_generation":0}""");
        Assert.Equal("usage_error", refused.Outcome);
        Assert.Empty(refused.Data["grpc_requests"]!.AsArray());
        Assert.Equal(launchCalls.Concat(launchCalls), clock.Methods);

        var closed = await mcp.ToolAsync(4, "briosa_close_owned_spatial_analyzer", """{"expected_application_generation":7}""");
        Assert.Equal("succeeded", closed.Outcome);
        Assert.Equal(launched.AttachmentId, closed.AttachmentId);
        Assert.Equal(launchCalls.Concat(launchCalls).Concat(closeCalls), clock.Methods);
        AssertTimings(closed.Data, closeCalls, offset: 10);
    }

    [Theory]
    [InlineData(true, "CANCELLED")]
    [InlineData(false, "DEADLINE_EXCEEDED")]
    public async Task AnInterruptedChangeIncludesItsClientObservedStatus(bool cancel, string status)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var clock = new HandlerClock(server);
        var environment = TestEnvironment.Shared.Environment with { Time = clock };
        server.Reply = call => call.Path == Launch
            ? cancel ? FakeReply.Hang() : FakeReply.Status(StatusCode.DeadlineExceeded)
            : throw new InvalidOperationException("Unexpected method.");

        using var caller = new CancellationTokenSource();
        var pending = CliRun.RunAsync(ApplicationLifecycleCommandTests.Arguments(LaunchCommand, server),
            environment, caller.Token);
        if (cancel)
        {
            await server.MpCallReceived.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await caller.CancelAsync();
        }

        var result = await pending;
        string[] methods = [Info, Capabilities, Launch];
        Assert.Equal(methods, clock.Methods);
        AssertTimings(result.Data, methods, lastStatus: status);
        Assert.Equal(16, result.ExitCode);
        Assert.Equal("lifecycle_outcome_unknown", result.Outcome);
        Assert.True(RequestSent(result));
    }

    [Theory]
    [InlineData(StatusCode.OK, "OK")]
    [InlineData(StatusCode.FailedPrecondition, "FAILED_PRECONDITION")]
    [InlineData(StatusCode.Cancelled, "CANCELLED")]
    [InlineData(StatusCode.DeadlineExceeded, "DEADLINE_EXCEEDED")]
    public async Task TimingCoversTheIntervalFromHeadersToUnaryCompletion(StatusCode status, string statusName)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var clock = new HandlerClock(server);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancel = status == StatusCode.Cancelled;
        var reply = status == StatusCode.OK || cancel ? new LaunchSpatialAnalyzerResponse { State = Running() } : null;
        var wireStatus = status == StatusCode.OK ? StatusCode.OK : StatusCode.FailedPrecondition;
        // A cancelled call receives its message and never its status.
        var holdStatus = cancel ? new TaskCompletionSource().Task : null;
        server.Reply = _ => FakeReply.StagedUnary(reply, wireStatus, finish.Task, holdStatus,
            beforeHeaders: () => clock.Advance(12.5));

        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        using var connection = new BriosaConnection(endpoint!);
        using var caller = new CancellationTokenSource();
        using var timings = new LifecycleRequestTimings(clock);
        // The caller cancels from the response parser, on the gRPC client's own thread, after
        // the message and before the status. Cancelling from the test's thread right after the
        // headers races the client while it opens the response body: when the cancellation
        // disposes the response first, the client reports INTERNAL or UNAVAILABLE (#517).
        var method = new Method<LaunchSpatialAnalyzerRequest, LaunchSpatialAnalyzerResponse>(
            MethodType.Unary, "briosa.SpatialAnalyzerLifecycle", "LaunchSpatialAnalyzer",
            Marshallers.Create<LaunchSpatialAnalyzerRequest>(request => request.ToByteArray(),
                LaunchSpatialAnalyzerRequest.Parser.ParseFrom),
            Marshallers.Create<LaunchSpatialAnalyzerResponse>(response => response.ToByteArray(), bytes =>
            {
                var response = LaunchSpatialAnalyzerResponse.Parser.ParseFrom(bytes);
                if (cancel)
                {
                    caller.Cancel();
                }

                return response;
            }));
        // Use the real gRPC deadline. The clock advanced below measures the call but does not drive it.
        using var call = connection.Invoker.AsyncUnaryCall(method, host: null, new CallOptions(
            deadline: status == StatusCode.DeadlineExceeded ? DateTime.UtcNow.AddSeconds(6) : null,
            cancellationToken: caller.Token), new LaunchSpatialAnalyzerRequest());

        await call.ResponseHeadersAsync.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(call.ResponseAsync.IsCompleted);
        clock.Advance(125);
        if (status != StatusCode.DeadlineExceeded)
        {
            finish.SetResult();
        }

        var failure = await Record.ExceptionAsync(() => call.ResponseAsync.WaitAsync(TimeSpan.FromSeconds(15)));
        if (status == StatusCode.OK)
        {
            Assert.Null(failure);
        }
        else
        {
            Assert.Equal(status, Assert.IsType<RpcException>(failure).StatusCode);
        }

        AssertLaunchTiming(timings, clock, statusName, elapsedMilliseconds: 140);
    }

    [Theory]
    [InlineData(StatusCode.OK, "OK")]
    [InlineData(StatusCode.FailedPrecondition, "FAILED_PRECONDITION")]
    public async Task TimingIncludesRequestSerializationAndTheWaitForTrailers(StatusCode status, string statusName)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var clock = new HandlerClock(server, millisecondsPerCall: 0);
        var releaseMessage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStatus = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageReceived = new TaskCompletionSource<LaunchSpatialAnalyzerResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new LaunchSpatialAnalyzerResponse { State = Running() };
        server.Reply = _ => FakeReply.StagedUnary(reply, status, releaseMessage.Task, releaseStatus.Task);

        var method = new Method<LaunchSpatialAnalyzerRequest, LaunchSpatialAnalyzerResponse>(
            MethodType.Unary, "briosa.SpatialAnalyzerLifecycle", "LaunchSpatialAnalyzer",
            Marshallers.Create<LaunchSpatialAnalyzerRequest>(request =>
            {
                var bytes = request.ToByteArray();
                clock.Advance(40);
                return bytes;
            }, LaunchSpatialAnalyzerRequest.Parser.ParseFrom),
            Marshallers.Create<LaunchSpatialAnalyzerResponse>(response => response.ToByteArray(), bytes =>
            {
                var response = LaunchSpatialAnalyzerResponse.Parser.ParseFrom(bytes);
                messageReceived.SetResult(response);
                return response;
            }));

        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        using var connection = new BriosaConnection(endpoint!);
        using var timings = new LifecycleRequestTimings(clock);
        using var call = connection.Invoker.AsyncUnaryCall(method, host: null, new CallOptions(),
            new LaunchSpatialAnalyzerRequest());

        var wait = TimeSpan.FromSeconds(15);
        await call.ResponseHeadersAsync.WaitAsync(wait);
        Assert.False(messageReceived.Task.IsCompleted);
        clock.Advance(15);
        releaseMessage.SetResult();

        Assert.Equal(reply, await messageReceived.Task.WaitAsync(wait));
        Assert.False(call.ResponseAsync.IsCompleted);
        clock.Advance(125);
        releaseStatus.SetResult();

        if (status == StatusCode.OK)
        {
            Assert.Equal(reply, await call.ResponseAsync.WaitAsync(wait));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<RpcException>(() => call.ResponseAsync.WaitAsync(wait));
            Assert.Equal(status, failure.StatusCode);
        }

        AssertLaunchTiming(timings, clock, statusName, elapsedMilliseconds: 180);
    }

    private static void AssertLaunchTiming(LifecycleRequestTimings timings, HandlerClock clock, string status,
        double elapsedMilliseconds)
    {
        var envelope = new BridgeEnvelope("lifecycle launch-spatial-analyzer", BridgeOutcome.Succeeded)
        {
            Data = BridgeEngine.CreateLifecycleData([Grant], "LaunchSpatialAnalyzer")
        };
        timings.WriteTo(envelope);
        Assert.Equal([Launch], clock.Methods);
        var entry = Assert.Single(envelope.Data["grpc_requests"]!.AsArray());
        AssertTiming(entry, Launch, status, elapsedMilliseconds);
    }

    private static void AssertTimings(JsonNode data, string[] methods, int offset = 0, string lastStatus = "OK")
    {
        var requests = data["grpc_requests"]!.AsArray();
        Assert.Equal(methods.Length, requests.Count);
        for (var index = 0; index < methods.Length; index++)
        {
            AssertTiming(requests[index], methods[index], index == methods.Length - 1 ? lastStatus : "OK",
                (index + offset + 1) * HandlerClock.MillisecondsPerCall);
        }
    }

    private static void AssertTiming(JsonNode? entry, string method, string status, double elapsedMilliseconds)
    {
        var expected = new JsonObject
        {
            ["method"] = method,
            ["status"] = status,
            ["elapsed_milliseconds"] = elapsedMilliseconds
        };
        Assert.True(JsonNode.DeepEquals(expected, entry), entry?.ToJsonString());
    }

    private sealed class HandlerClock : TimeProvider
    {
        public const double MillisecondsPerCall = 2.5;
        private readonly ConcurrentQueue<string> _methods = new();
        private long _timestamp;
        private int _calls;

        public HandlerClock(FakeBriosaServer server, double millisecondsPerCall = MillisecondsPerCall)
        {
            server.HandlerEntered = method =>
            {
                _methods.Enqueue(method);
                Advance(Interlocked.Increment(ref _calls) * millisecondsPerCall);
            };
        }

        public string[] Methods => _methods.ToArray();

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(double milliseconds) =>
            Interlocked.Add(ref _timestamp, TimeSpan.FromMilliseconds(milliseconds).Ticks);

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
    }
}
