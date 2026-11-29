using System.Collections.Concurrent;
using System.Reflection;
using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Regression tests for the third review of the MCP server: every notice and line on
/// standard error says only what the call's own evidence shows. An abandoned first
/// listing was begun; a validation's field is named only when the result returns it; a
/// session fault after a known outcome does not call that outcome unrecorded; and a
/// connection that ends cleanly after the first full response is reported as ended.
/// </summary>
public sealed class McpThirdReviewTests
{
    [Fact]
    public async Task AnAbandonedFirstListingSaysItWasBegunAndLeavesTheSessionUnattached()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The listing starts, sends three bytes, and stalls until its 15-second deadline.
        server.CapabilitiesReply = () => FakeReply.Stall(ServerProjection.AllCapabilities, 3, flushed);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var result = await run.ToolAsync(180, "briosa_query", McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}""");

        Assert.Equal(0, await run.CloseAsync());
        Assert.True(flushed.Task.IsCompleted);
        Assert.Equal(["/briosa.DiscoveryService/GetServerInfo", "/briosa.DiscoveryService/ListCapabilities"],
            server.Calls.Select(call => call.Path).ToArray());
        Assert.Equal("server_unreachable", result.Outcome);
        Assert.Equal("/briosa.DiscoveryService/ListCapabilities", result.Structured["transport"]!["method"]!.GetValue<string>());
        // No server was verified in full, so the session stays unattached, and nothing says it became invalid.
        Assert.Equal("unattached", result.SessionState);
        Assert.Null(result.AttachmentId);
        Assert.DoesNotContain(McpWire.SessionInvalidated, result.Warnings);
        Assert.Equal(McpWire.DiscoveryAbandonedNotice("ListCapabilities") + " " + McpWire.DataStatement, result.Notice);
        Assert.Equal(["briosa_query: server_unreachable (transport-deadline-exceeded)"], McpWire.ErrorLines(run.StandardError));
    }

    public static TheoryData<string?, bool, string, string> Validations() => new()
    {
        // the field path the server sent (null: no validation detail), keep_result_local, notice, guidance
        { "group_name.object_name", false, McpWire.ValidationNamesField, McpWire.NamedFieldGuidance },
        { "group_name.object_name", true, McpWire.ValidationNamesField, McpWire.NamedFieldGuidance },
        { "group_name.objectName", false, McpWire.ValidationNamesField, McpWire.NamedFieldGuidance },
        { "group_name.objectName", true, McpWire.ValidationFieldWithheld, McpWire.WithheldFieldGuidance },
        { "", false, McpWire.ValidationNamesNoField, McpWire.UnnamedFieldGuidance },
        { "", true, McpWire.ValidationFieldWithheld, McpWire.WithheldFieldGuidance },
        { null, false, McpWire.ValidationWithoutDetail,
            "The server rejected the request before running it. Correct the request and send it again." },
        { null, true, McpWire.ValidationWithoutDetail,
            "The server rejected the request before running it. Correct the request and send it again." }
    };

    [Theory]
    [MemberData(nameof(Validations))]
    public async Task AValidationNoticeNamesTheFieldOnlyWhenTheResultReturnsIt(string? path, bool keepLocal, string notice,
        string guidance)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        var error = CallOutcomeTests.Error(OperationFailureKind.Validation, "request-validation-failed",
            ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
        if (path is not null)
        {
            error.RequestValidation = new RequestValidationDetails { FieldPath = path, Constraint = RequestFieldConstraint.NotBlank };
        }

        server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument, error);
        await using var run = McpRun.Start(server.Endpoint, environment.Environment);
        await run.InitializeAsync();

        var result = await run.ToolAsync(181, "briosa_query", keepLocal
            ? McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}"""
            : McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        McpQueryOutcomeTests.AssertResult(result, "invalid_request", isError: true, doNotRetry: false);
        var detail = result.Structured["failure"]!["request_validation"];
        Assert.Equal(path is null, detail is null);
        if (detail is not null)
        {
            Assert.Equal("REQUEST_FIELD_CONSTRAINT_NOT_BLANK", detail["constraint"]!.GetValue<string>());
            Assert.Equal(notice == McpWire.ValidationFieldWithheld ? null : path, detail["field_path"]?.GetValue<string>());
        }

