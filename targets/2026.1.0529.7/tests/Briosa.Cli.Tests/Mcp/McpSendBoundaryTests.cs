using System.IO.Pipelines;
using System.Text;
using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Once a call's MP request may have been sent, nothing reports it as unsent: a failure
/// in anything after the send, the engine's own work, the session's bookkeeping, or
/// building the tool result, can at most make the outcome unknown. Work that can fail
/// and does not depend on the outcome is done before anything is sent. A host that
/// stops reading standard output cannot keep the server from ending.
/// </summary>
public sealed class McpSendBoundaryTests
{
    private const string FallbackNotice =
        "DO NOT RETRY. Briosa could not report this call's result in full. If the call sent an operation, it may have " +
        "run; check SpatialAnalyzer's state before you decide on a new call.";

    public static TheoryData<string> FaultPoints() =>
        new() { "engine-after-send", "after-command", "session-returning", "build-result" };

    [Theory]
    [MemberData(nameof(FaultPoints))]
    public async Task AFaultAfterTheRequestWasSentNeverReportsItAsUnsent(string point)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var armed = false;
        void Fault(string at)
        {
            if (armed && at == point)
            {
                throw new InvalidOperationException("A fault injected by the test.");
            }
        }

        var environment = TestEnvironment.Shared.Environment with { AfterSend = () => Fault("engine-after-send") };
        await using var run = McpRun.Start(server.Endpoint, environment, hooks: new McpTestHooks(Fault: Fault));
        await run.InitializeAsync();
        var attached = await run.ToolAsync(110, "briosa_status", "{}");
        Assert.Equal("attached", attached.SessionState);
        armed = true;

        var result = await run.ToolAsync(111, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.True(result.Execution["request_sent"]!.GetValue<bool>());
        McpQueryOutcomeTests.AssertShape(result);
        switch (point)
        {
            case "engine-after-send":
                // The engine itself reports it, with what it knew about the call.
                McpQueryOutcomeTests.AssertResult(result, "completion_evidence_unavailable", isError: false, doNotRetry: true);
                Assert.Equal("client-fault-after-send", result.DiagnosticCode);
                Assert.Equal(CallOutcomeTests.Method, result.Structured["transport"]!["method"]!.GetValue<string>());
                Assert.Equal(CallOutcomeTests.Operation, result.Data["operation"]!["operation_id"]!.GetValue<string>());
                Assert.Equal("attached", result.SessionState);
                break;
            case "session-returning":
                // A fault that escapes the session reaches the dispatcher's last resort,
                // which knows from the send signal that the request may have gone.
                McpQueryOutcomeTests.AssertResult(result, "completion_evidence_unavailable", isError: false, doNotRetry: true);
                Assert.Equal("client-fault-after-send", result.DiagnosticCode);
                Assert.Null(result.Structured["transport"]);
                Assert.Null(result.Structured["data"]);
                // A command that throws leaves its connection unused from then on.
                Assert.Equal("invalid", result.SessionState);
                break;
            case "after-command":
                // The command's envelope stands; the session turns as cautious as it can.
                McpQueryOutcomeTests.AssertResult(result, "succeeded", isError: false, doNotRetry: false);
                Assert.Equal("invalid", result.SessionState);
                Assert.Equal(attached.AttachmentId, result.AttachmentId);
                break;
            default:
                McpQueryOutcomeTests.AssertResult(result, "output_write_failed", isError: false, doNotRetry: true);
                Assert.Equal("result-report-failed", result.DiagnosticCode);
                Assert.Equal(FallbackNotice + " " + McpWire.DataStatement, result.Notice);
                Assert.Equal("attached", result.SessionState);
                Assert.Null(result.Structured["data"]);
                Assert.Contains("briosa-cli mcp: briosa_query: result-report-failed", run.StandardError,
                    StringComparison.Ordinal);
                break;
        }
    }

    // briosa_query's fallback is checked under AFaultAfterTheRequestWasSentNeverReportsItAsUnsent.
    [Theory]
    [InlineData("briosa_status", "{}", "status")]
    [InlineData("briosa_list_categories", "{}", "ops categories")]
    [InlineData("briosa_search_operations", "{}", "ops search")]
    [InlineData("briosa_describe_operation", """{"operation_id":"file_operations.get_working_directory"}""", "ops describe")]
    public async Task TheFallbackResultHasTheDocumentedShapeForEachDiscoveryTool(string tool, string arguments, string command)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        await using var run = McpRun.Start(server.Endpoint, hooks: new McpTestHooks(Fault: at =>
        {
            if (at != "attach-returning")
            {
                throw new InvalidOperationException(at);
            }
        }));
        await run.InitializeAsync();

        var result = await run.ToolAsync(112, tool, arguments);

