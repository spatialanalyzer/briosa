using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Briosa.Cli.Tests.Mcp;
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

    private static void AssertTimings(JsonNode data, string[] methods, int offset = 0, string lastStatus = "OK")
    {
        var requests = data["grpc_requests"]!.AsArray();
        Assert.Equal(methods.Length, requests.Count);
        for (var index = 0; index < methods.Length; index++)
        {
            var expected = new JsonObject
            {
                ["method"] = methods[index],
                ["status"] = index == methods.Length - 1 ? lastStatus : "OK",
                ["elapsed_milliseconds"] = (index + offset + 1) * HandlerClock.MillisecondsPerCall
            };
            Assert.True(JsonNode.DeepEquals(expected, requests[index]), requests[index]?.ToJsonString());
        }
    }

    private sealed class HandlerClock : TimeProvider
    {
        public const double MillisecondsPerCall = 2.5;
        private readonly ConcurrentQueue<string> _methods = new();
        private long _timestamp;
        private int _calls;

        public HandlerClock(FakeBriosaServer server)
        {
            server.HandlerEntered = method =>
            {
                _methods.Enqueue(method);
                var elapsed = TimeSpan.FromMilliseconds(Interlocked.Increment(ref _calls) * MillisecondsPerCall);
                Interlocked.Add(ref _timestamp, elapsed.Ticks);
            };
        }

        public string[] Methods => _methods.ToArray();

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);
    }
}