        Assert.Equal(notice + " " + McpWire.DataStatement, result.Notice);
        Assert.Equal([guidance], result.Structured["guidance"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());
    }

    [Fact]
    public async Task ARejectedRestrictionHeaderIsCalledADefectInBriosa()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument, CallOutcomeTests.Error(OperationFailureKind.Validation,
            "caller-restriction-invalid", ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay));
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();

        var result = await run.ToolAsync(182, "briosa_query", McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        McpQueryOutcomeTests.AssertResult(result, "invalid_request", isError: true, doNotRetry: false);
        Assert.Equal(McpWire.ValidationRestrictionHeader + " " + McpWire.DataStatement, result.Notice);
    }

    public static TheoryData<bool, bool> BookkeepingFaults() => new()
    {
        // whether the session was attached before the query, and whether its bookkeeping failed after it
        { false, false },
        { false, true },
        { true, false },
        { true, true }
    };

    [Theory]
    [MemberData(nameof(BookkeepingFaults))]
    public async Task ASessionFaultAfterAKnownOutcomeSaysWhatFailed(bool attachedBefore, bool fault)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var settlements = 0;
        await using var run = McpRun.Start(server.Endpoint, hooks: new McpTestHooks(Fault: at =>
        {
            // The query's settlement is the first, or the second after a status read.
            if (at == "after-command" && Interlocked.Increment(ref settlements) == (attachedBefore ? 2 : 1) && fault)
            {
                throw new InvalidOperationException("A fault injected by the test.");
            }
        }));
        await run.InitializeAsync();
        if (attachedBefore)
        {
            Assert.Equal("attached", (await run.ToolAsync(183, "briosa_status", "{}")).SessionState);
        }

        var query = await run.ToolAsync(184, "briosa_query", McpQueryOutcomeTests.Arguments);
        var next = await run.ToolAsync(185, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        // The query's own outcome is known and reported, whatever the bookkeeping did.
        McpQueryOutcomeTests.AssertResult(query, "succeeded", isError: false, doNotRetry: false);
        Assert.Equal(McpQueryOutcomeTests.QueryNotices["succeeded"] + " " + McpWire.DataStatement, query.Notice);
        Assert.Equal(fault ? "invalid" : "attached", query.SessionState);
        string[] expected = (attachedBefore, fault) switch
        {
            (false, false) => [McpWire.AttachedLine],
            // Committed as invalid at once, never attached.
            (false, true) => [McpWire.BookkeepingFailedLine, "briosa_status: rejected_locally (session-invalid)"],
            (true, false) => [McpWire.AttachedLine],
            (true, true) => [McpWire.AttachedLine, McpWire.BookkeepingFailedLine, "briosa_status: rejected_locally (session-invalid)"]
        };
        Assert.Equal(expected, McpWire.ErrorLines(run.StandardError));
        if (!fault)
        {
            Assert.Equal("succeeded", next.Outcome);
            return;
        }

        Assert.Equal("session-invalid", next.DiagnosticCode);
        Assert.Equal(McpWire.InvalidNotice(McpWire.InvalidBecauseBookkeepingFailed, query.AttachmentId!) + " " +
            McpWire.DataStatement, next.Notice);
        Assert.Equal([McpWire.BookkeepingFailedGuidance],
            next.Structured["guidance"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());
    }

    [Fact]
    public async Task ACommandThatFailsInsideBriosaIsReportedAsSuch()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        var returning = 0;
        await using var run = McpRun.Start(server.Endpoint, hooks: new McpTestHooks(Fault: at =>
        {
            // The second call on the attached session fails after its command returned.
            if (at == "session-returning" && Interlocked.Increment(ref returning) == 1)
            {
                throw new InvalidOperationException("A fault injected by the test.");
            }
        }));
        await run.InitializeAsync();

        var first = await run.ToolAsync(186, "briosa_status", "{}");
        var failed = await run.ToolAsync(187, "briosa_query", McpQueryOutcomeTests.Arguments);
        var next = await run.ToolAsync(188, "briosa_status", "{}");

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("attached", first.SessionState);
        McpQueryOutcomeTests.AssertResult(failed, "completion_evidence_unavailable", isError: false, doNotRetry: true);
        Assert.Equal("client-fault-after-send", failed.DiagnosticCode);
        Assert.Equal("invalid", failed.SessionState);
        Assert.Equal(McpWire.InvalidNotice(McpWire.InvalidBecauseCommandFailed, first.AttachmentId!) + " " +
            McpWire.DataStatement, next.Notice);
        Assert.Equal([McpWire.CommandFailedGuidance],
            next.Structured["guidance"]!.AsArray().Select(item => item!.GetValue<string>()).ToArray());
        Assert.Equal([McpWire.AttachedLine, McpWire.CommandFailedLine,
            "briosa_query: completion_evidence_unavailable (client-fault-after-send)",
            "briosa_status: rejected_locally (session-invalid)"], McpWire.ErrorLines(run.StandardError));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The fake is stopped inside the first call, or in finally when that call fails first.")]
    public async Task AConnectionThatEndsCleanlyAfterTheFirstFullResponseIsReportedAsEnded()
    {
        var server = await FakeBriosaServer.StartAsync();
        var stopped = false;
        var lines = new ConcurrentQueue<string>();
        try
        {
            Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
            using var session = new AttachmentSession(endpoint!, TestEnvironment.Shared.Environment,
                ConnectionOptions.Attachment, lines.Enqueue);
            var first = await session.RunAsync(McpTool.Status, async (engine, token) =>
            {
                var envelope = await engine.StatusAsync(token);
                var connection = Connection(engine);
                Assert.True(connection.Verified);
                // Every response was read in full; then the server goes away cleanly.
                await server.DisposeAsync();
                stopped = true;
                Assert.True(SpinWait.SpinUntil(() => connection.ConnectionLost, TimeSpan.FromSeconds(10)));
                Assert.False(connection.CallAbandoned);
                return envelope;
            }, null, CancellationToken.None);

            Assert.Equal(BridgeOutcome.Succeeded, first.Envelope.Outcome);
            Assert.Equal(AttachmentState.Invalid, first.Session.State);
            Assert.Equal(InvalidReason.ConnectionEnded, first.Session.Reason);
            Assert.False(first.AbandonedNow);
            Assert.Matches(McpWire.AttachmentIdPattern, first.Session.AttachmentId!);
            Assert.Equal([McpWire.EndedLine], lines.ToArray());

            var next = await session.RunAsync(McpTool.Status,
                (_, _) => throw new InvalidOperationException("Nothing may be sent on an invalid session."), null,
                CancellationToken.None);
            Assert.Equal(first.Session.AttachmentId, next.Session.AttachmentId);
            Assert.Equal(InvalidReason.ConnectionEnded, next.Session.Reason);
            Assert.Equal("session-invalid", next.Envelope.Failure!["diagnostic_code"]!.GetValue<string>());
            Assert.StartsWith("This session's verified connection to the Briosa server ended", next.Envelope.Guidance.Single(),
                StringComparison.Ordinal);
        }
        finally
        {
            if (!stopped)
            {
                await server.DisposeAsync();
            }
        }
    }

    // The connection the engine was given for an attachment.
    internal static BriosaConnection Connection(BridgeEngine engine) =>
        (BriosaConnection)typeof(BridgeEngine).GetField("_attachment", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(engine)!;
}