        Assert.Equal(0, await run.CloseAsync());
        McpQueryOutcomeTests.AssertShape(result);
        Assert.Equal(command, result.Structured["command"]!.GetValue<string>());
        Assert.Equal("output_write_failed", result.Outcome);
        Assert.Equal("result-report-failed", result.DiagnosticCode);
        Assert.Null(result.Structured["execution"]);
        Assert.True(result.DoNotRetry);
        Assert.Null(result.Mcp["argument_error"]);
        // The fault in the session's bookkeeping came after the server was verified: the
        // first attachment is kept, invalid.
        Assert.Equal("invalid", result.SessionState);
        Assert.Matches(McpWire.AttachmentIdPattern, result.AttachmentId!);
    }

    [Fact]
    public async Task AnAttachmentIdThatCannotBeMadeStopsTheCallBeforeAnythingIsSent()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(server.Endpoint,
            attachmentIds: () => throw new InvalidOperationException("No random source."));
        await run.InitializeAsync();

        var result = await run.ToolAsync(113, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        McpQueryOutcomeTests.AssertResult(result, "internal_error", isError: true, doNotRetry: false);
        Assert.Equal("client-internal-error", result.DiagnosticCode);
        Assert.False(result.Execution["request_sent"]!.GetValue<bool>());
        Assert.Equal("unattached", result.SessionState);
        Assert.Empty(server.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EndOfInputEndsTheServerWhileNobodyReadsStandardOutput(bool queryInFlight)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = queryInFlight
            ? _ => FakeReply.Hang()
            : _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var host = BlockedHost.Start(server.Endpoint);
        await host.SendAsync(Initialize);
        await host.Output.FirstWrite.WaitAsync(TimeSpan.FromSeconds(30));
        await host.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await host.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"briosa_query","arguments":""" +
            McpQueryOutcomeTests.Arguments + "}}");
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(30)));
        if (!queryInFlight)
        {
            // The result is being written, and nobody reads it.
            await host.Output.Blocked.WaitAsync(TimeSpan.FromSeconds(30));
        }

        await host.EndInputAsync();

        Assert.Equal(0, await host.Run.WaitAsync(TimeSpan.FromSeconds(15)));
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        if (queryInFlight)
        {
            // A call that was sent is reported as sent, with its outcome unknown, even
            // when its result cannot be delivered.
            await UntilAsync(() => host.StandardError.Contains(
                "briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains("briosa-cli mcp: abandoned writing to standard output", host.StandardError,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task BeingToldToStopEndsTheServerWhileNobodyReadsStandardOutput()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var host = BlockedHost.Start(server.Endpoint);
        await host.SendAsync(Initialize);
        await host.Output.FirstWrite.WaitAsync(TimeSpan.FromSeconds(30));
        await host.SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await host.SendAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"briosa_status","arguments":{}}}""");
        await host.Output.Blocked.WaitAsync(TimeSpan.FromSeconds(30));

        await host.StopAsync();

        Assert.Equal(0, await host.Run.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [Fact]
    public void StandardOutputIsAbandonedOneSecondAfterInputEnds() =>
        Assert.Equal(TimeSpan.FromSeconds(McpWire.OutputGraceSeconds), McpServerSettings.OutputGrace);

    [Fact]
    public async Task AnAbandonedWriteEndsAfterTheGraceAndNotBefore()
    {
        await using var blocked = new BlockingOutput();
        List<string> diagnostics = [];
        await using var guard = new JsonRpcOutputStream(blocked, diagnostics.Add);
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":{}}""" + "\n"));
        await guard.FlushAsync();
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"result":{}}""" + "\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        guard.AbandonAfter(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAsync<IOException>(() => guard.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.InRange(clock.Elapsed, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(30));
        Assert.Equal(["abandoned writing to standard output: nobody read it after input ended"], diagnostics);
    }

    private const string Initialize =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"briosa-cli-tests","version":"1.0.0"}}}""";

    private static async Task UntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not hold in time.");
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>The server with standard output that takes one write and then blocks every write after it.</summary>
    private sealed class BlockedHost : IAsyncDisposable
    {
        private readonly Pipe _input = new();
        private readonly LockedWriter _error = new();
        private readonly CancellationTokenSource _stop = new();

        private BlockedHost()
        {
        }

        public BlockingOutput Output { get; } = new();

        public Task<int> Run { get; private set; } = Task.FromResult(0);

        public string StandardError => _error.ToString();

        public static BlockedHost Start(string endpoint)
        {
            Assert.True(LoopbackEndpoint.TryParse(endpoint, out var parsed));
            var host = new BlockedHost();
            var settings = new McpServerSettings(parsed!, TestEnvironment.Shared.Environment, McpWire.DefaultInlineCap,
                ConnectionOptions.Attachment);
            var input = host._input.Reader.AsStream();
            host.Run = Task.Run(() => McpServerHost.RunAsync(input, host.Output, host._error, settings, host._stop.Token));
            return host;
        }

        public async Task SendAsync(string json)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _input.Writer.WriteAsync(Encoding.UTF8.GetBytes(json + "\n"), limit.Token);
        }

        public async Task EndInputAsync() => await _input.Writer.CompleteAsync();

        public async Task StopAsync() => await _stop.CancelAsync();

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _input.Writer.CompleteAsync();
            try
            {
                await Run.WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
            }

            _stop.Dispose();
            await _error.DisposeAsync();
            await Output.DisposeAsync();
        }
    }

    /// <summary>
    /// Standard output whose reader stops reading after the first write: every later
    /// write never completes and ignores cancellation, as a full pipe may.
    /// </summary>
    private sealed class BlockingOutput : Stream
    {
        private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _writes;

        public Task FirstWrite => _first.Task;

        public Task Blocked => _blocked.Task;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _writes) == 1)
            {
                _first.TrySetResult();
                return ValueTask.CompletedTask;
            }

            _blocked.TrySetResult();
            return new ValueTask(_never.Task);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
