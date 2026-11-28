using Briosa.Cli.Mcp;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// A host's cancellation stops waiting for the server, never resends anything, and is
/// answered with nothing, as MCP asks. Concurrent tool calls run one at a time on the
/// session's one connection, each with exactly one MP request.
/// </summary>
public sealed class McpCancellationAndConcurrencyTests
{
    private static string QueryRequest(int id) =>
        "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"briosa_query\",\"arguments\":" +
        McpQueryOutcomeTests.Arguments + "}}";

    private static string Cancel(int id) =>
        "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + ",\"reason\":\"test\"}}";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACancelledQueryIsNotAnsweredNotResentAndMakesTheSessionInvalid(bool attachedFirst)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        // The first MP call hangs; the reply is chosen by count, not by swapping it later.
        server.Reply = HangFirst();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = attachedFirst ? (await run.ToolAsync(29, "briosa_status", "{}")).AttachmentId : null;

        await run.SendAsync(QueryRequest(30));
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(30)));
        await run.SendAsync(Cancel(30));
        await run.UntilStandardErrorContainsAsync("session invalid: a call was abandoned after it was sent");
        var refused = await run.ToolAsync(31, "briosa_status", "{}");
        var callsBefore = server.Calls.Count;
        var reattached = await run.ToolAsync(32, "briosa_status",
            "{\"reattach_attachment_id\":\"" + refused.AttachmentId + "\"}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.DoesNotContain(run.Messages, message => message["id"]?.ToJsonString() == "30");
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.Contains("briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)",
            run.StandardError, StringComparison.Ordinal);
        // The next call is refused without sending anything.
        Assert.Equal("rejected_locally", refused.Outcome);
        Assert.Equal("session-invalid", refused.DiagnosticCode);
        Assert.Equal("invalid", refused.SessionState);
        Assert.Equal(McpWire.AbandonedInvalidNotice(refused.AttachmentId!) + " " + McpWire.DataStatement, refused.Notice);
        if (attachment is not null)
        {
            Assert.Equal(attachment, refused.AttachmentId);
        }

        // Only the explicit reattachment continues, on a new connection.
        Assert.Equal("succeeded", reattached.Outcome);
        Assert.Equal("attached", reattached.SessionState);
        Assert.Equal(refused.AttachmentId, reattached.Session["reattached_from"]!.GetValue<string>());
        Assert.Equal(callsBefore + 2, server.Calls.Count);
        Assert.Equal(2, server.Connections);
    }

    [Fact]
    public async Task ACallCancelledWhileItWaitsForItsTurnIsNeverSentAndLeavesTheSessionAttached()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        // The call in flight answers after a pause long enough for the queued one to be
        // cancelled; it completes, so nothing is abandoned.
        server.Reply = _ => FakeReply.Delayed(TimeSpan.FromSeconds(5),
            FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2)));
        using var waiting = new SemaphoreSlim(0);
        await using var run = McpRun.Start(server.Endpoint, hooks: new McpTestHooks(WaitingForTurn: () => waiting.Release()));
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(31, "briosa_status", "{}")).AttachmentId;

        var first = run.Expect("32");
        await run.SendAsync(QueryRequest(32));
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(30)));
        await run.SendAsync(QueryRequest(33));
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(30)));
        await run.SendAsync(Cancel(33));
        await run.UntilStandardErrorContainsAsync("briosa_query: rejected_locally (client-cancelled-before-send)");
        var completed = new McpToolResult((await first.WaitAsync(TimeSpan.FromSeconds(30)))["result"]!.AsObject());
        var status = await run.ToolAsync(34, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("succeeded", completed.Outcome);
        Assert.Equal("succeeded", status.Outcome);
        Assert.Equal("attached", status.SessionState);
        Assert.Equal(attachment, status.AttachmentId);
        Assert.DoesNotContain(run.Messages, message => message["id"]?.ToJsonString() == "33");
        Assert.Single(server.MpCalls);
        Assert.Equal(1, server.Connections);
        Assert.DoesNotContain("session invalid", run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClosingStandardInputDuringAQueryEndsTheServerWithoutASecondRequest()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Hang();
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        await run.SendAsync(QueryRequest(35));
        Assert.True(await server.MpCallArrivals.WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(0, await run.CloseAsync(TimeSpan.FromSeconds(15)));
        Assert.DoesNotContain(run.Messages, message => message["id"]?.ToJsonString() == "35");
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.Contains("briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)",
            run.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConcurrentCallsRunOneAtATimeEachWithOneRequest()
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Delayed(TimeSpan.FromMilliseconds(150),
            FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2)));
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        // Every second query spills, so concurrent calls also write spill files.
        var ids = Enumerable.Range(40, 6).ToArray();
        var responses = ids.Select(id => run.Expect(id.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        foreach (var id in ids)
        {
            await run.SendAsync(id % 2 == 0
                ? QueryRequest(id)
                : "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"briosa_query\",\"arguments\":" +
                  McpQueryOutcomeTests.Arguments[..^1] + ",\"keep_result_local\":true}}}");
        }

        var status = run.ToolAsync(50, "briosa_status", "{}");
        var results = (await Task.WhenAll(responses).WaitAsync(TimeSpan.FromSeconds(60)))
            .Select(response => new McpToolResult(response["result"]!.AsObject())).ToArray();

        Assert.Equal("succeeded", (await status.WaitAsync(TimeSpan.FromSeconds(60))).Outcome);
        Assert.Equal(0, await run.CloseAsync());
        Assert.All(results, result => Assert.Equal("succeeded", result.Outcome));
        Assert.Equal(1, server.MaximumConcurrentMpCalls);
        Assert.Equal(6, server.MpCalls.Count);
        Assert.All(server.MpCalls, call => Assert.Equal([Wire.ReadOnlyRestriction], call.RestrictionValues));
        CallOutcomeTests.AssertOnlyKnownRpcs(server);
        Assert.Equal(1, server.Connections);
        var files = results.Where(result => result.Data["result_delivery"]!.GetValue<string>() == "file")
            .Select(result => result.Data["result_file"]!["path"]!.GetValue<string>()).ToArray();
        Assert.Equal(3, files.Length);
        Assert.Equal(3, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(3, environment.SpilledFiles().Length);
        Assert.All(results.Where(result => result.Data["result_file"] is not null),
            result => Assert.Equal("matched", result.Data["result_file"]!["verification"]!.GetValue<string>()));
    }

    // The first MP call hangs and every later one succeeds.
    private static Func<ReceivedCall, FakeReply> HangFirst()
    {
        var count = 0;
        return _ => Interlocked.Increment(ref count) == 1
            ? FakeReply.Hang()
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
    }

    [Fact]
    public async Task ADroppedCallIsNotRetriedByTheSession()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Status(StatusCode.Unavailable);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var first = await run.ToolAsync(51, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("completion_evidence_unavailable", first.Outcome);
        Assert.True(first.DoNotRetry);
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
    }
}
