using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// A call that was sent and then abandoned before its response was read to the end
/// makes the session invalid, on every path that abandons a stream: the call's own
/// outcome is reported as before, the result shows the session invalid with its
/// attachment ID and says why, the next tool call is refused with <c>session-invalid</c>
/// and sends nothing, and only the explicit reattachment continues, on a new connection.
/// </summary>
public sealed class McpAbandonedCallTests
{
    private const string Reason = "briosa-cli mcp: session invalid: a call was abandoned after it was sent";

    public static TheoryData<string> ReportedPaths() => new() { "receive-limit", "unreadable-response", "server-reset" };

    [Theory]
    [MemberData(nameof(ReportedPaths))]
    public async Task AnAbandonedQueryMakesTheSessionInvalidAndItsResultSaysSo(string path)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var count = 0;
        server.Reply = _ => Interlocked.Increment(ref count) == 1
            ? path switch
            {
                // Larger than the 4 MiB receive limit: the client stops reading after the prefix.
                "receive-limit" => FakeReply.Ok(new GetIthPointFromGroupResult
                {
                    PointNameOnly = new string('x', 4 * 1024 * 1024 + 16)
                }),
                // Bytes that do not parse as the result: complete_point_name holds a
                // length-delimited field that runs past its end.
                "unreadable-response" => FakeReply.Ok(new BytesValue { Value = ByteString.CopyFrom(0x0A, 0x7F) }),
                _ => FakeReply.Drop()
            }
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(140, "briosa_status", "{}")).AttachmentId!;

        var abandoned = await run.ToolAsync(141, "briosa_query", McpQueryOutcomeTests.Arguments);

        // The call's own outcome, exactly as before.
        McpQueryOutcomeTests.AssertResult(abandoned, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.True(abandoned.Execution["request_sent"]!.GetValue<bool>());
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        // The session, and why.
        Assert.Equal("invalid", abandoned.SessionState);
        Assert.Equal(attachment, abandoned.AttachmentId);
        Assert.Contains(McpWire.SessionInvalidated, abandoned.Warnings);
        Assert.Equal(McpQueryOutcomeTests.QueryNotices["completion_evidence_unavailable"] + " " +
            McpWire.AbandonedNotice(attachment) + " " + McpWire.DataStatement, abandoned.Notice);
        Assert.Contains(Reason, run.StandardError, StringComparison.Ordinal);
        await AssertRefusedThenReattachedAsync(run, server, attachment);
    }

    [Fact]
    public async Task ADiscoveryDeadlineThatAbandonsTheListingMakesTheSessionInvalid()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var listings = 0;
        // The second listing never answers, so its 15-second deadline abandons it.
        server.CapabilitiesReply = () => Interlocked.Increment(ref listings) == 2
            ? FakeReply.Hang()
            : FakeReply.Ok(ServerProjection.AllCapabilities);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(142, "briosa_status", "{}")).AttachmentId!;

        var abandoned = await run.ToolAsync(143, "briosa_list_categories", "{}");

        Assert.True(abandoned.IsError);
        Assert.Equal("server_unreachable", abandoned.Outcome);
        Assert.Equal("transport-deadline-exceeded", abandoned.DiagnosticCode);
        Assert.Equal("invalid", abandoned.SessionState);
        Assert.Equal(attachment, abandoned.AttachmentId);
        Assert.Contains(McpWire.SessionInvalidated, abandoned.Warnings);
        // The request was sent and abandoned: not "nothing was sent".
        Assert.Equal(McpWire.DiscoveryAbandonedNotice("ListCapabilities") + " " + McpWire.AbandonedNotice(attachment) + " " +
            McpWire.DataStatement, abandoned.Notice);
        Assert.Empty(server.MpCalls);
        await AssertRefusedThenReattachedAsync(run, server, attachment);
    }

    [Fact]
    public async Task ACancelledDiscoveryCallMakesTheSessionInvalid()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var listings = 0;
        using var arrived = new SemaphoreSlim(0);
        server.CapabilitiesReply = () =>
        {
            if (Interlocked.Increment(ref listings) != 2)
            {
                return FakeReply.Ok(ServerProjection.AllCapabilities);
            }

            arrived.Release();
            return FakeReply.Hang();
        };
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(144, "briosa_status", "{}")).AttachmentId!;

        await run.SendAsync("""{"jsonrpc":"2.0","id":145,"method":"tools/call","params":{"name":"briosa_search_operations","arguments":{}}}""");
        Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(30)));
        await run.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":145,"reason":"test"}}""");
        await run.UntilStandardErrorContainsAsync(Reason);

        Assert.Empty(server.MpCalls);
        await AssertRefusedThenReattachedAsync(run, server, attachment);
        Assert.DoesNotContain(run.Messages, message => message["id"]?.ToJsonString() == "145");
    }

    [Fact]
    public async Task AnMpResponseThatStartsAndThenStallsIsAbandonedByItsCancellation()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        server.Reply = _ => Interlocked.Increment(ref count) == 1
            ? FakeReply.Stall(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2), 3, sent)
            : FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(146, "briosa_status", "{}")).AttachmentId!;

        await run.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":147,\"method\":\"tools/call\",\"params\":{\"name\":\"briosa_query\",\"arguments\":" +
            McpQueryOutcomeTests.Arguments + "}}");
        // The response has started: its headers and three bytes of its message are sent.
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        await run.SendAsync("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":147,"reason":"test"}}""");
        await run.UntilStandardErrorContainsAsync(Reason);

        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        Assert.Contains("briosa-cli mcp: briosa_query: completion_evidence_unavailable (client-cancelled)", run.StandardError,
            StringComparison.Ordinal);
        await AssertRefusedThenReattachedAsync(run, server, attachment);
    }

    [Fact]
    public async Task ADiscoveryResponseThatStartsAndThenStallsIsAbandonedByItsDeadline()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var listings = 0;
        server.CapabilitiesReply = () => Interlocked.Increment(ref listings) == 2
            ? FakeReply.Stall(ServerProjection.AllCapabilities, 3)
            : FakeReply.Ok(ServerProjection.AllCapabilities);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var attachment = (await run.ToolAsync(148, "briosa_status", "{}")).AttachmentId!;

        var abandoned = await run.ToolAsync(149, "briosa_list_categories", "{}");

        Assert.Equal("transport-deadline-exceeded", abandoned.DiagnosticCode);
        Assert.Equal("invalid", abandoned.SessionState);
        Assert.Equal(McpWire.DiscoveryAbandonedNotice("ListCapabilities") + " " + McpWire.AbandonedNotice(attachment) + " " +
            McpWire.DataStatement, abandoned.Notice);
        Assert.Empty(server.MpCalls);
        await AssertRefusedThenReattachedAsync(run, server, attachment);
    }

    // The next tool call is refused without anything being sent, and the explicit
    // reattachment opens a new connection.
    private static async Task AssertRefusedThenReattachedAsync(McpRun run, FakeBriosaServer server, string attachment)
    {
        var callsBefore = server.Calls.Count;
        var refused = await run.ToolAsync(150, "briosa_query", McpQueryOutcomeTests.Arguments);
        Assert.Equal("rejected_locally", refused.Outcome);
        Assert.Equal("session-invalid", refused.DiagnosticCode);
        Assert.False(refused.Execution["request_sent"]!.GetValue<bool>());
        Assert.Equal("invalid", refused.SessionState);
        Assert.Equal(attachment, refused.AttachmentId);
        Assert.Equal(McpWire.AbandonedInvalidNotice(attachment) + " " + McpWire.DataStatement, refused.Notice);
        Assert.Equal(callsBefore, server.Calls.Count);

        var reattached = await run.ToolAsync(151, "briosa_status", "{\"reattach_attachment_id\":\"" + attachment + "\"}");
        var after = await run.ToolAsync(152, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("succeeded", reattached.Outcome);
        Assert.Equal("attached", reattached.SessionState);
        Assert.Equal(attachment, reattached.Session["reattached_from"]!.GetValue<string>());
        Assert.NotEqual(attachment, reattached.AttachmentId);
        Assert.Equal("attached", after.SessionState);
        Assert.Equal(2, server.Connections);
    }
}
