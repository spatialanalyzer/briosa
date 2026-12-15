using System.Collections.Concurrent;
using System.Text;
using Briosa.Cli.CommandLine;
using Briosa.Cli.Engine;
using Briosa.Cli.Mcp;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// Every notice and every standard error line the MCP server can emit, the evidence that
/// selects each, and one case that produces exactly that evidence and checks the exact
/// text. A case runs end to end through the MCP server and the fake Briosa server where
/// the fake can produce its evidence; through the session itself where only a
/// cancellation can (a host's cancellation suppresses the response on the wire); and from
/// constructed evidence only where no test can make the evidence happen on demand (a race,
/// or a state the engine never reaches), which <see cref="Row.Produced"/> says.
/// <para>
/// Where a text states a fact ("nothing was sent", "names the first invalid field", "could
/// not be reached", "nothing ran", ...), <see cref="Clauses"/> names a neighbouring case in
/// which that fact is false, and checks that a different text is chosen there. The
/// neighbour's own text is checked against its own evidence by its own row.
/// </para>
/// </summary>
public sealed class McpNoticeTableTests
{
    /// <summary>One text: what selects it, how its case produces that, and the text exactly.</summary>
    internal sealed record Row(string Id, string Evidence, string Produced, string Text);

    private const string EndToEnd = "end to end";
    private const string Session = "through the session";
    private const string Constructed = "constructed";
    private const string Guard = "through the transport guard";
    private const string Id = "<id>";

    private static readonly string Completed = McpQueryOutcomeTests.QueryNotices["succeeded"];
    private static readonly string EvidenceUnavailable = McpQueryOutcomeTests.QueryNotices["completion_evidence_unavailable"];

    /// <summary>Every notice, before the data statement that ends each one. <c>&lt;id&gt;</c> is the attachment ID.</summary>
    internal static readonly Row[] Notices =
    [
        new("arguments", "the arguments break the tool's schema; the call never reaches the session, so it writes no request",
            EndToEnd, "Nothing was sent: the arguments do not fit the input schema of briosa_search_operations. limit must " +
            "be from 1 to 25. Correct the arguments and call the tool again."),
        new("succeeded-query", "succeeded: MP code 2 and every output retrieved", EndToEnd, Completed),
        new("succeeded-query-getters-refused", "succeeded with the output-getters-refused warning: the server's reviewed " +
            "reply, whose three object list getters the SDK refused", EndToEnd, ReviewedOutputGetterRefusalsTests.Notice),
        new("succeeded-discovery", "succeeded, for a discovery tool", EndToEnd, "Succeeded."),
        new("partial-success", "partial_success: MP code 4", EndToEnd, McpQueryOutcomeTests.QueryNotices["partial_success"]),
        new("outputs-incomplete", "outputs_incomplete: completed, an output not delivered", EndToEnd,
            McpQueryOutcomeTests.QueryNotices["outputs_incomplete"]),
        new("mp-failed", "mp_failed: a completed MP failure", EndToEnd, McpQueryOutcomeTests.QueryNotices["mp_failed"]),
        new("output-write-failed", "output_write_failed: completed, its result file could not be written", EndToEnd,
            McpQueryOutcomeTests.QueryNotices["output_write_failed"]),
        new("outcome-unknown", "started_outcome_unknown, from the server", EndToEnd,
            McpQueryOutcomeTests.QueryNotices["started_outcome_unknown"]),
        new("evidence-unavailable", "completion_evidence_unavailable: the MP request was handed to the transport, its " +
            "response read in full, no trustworthy evidence; the session stays attached", EndToEnd, EvidenceUnavailable),
        new("fault-after-send", "completion_evidence_unavailable (client-fault-after-send): the MP request was handed to the " +
            "transport and the command then failed inside Briosa", EndToEnd, EvidenceUnavailable),
        new("abandoned-now", "the MP request was begun and abandoned, and this call made the session invalid", EndToEnd,
            EvidenceUnavailable + " " + McpWire.AbandonedNotice(Id)),
        new("not-started", "not_started: the server did not start the operation", EndToEnd,
            McpQueryOutcomeTests.QueryNotices["not_started"]),
        new("invalid-named", "invalid_request; failure.request_validation.field_path holds a name", EndToEnd,
            McpWire.ValidationNamesField),
        new("invalid-names-no-field", "invalid_request; the server's field_path is empty", EndToEnd, McpWire.ValidationNamesNoField),
        new("invalid-withheld", "invalid_request with keep_result_local; field_path withheld as unverifiable", EndToEnd,
            McpWire.ValidationFieldWithheld),
        new("invalid-without-detail", "invalid_request without validation detail", EndToEnd, McpWire.ValidationWithoutDetail),
        new("invalid-restriction-header", "invalid_request with the server code caller-restriction-invalid", EndToEnd,
            McpWire.ValidationRestrictionHeader),
        new("refused-session-ended", "refused, no request written; the session is invalid because its connection ended",
            Session, McpWire.InvalidNotice(McpWire.InvalidBecauseEnded, Id)),
        new("refused-session-abandoned", "refused, no request written; the session is invalid because a request was abandoned",
            EndToEnd, McpWire.AbandonedInvalidNotice(Id)),
        new("refused-session-command-failed", "refused, no request written; the session is invalid because a command failed " +
            "inside Briosa", EndToEnd, McpWire.InvalidNotice(McpWire.InvalidBecauseCommandFailed, Id)),
        new("refused-first-command-failed", "refused, no request written; a first attachment is invalid because its command " +
            "failed inside Briosa after its server was verified", EndToEnd,
            McpWire.InvalidNotice(McpWire.InvalidBecauseCommandFailed, Id)),
        new("refused-session-bookkeeping", "refused, no request written; the session is invalid because its bookkeeping failed " +
            "after a command returned", EndToEnd, McpWire.InvalidNotice(McpWire.InvalidBecauseBookkeepingFailed, Id)),
        new("refused-reattach-not-applicable", "refused, no request written; reattach_attachment_id while not invalid",
            EndToEnd, "Nothing was sent: reattach_attachment_id is accepted only while the session is invalid."),
        new("refused-reattach-mismatch", "refused, no request written; reattach_attachment_id names another attachment",
            EndToEnd, "Nothing was sent: reattach_attachment_id does not name this session's invalid attachment, which is \"" +
            Id + "\"."),
        new("cancelled-before-anything", "client-cancelled-before-send; no request written", Session,
            "Nothing was sent: the call was cancelled before Briosa sent it."),
        new("cancelled-after-discovery", "client-cancelled-before-send after both discovery requests were answered in full " +
            "(the cancellation lands between the listing and the MP request: a race)", Constructed,
            McpWire.OnlyDiscoverySent + ": the call was cancelled before it finished."),
        new("refused-before-sending", "rejected_locally before any request (the request is too large)", EndToEnd,
            "Nothing was sent: Briosa refused the call before sending it; see failure.diagnostic_code and failure.input."),
        new("refused-after-discovery", "rejected_locally after the discovery requests (a tier call does not serve)", EndToEnd,
            McpWire.OnlyDiscoverySent + ": Briosa refused the call; see failure.diagnostic_code and failure.input."),
        new("unreachable-nothing-sent", "server_unreachable; no request written (nothing listens)", EndToEnd,
            "Nothing was sent: the Briosa server could not be reached. Briosa never starts a server; start it with the " +
            "Control Center or the application that owns it."),
        new("unreachable-answered", "server_unreachable; discovery requests written, the failing one answered in full with " +
            "UNAVAILABLE, nothing abandoned", EndToEnd, McpWire.OnlyDiscoverySent + ": the discovery request " +
            "ListCapabilities failed; see failure.diagnostic_code."),
        new("unreachable-connection-ended", "server_unreachable (server-connection-replaced); no request written (the verified " +
            "connection ended between the session's check and the first request: a race)", Constructed,
            "Nothing was sent: this session's verified connection to the Briosa server had ended, and Briosa does not open " +
            "another."),
        new("unreachable-connection-ended-after-discovery", "server_unreachable (server-connection-replaced) after a discovery " +
            "request was answered (the connection ends between two requests: a race)", Constructed,
            McpWire.OnlyDiscoverySent + ": the connection to the Briosa server ended during the call, and Briosa does not " +
            "open another."),
        new("discovery-abandoned-first", "a discovery request written and abandoned on a first attachment; the session stays " +
            "unattached", Session, McpWire.DiscoveryAbandonedNotice("ListCapabilities")),
        new("discovery-abandoned-deadline", "the same, ended by the listing's 15-second deadline (server_unreachable)",
            EndToEnd + " (McpThirdReviewTests)", McpWire.DiscoveryAbandonedNotice("ListCapabilities")),
        new("discovery-abandoned-reattach", "a discovery request written and abandoned on a reattachment; the session stays " +
            "invalid with the same ID", Session, McpWire.DiscoveryAbandonedNotice("ListCapabilities")),
        new("discovery-abandoned-attached", "a discovery request written and abandoned on an attached session, which this " +
            "call made invalid", Session, McpWire.DiscoveryAbandonedNotice("ListCapabilities") + " " + McpWire.AbandonedNotice(Id)),
        new("discovery-write-failed", "a discovery request's opening frame counted as written, and the write under it " +
            "failed before any byte reached the connection; the request is abandoned", Guard,
            McpWire.DiscoveryAbandonedNotice("GetServerInfo")),
        new("discovery-abandoned-too-large", "server_incompatible (discovery-response-too-large): the listing is over the " +
            "client's receive limit and abandoned", EndToEnd, McpWire.DiscoveryAbandonedNotice("ListCapabilities")),
        new("incompatible-after-discovery", "server_incompatible after GetServerInfo was answered (the wrong target)", EndToEnd,
            McpWire.OnlyDiscoverySent + ": the Briosa server is not one this tool can use; see failure.diagnostic_code and " +
            "server.verification_problems."),
        new("incompatible-nothing-sent", "server_incompatible with no request written (not reachable end to end: " +
            "incompatibility is learnt from an answer)", Constructed, "Nothing was sent: the Briosa server is not one this " +
            "tool can use; see failure.diagnostic_code and server.verification_problems."),
        new("internal-error", "internal_error: the MCP server failed before the MP request was handed over; what else was " +
            "written is not known", EndToEnd, "No operation was submitted: the Briosa MCP server failed unexpectedly; see " +
            "failure.diagnostic_code."),
        new("usage-without-violation", "usage_error without an argument violation (not reachable: usage_error comes only " +
            "with one)", Constructed, "Nothing was sent: the arguments do not fit the input schema of briosa_status."),
        new("unreportable-do-not-retry", "the result could not be built, for an outcome after which the operation may have " +
            "run (a success is reported as output_write_failed)", EndToEnd, "DO NOT RETRY. Briosa could not report this " +
            "call's result in full. If the call sent an operation, it may have run; check SpatialAnalyzer's state before " +
            "you decide on a new call."),
        new("unreportable-nothing-ran", "the result could not be built, for an outcome after which nothing ran", EndToEnd,
            "Nothing ran, but Briosa could not report this call's result in full; see outcome and failure.diagnostic_code.")
    ];

    /// <summary>
    /// Each factual clause, a row whose evidence makes it true, and a neighbouring row whose
    /// evidence makes it false, which must therefore choose a different text.
    /// </summary>
    public static TheoryData<string, string, string> Clauses() => new()
    {
        { "Nothing was sent", "refused-before-sending", "refused-after-discovery" },
        { "Nothing was sent", "cancelled-before-anything", "cancelled-after-discovery" },
        { "Nothing was sent", "cancelled-before-anything", "discovery-abandoned-first" },
        { "Nothing was sent", "unreachable-nothing-sent", "unreachable-answered" },
        { "Nothing was sent", "unreachable-connection-ended", "unreachable-connection-ended-after-discovery" },
        { "Nothing was sent", "incompatible-nothing-sent", "incompatible-after-discovery" },
        { "Nothing was sent", "arguments", "succeeded-query" },
        { "Nothing was sent", "refused-session-abandoned", "abandoned-now" },
        { "Nothing was sent", "refused-reattach-mismatch", "discovery-abandoned-reattach" },
        { "Nothing was sent", "usage-without-violation", "internal-error" },
        { "only discovery requests were sent", "refused-after-discovery", "refused-before-sending" },
        { "only discovery requests were sent", "unreachable-answered", "unreachable-nothing-sent" },
        { "could not be reached", "unreachable-nothing-sent", "unreachable-answered" },
        { "could not be reached", "unreachable-nothing-sent", "discovery-abandoned-deadline" },
        { "could not be reached", "unreachable-nothing-sent", "unreachable-connection-ended" },
        { "Briosa began sending the discovery request", "discovery-abandoned-first", "unreachable-answered" },
        { "Briosa began sending the discovery request", "discovery-abandoned-too-large", "incompatible-after-discovery" },
        { "Briosa began sending the discovery request", "discovery-write-failed", "unreachable-nothing-sent" },
        { "may or may not have reached the Briosa server", "discovery-write-failed", "unreachable-answered" },
        { "only discovery requests were sent", "unreachable-answered", "discovery-write-failed" },
        { "This session is now invalid", "abandoned-now", "evidence-unavailable" },
        { "This session is now invalid", "discovery-abandoned-attached", "discovery-abandoned-reattach" },
        { "This session is now invalid", "discovery-abandoned-attached", "discovery-abandoned-first" },
        { "names the first invalid field", "invalid-named", "invalid-withheld" },
        { "names the first invalid field", "invalid-named", "invalid-names-no-field" },
        { "names the first invalid field", "invalid-named", "invalid-without-detail" },
        { "withheld", "invalid-withheld", "invalid-named" },
        { "a defect in Briosa", "invalid-restriction-header", "invalid-without-detail" },
        { "Nothing ran", "not-started", "mp-failed" },
        { "Nothing ran", "invalid-named", "evidence-unavailable" },
        { "Nothing ran", "unreportable-nothing-ran", "unreportable-do-not-retry" },
        { "every output was retrieved", "succeeded-query", "outputs-incomplete" },
        { "every output was retrieved", "succeeded-query", "succeeded-query-getters-refused" },
        { "were not delivered", "succeeded-query-getters-refused", "succeeded-query" },
        { "Briosa began sending the request", "evidence-unavailable", "internal-error" },
        { "its verified connection to the Briosa server ended", "refused-session-ended", "refused-session-abandoned" },
        { "failed inside Briosa", "refused-session-command-failed", "refused-session-bookkeeping" },
        { "could not update it after an earlier call returned its result", "refused-session-bookkeeping",
            "refused-session-command-failed" }
    };

    /// <summary>Every line on standard error after <c>briosa-cli mcp: </c>, as a whole case shows them.</summary>
    internal static readonly (string Id, string Evidence, string Produced, string[] Lines)[] ErrorLines =
    [
        ("attached", "a first attachment committed as attached; a success writes no outcome line", EndToEnd,
            [McpWire.AttachedLine]),
        ("reattached", "a reattachment verified in full", EndToEnd,
            [McpWire.AbandonedLine, "briosa_query: completion_evidence_unavailable (transport-internal)", McpWire.ReattachedLine]),
        ("invalid-abandoned", "a verified first attachment whose MP request was abandoned: committed as invalid, never attached",
            EndToEnd, [McpWire.AbandonedLine, "briosa_query: completion_evidence_unavailable (transport-internal)"]),
        ("invalid-ended", "the verified connection ended after the last response was read in full", Session,
            [McpWire.EndedLine]),
        ("invalid-command-failed", "a command on an attached session failed inside Briosa after its MP request was sent",
            EndToEnd, [McpWire.AttachedLine, McpWire.CommandFailedLine,
                "briosa_query: completion_evidence_unavailable (client-fault-after-send)"]),
        ("invalid-first-command-failed", "a first query's command failed inside Briosa after its server was verified and " +
            "its MP request sent: committed as invalid, never attached", EndToEnd,
            [McpWire.CommandFailedLine, "briosa_query: completion_evidence_unavailable (client-fault-after-send)"]),
        ("invalid-bookkeeping", "the session's bookkeeping failed after a first query returned its known success: committed " +
            "as invalid, never attached; the success writes no outcome line", EndToEnd, [McpWire.BookkeepingFailedLine]),
        ("outcome-line", "a call that did not succeed: its outcome and printable code", EndToEnd,
            ["briosa_query: server_incompatible (server-target-mismatch)"]),
        ("result-report-failed", "the result of a successful call could not be built", EndToEnd,
            [McpWire.AttachedLine, "briosa_query: result-report-failed"]),
        ("stdout-abandoned", "a write to standard output still unfinished one second after shutdown began", EndToEnd,
            [McpWire.StandardOutputAbandonedLine]),
        ("dropped-incomplete", "bytes after the last newline when standard output is flushed", "through the output guard",
            ["dropped an incomplete outgoing message"]),
        ("dropped-not-json-rpc", "a line that is not one well-formed JSON-RPC 2.0 message", "through the output guard",
            ["dropped an outgoing message that was not well-formed JSON-RPC"]),
        ("command-unknown-option", "a command line with an option mcp does not define", EndToEnd,
            ["usage_error (usage-unknown-option)"]),
        ("command-missing-value", "an option given without its value, such as --endpoint at the end", EndToEnd,
            ["usage_error (usage-missing-value)"]),
        ("command-duplicate-option", "an option given twice", EndToEnd, ["usage_error (usage-duplicate-option)"]),
        ("command-unexpected-argument", "an argument, which mcp takes none of", EndToEnd,
            ["usage_error (usage-unexpected-argument)"]),
        ("command-invalid-value", "--max-inline-bytes that is not an integer from 0 to 4,194,304", EndToEnd,
            ["usage_error (usage-invalid-value)"]),
        ("command-not-loopback", "--endpoint that is not a loopback IP endpoint", EndToEnd,
            ["rejected_locally (endpoint-not-loopback)"]),
        ("command-failed", "the server failed unexpectedly (standard input could not be opened)", EndToEnd,
            ["internal_error (mcp-server-failed)"])
    ];

    public static TheoryData<string> NoticeIds() => new(Notices.Where(row => row.Id != "discovery-abandoned-deadline")
        .Select(row => row.Id));

    public static TheoryData<string> ErrorLineIds() => new(ErrorLines.Select(row => row.Id));

    [Theory]
    [MemberData(nameof(NoticeIds))]
    public async Task EachNoticeIsChosenByItsEvidence(string id)
    {
        var row = Notices.Single(candidate => candidate.Id == id);
        var (notice, attachmentId) = await ProduceNoticeAsync(id);
        Assert.Equal(row.Text.Replace(Id, attachmentId ?? Id, StringComparison.Ordinal) + " " + McpWire.DataStatement, notice);
    }

    [Theory]
    [MemberData(nameof(Clauses))]
    public void AFactualClauseIsChosenOnlyWhereItsEvidenceHolds(string clause, string holds, string fails)
    {
        var where = Notices.Single(row => row.Id == holds);
        var neighbour = Notices.Single(row => row.Id == fails);
        Assert.Contains(clause, where.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(clause, neighbour.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTableHasEveryNoticeOnceAndEveryClauseNeighbourIsInIt()
    {
        Assert.Equal(Notices.Length, Notices.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ErrorLines.Length, ErrorLines.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var row in Notices)
        {
            Assert.False(string.IsNullOrWhiteSpace(row.Evidence));
            Assert.StartsWith(row.Produced is Constructed or Session or Guard ? row.Produced : EndToEnd, row.Produced,
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(ErrorLineIds))]
    public async Task EachStandardErrorLineIsChosenByItsEvidence(string id)
    {
        var expected = ErrorLines.Single(row => row.Id == id).Lines;
        Assert.Equal(expected, await ProduceErrorLinesAsync(id));
    }

    public static TheoryData<string, string, string> ErrorClauses() => new()
    {
        // a line, a case that writes it, and a neighbouring case where it would be false and is not written
        { McpWire.AttachedLine, "attached", "invalid-bookkeeping" },
        { McpWire.AttachedLine, "attached", "invalid-abandoned" },
        { McpWire.BookkeepingFailedLine, "invalid-bookkeeping", "invalid-command-failed" },
        { McpWire.CommandFailedLine, "invalid-command-failed", "invalid-bookkeeping" },
        { McpWire.CommandFailedLine, "invalid-first-command-failed", "invalid-bookkeeping" },
        { McpWire.AttachedLine, "attached", "invalid-first-command-failed" },
        { McpWire.AbandonedLine, "invalid-abandoned", "invalid-ended" },
        { McpWire.EndedLine, "invalid-ended", "invalid-abandoned" },
        { McpWire.ReattachedLine, "reattached", "attached" }
    };

    [Theory]
    [MemberData(nameof(ErrorClauses))]
    public void AStandardErrorLineIsWrittenOnlyWhereItsEvidenceHolds(string line, string holds, string fails)
    {
        Assert.Contains(line, ErrorLines.Single(row => row.Id == holds).Lines);
        Assert.DoesNotContain(line, ErrorLines.Single(row => row.Id == fails).Lines);
    }

    [Fact]
    public void EveryUsageCodeTheParserCanGiveForMcpHasARow()
    {
        // CommandParser's codes for a command line that starts with mcp, which takes no
        // positional argument, two options with values, and no switch: the command-name
        // codes and usage-missing-argument cannot occur; McpCommand adds usage-invalid-value.
        string[] reachable = ["usage-unknown-option", "usage-missing-value", "usage-duplicate-option",
            "usage-unexpected-argument", "usage-invalid-value"];
        var tabled = ErrorLines.SelectMany(row => row.Lines)
            .Where(line => line.StartsWith("usage_error (", StringComparison.Ordinal))
            .Select(line => line["usage_error (".Length..^1]);
        Assert.Equal(reachable.Order(StringComparer.Ordinal), tabled.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ASuccessfulCallWritesNoOutcomeLine()
    {
        var lines = await ProduceErrorLinesAsync("attached");
        Assert.DoesNotContain(lines, line => line.StartsWith("briosa_query: ", StringComparison.Ordinal));
    }

    // ---- notices -----------------------------------------------------------------------

    private static async Task<(string Notice, string? AttachmentId)> ProduceNoticeAsync(string id)
    {
        switch (id)
        {
            case "arguments":
                return Last(await RunAsync(_ => { }, calls: [("briosa_search_operations", """{"limit":26}""")]));
            case "succeeded-query":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server)));
            case "succeeded-query-getters-refused":
                return Last(await RunAsync(
                    server => server.Reply = _ => FakeReply.Ok(ReviewedOutputGetterRefusalsTests.Genuine()),
                    calls: [("briosa_query", ReviewedOutputGetterRefusalsTests.QueryArguments)]));
            case "succeeded-discovery":
                return Last(await RunAsync(_ => { }, calls: [("briosa_status", "{}")]));
            case "partial-success" or "outputs-incomplete" or "mp-failed" or "outcome-unknown" or "not-started":
                var label = id switch { "mp-failed" => "mp-failure", "not-started" => "policy-denial", _ => id };
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange(label, server)));
            case "output-write-failed":
                using (var failing = TestEnvironment.Create(new FailingWriteFileSystem(_ => true)))
                {
                    return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server), failing.Environment,
                        calls: [("briosa_query", LocalQuery)]));
                }
            case "evidence-unavailable":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("no-trailer", server)));
            case "fault-after-send":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("session-returning"), calls: [("briosa_status", "{}"), ("briosa_query", Query)]), 1);
            case "abandoned-now":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("dropped", server)));
            case "invalid-named" or "invalid-names-no-field" or "invalid-withheld" or "invalid-without-detail":
                return Last(await RunAsync(server => server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument,
                    Validation(id switch
                    {
                        "invalid-named" => "group_name.object_name",
                        "invalid-names-no-field" => "",
                        "invalid-withheld" => "group_name.objectName",
                        _ => null
                    })), calls: [("briosa_query", id == "invalid-withheld" ? LocalQuery : Query)]));
            case "invalid-restriction-header":
                return Last(await RunAsync(server => server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument,
                    CallOutcomeTests.Error(OperationFailureKind.Validation, MpOutcome.CallerRestrictionInvalid,
                        ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay))));
            case "refused-session-ended":
                return await RefusedAfterCleanCloseAsync();
            case "refused-session-abandoned":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("dropped", server),
                    calls: [("briosa_query", Query), ("briosa_status", "{}")]));
            case "refused-session-command-failed":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("session-returning"),
                    calls: [("briosa_status", "{}"), ("briosa_query", Query), ("briosa_status", "{}")]));
            case "refused-first-command-failed":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("attach-returning"), calls: [("briosa_query", Query), ("briosa_status", "{}")]));
            case "refused-session-bookkeeping":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("after-command"), calls: [("briosa_query", Query), ("briosa_status", "{}")]));
            case "refused-reattach-not-applicable":
                return Last(await RunAsync(_ => { }, calls: [("briosa_status", """{"reattach_attachment_id":"0123456789abcdef"}""")]));
            case "refused-reattach-mismatch":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("dropped", server),
                    calls: [("briosa_query", Query), ("briosa_status", """{"reattach_attachment_id":"0123456789abcdef"}""")]));
            case "cancelled-before-anything":
                return await CancelledBeforeAnythingAsync();
            case "cancelled-after-discovery":
                return Of(McpTool.Query, Envelope(BridgeOutcome.RejectedLocally, "cli", AttachmentSession.CancelledBeforeSendCode),
                    written: 2);
            case "refused-before-sending":
                return Last(await RunAsync(_ => { }, calls: [("briosa_query",
                    """{"operation_id":"analysis_operations.get_ith_point_from_group","request":{"group_name":{"object_name":""" +
                    "\"" + new string('a', StrictJsonInput.MaximumInputBytes) + "\"}}}")]));
            case "refused-after-discovery":
                return Last(await RunAsync(_ => { }, calls: [("briosa_query", McpQueryOutcomeTests.Arrange("tier-not-served", null!))]));
            case "unreachable-nothing-sent":
                return Last(await RunAsync(_ => { }, endpoint: "http://127.0.0.1:1"));
            case "unreachable-answered":
                return Last(await RunAsync(server => server.CapabilitiesReply = () => FakeReply.Status(StatusCode.Unavailable)));
            case "unreachable-connection-ended":
                return Of(McpTool.Status, Envelope(BridgeOutcome.ServerUnreachable, "transport", MpOutcome.ServerConnectionReplaced),
                    written: 0);
            case "unreachable-connection-ended-after-discovery":
                return Of(McpTool.Status, Envelope(BridgeOutcome.ServerUnreachable, "transport", MpOutcome.ServerConnectionReplaced),
                    written: 1);
            case "discovery-abandoned-first" or "discovery-abandoned-attached" or "discovery-abandoned-reattach":
                return await AbandonedListingAsync(id);
            case "discovery-write-failed":
                return await FailedFirstWriteAsync();
            case "discovery-abandoned-too-large":
                return Last(await RunAsync(server => server.CapabilitiesReply = () => FakeReply.Ok(new ListCapabilitiesResponse
                {
                    SpatialAnalyzerTarget = new string('x', BridgeContract.ClientReceiveLimitBytes + 1)
                })));
            case "incompatible-after-discovery":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("wrong-target", server)));
            case "incompatible-nothing-sent":
                return Of(McpTool.Status, Envelope(BridgeOutcome.ServerIncompatible, "cli", "server-target-mismatch"), written: 0);
            case "internal-error":
                return Last(await RunAsync(_ => { }, attachmentIds: () => throw new InvalidOperationException("No random source.")));
            case "usage-without-violation":
                return Of(McpTool.Status, Envelope(BridgeOutcome.UsageError, "cli", McpWire.ArgumentsInvalidCode), written: 0);
            case "unreportable-do-not-retry":
                return Last(await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server), hooks: FaultOnce("build-result")));
            case "unreportable-nothing-ran":
                return Last(await RunAsync(_ => { }, hooks: FaultOnce("build-result"),
                    calls: [("briosa_status", """{"reattach_attachment_id":"0123456789abcdef"}""")]));
            default:
                throw new ArgumentOutOfRangeException(nameof(id), id, "No case produces this row.");
        }
    }

    private const string Query = McpQueryOutcomeTests.Arguments;

    private static readonly string LocalQuery = McpQueryOutcomeTests.Arguments[..^1] + ""","keep_result_local":true}""";

    private static OperationError Validation(string? path)
    {
        var error = CallOutcomeTests.Error(OperationFailureKind.Validation, "request-validation-failed",
            ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
        if (path is not null)
        {
            error.RequestValidation = new RequestValidationDetails { FieldPath = path, Constraint = RequestFieldConstraint.NotBlank };
        }

        return error;
    }

    private static McpTestHooks FaultOnce(string point)
    {
        var armed = 1;
        return new McpTestHooks(Fault: at =>
        {
            if (at == point && Interlocked.Exchange(ref armed, 0) == 1)
            {
                throw new InvalidOperationException("A fault injected by the test.");
            }
        });
    }

    private sealed record Ran(IReadOnlyList<McpToolResult> Results, string StandardError);

    private static (string Notice, string? AttachmentId) Last(Ran ran, int index = -1)
    {
        var result = index < 0 ? ran.Results[^1] : ran.Results[index];
        return (result.Notice, result.AttachmentId);
    }

    // Runs the tool calls in order against a fresh fake server; by default one briosa_query.
    private static async Task<Ran> RunAsync(Action<FakeBriosaServer> arrange, BridgeEnvironment? environment = null,
        McpTestHooks? hooks = null, Func<string>? attachmentIds = null, string? endpoint = null,
        IReadOnlyList<(string Tool, string Arguments)>? calls = null)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        arrange(server);
        await using var run = McpRun.Start(endpoint ?? server.Endpoint, environment, attachmentIds: attachmentIds, hooks: hooks);
        await run.InitializeAsync();
        var results = new List<McpToolResult>();
        var number = 300;
        foreach (var (tool, arguments) in calls ?? [("briosa_query", Query)])
        {
            var result = await run.ToolAsync(number++, tool, arguments);
            McpQueryOutcomeTests.AssertShape(result);
            results.Add(result);
        }

        Assert.Equal(0, await run.CloseAsync());
        return new Ran(results, run.StandardError);
    }

    private static BridgeEnvelope Envelope(BridgeOutcome outcome, string source, string code) =>
        new(McpTools.Command(McpTool.Status), outcome)
        {
            Endpoint = "http://127.0.0.1:50051",
            Failure = BridgeEngine.Failure(source, code)
        };

    private static (string Notice, string? AttachmentId) Of(McpTool tool, BridgeEnvelope envelope, int written) =>
        (McpResults.Notice(tool, new SessionOutcome(envelope,
            new SessionSnapshot(AttachmentState.Unattached, null, "http://127.0.0.1:50051", null)) { RequestsWritten = written }), null);

    // The fourth review's case: the guard lets a request's opening frame through and counts
    // it, and the write under it fails before one byte reaches the connection. The calls
    // after it are the ones SubmissionHandler and AbandonmentInterceptor make when the
    // request and its call fail.
    private static async Task<(string Notice, string? AttachmentId)> FailedFirstWriteAsync()
    {
        const string Method = "/briosa.DiscoveryService/GetServerInfo";
        var guard = new SubmissionGuard();
        using var connection = new MemoryStream();
        await using var stream = new SubmissionGuardStream(connection, guard);
        await stream.WriteAsync(new byte[24]);
        var startedBefore = guard.Started;
        var request = guard.Permit();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        byte[] headers = [0, 0, 0, 1, 5, 0, 0, 0, 1];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.WriteAsync(headers, cancelled.Token).AsTask());
        Assert.Equal(24, connection.Length);
        guard.RequestFailed(request);
        guard.RetireUnused();
        guard.CallFailed(startedBefore);
        guard.NameAbandoned(Method);
        Assert.Equal(1, guard.Opened);
        Assert.True(guard.Abandoned);
        var envelope = new BridgeEnvelope(McpTools.Command(McpTool.Query), BridgeOutcome.RejectedLocally)
        {
            Endpoint = "http://127.0.0.1:50051",
            Failure = BridgeEngine.Failure("cli", AttachmentSession.CancelledBeforeSendCode)
        };
        var outcome = new SessionOutcome(envelope, new SessionSnapshot(AttachmentState.Unattached, null,
            "http://127.0.0.1:50051", null)) { RequestsWritten = guard.Opened, AbandonedRequest = guard.AbandonedMethod };
        return (McpResults.Notice(McpTool.Query, outcome), null);
    }

    private static async Task<(string Notice, string? AttachmentId)> CancelledBeforeAnythingAsync()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        using var session = new AttachmentSession(endpoint!, TestEnvironment.Shared.Environment, ConnectionOptions.Attachment, _ => { });
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var outcome = await session.RunAsync(McpTool.Status, (engine, token) => engine.StatusAsync(token), null, cancelled.Token);

        Assert.Equal(0, outcome.RequestsWritten);
        Assert.Empty(server.Calls);
        return (McpResults.Notice(McpTool.Status, outcome), outcome.Session.AttachmentId);
    }

    // A status call whose listing starts, sends three bytes, and stalls until the call is cancelled.
    private static async Task<SessionOutcome> CancelWhenTheListingStallsAsync(AttachmentSession session, FakeBriosaServer server,
        string? reattach)
    {
        var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.CapabilitiesReply = () => FakeReply.Stall(ServerProjection.AllCapabilities, 3, flushed);
        using var cancellation = new CancellationTokenSource();
        var call = session.RunAsync(McpTool.Status, (engine, token) => engine.StatusAsync(token), reattach, cancellation.Token);
        await flushed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await cancellation.CancelAsync();
        var outcome = await call.WaitAsync(TimeSpan.FromSeconds(30));
        server.CapabilitiesReply = null;
        Assert.Equal("/briosa.DiscoveryService/ListCapabilities", outcome.AbandonedRequest);
        return outcome;
    }

    private static async Task<(string Notice, string? AttachmentId)> AbandonedListingAsync(string id)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        Assert.True(LoopbackEndpoint.TryParse(server.Endpoint, out var endpoint));
        using var session = new AttachmentSession(endpoint!, TestEnvironment.Shared.Environment, ConnectionOptions.Attachment, _ => { });
        if (id == "discovery-abandoned-first")
        {
            var first = await CancelWhenTheListingStallsAsync(session, server, null);
            Assert.Equal(AttachmentState.Unattached, first.Session.State);
            Assert.False(first.AbandonedNow);
            Assert.Equal(2, first.RequestsWritten);
            return (McpResults.Notice(McpTool.Status, first), first.Session.AttachmentId);
        }

        var attached = await session.RunAsync(McpTool.Status, (engine, token) => engine.StatusAsync(token), null,
            CancellationToken.None);
        Assert.Equal(AttachmentState.Attached, attached.Session.State);
        var invalidated = await CancelWhenTheListingStallsAsync(session, server, null);
        Assert.Equal(AttachmentState.Invalid, invalidated.Session.State);
        Assert.True(invalidated.AbandonedNow);
        // This call's own two requests, not the four the connection carried.
        Assert.Equal(2, invalidated.RequestsWritten);
        if (id == "discovery-abandoned-attached")
        {
            return (McpResults.Notice(McpTool.Status, invalidated), invalidated.Session.AttachmentId);
        }

        // The reattachment's own listing stalls: the session stays invalid with the same ID.
        var reattach = await CancelWhenTheListingStallsAsync(session, server, invalidated.Session.AttachmentId);
        Assert.Equal(AttachmentState.Invalid, reattach.Session.State);
        Assert.Equal(invalidated.Session.AttachmentId, reattach.Session.AttachmentId);
        Assert.False(reattach.AbandonedNow);
        return (McpResults.Notice(McpTool.Status, reattach), reattach.Session.AttachmentId);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The fake is stopped inside the first call, or in finally when that call fails first.")]
    private static async Task<(string Notice, string? AttachmentId)> RefusedAfterCleanCloseAsync()
    {
        var (refused, _) = await CleanCloseAsync();
        return (McpResults.Notice(McpTool.Status, refused), refused.Session.AttachmentId);
    }

    // A verified first attachment whose connection ends cleanly after its last response, and
    // the call after it, which is refused; and the lines the session wrote.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "The fake is stopped inside the first call, or in finally when that call fails first.")]
    internal static async Task<(SessionOutcome Refused, string[] Lines)> CleanCloseAsync()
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
                var connection = McpThirdReviewTests.Connection(engine);
                await server.DisposeAsync();
                stopped = true;
                Assert.True(SpinWait.SpinUntil(() => connection.ConnectionLost, TimeSpan.FromSeconds(10)));
                return envelope;
            }, null, CancellationToken.None);
            Assert.Equal(AttachmentState.Invalid, first.Session.State);
            var refused = await session.RunAsync(McpTool.Status,
                (_, _) => throw new InvalidOperationException("Nothing may be sent on an invalid session."), null,
                CancellationToken.None);
            Assert.Equal(0, refused.RequestsWritten);
            return (refused, lines.ToArray());
        }
        finally
        {
            if (!stopped)
            {
                await server.DisposeAsync();
            }
        }
    }

    // ---- standard error ----------------------------------------------------------------

    private static async Task<string[]> ProduceErrorLinesAsync(string id)
    {
        switch (id)
        {
            case "attached":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server))).StandardError);
            case "reattached":
                return await ReattachedLinesAsync();
            case "invalid-abandoned":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("dropped", server))).StandardError);
            case "invalid-ended":
                return (await CleanCloseAsync()).Lines;
            case "invalid-command-failed":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("session-returning"), calls: [("briosa_status", "{}"), ("briosa_query", Query)])).StandardError);
            case "invalid-first-command-failed":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("attach-returning"))).StandardError);
            case "invalid-bookkeeping":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("after-command"))).StandardError);
            case "outcome-line":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("wrong-target", server))).StandardError);
            case "result-report-failed":
                return McpWire.ErrorLines((await RunAsync(server => McpQueryOutcomeTests.Arrange("success", server),
                    hooks: FaultOnce("build-result"))).StandardError);
            case "stdout-abandoned":
                return await AbandonedOutputLinesAsync();
            case "dropped-incomplete":
                return await GuardLinesAsync("""{"jsonrpc":"2.0","id":1,"result":{}}""");
            case "dropped-not-json-rpc":
                return await GuardLinesAsync("""{"jsonrpc":"2.0","id":1,"result":{},"extra":1}""" + "\n");
            case "command-unknown-option":
                return await CommandLinesAsync(["mcp", "--bogus"]);
            case "command-missing-value":
                return await CommandLinesAsync(["mcp", "--endpoint"]);
            case "command-duplicate-option":
                return await CommandLinesAsync(["mcp", "--endpoint", "http://127.0.0.1:50051", "--endpoint",
                    "http://127.0.0.1:50051"]);
            case "command-unexpected-argument":
                return await CommandLinesAsync(["mcp", "extra"]);
            case "command-invalid-value":
                return await CommandLinesAsync(["mcp", "--max-inline-bytes", "x"]);
            case "command-not-loopback":
                return await CommandLinesAsync(["mcp", "--endpoint", "http://10.0.0.1:50051"], exitCode: 3);
            case "command-failed":
                return await FailedCommandLinesAsync();
            default:
                throw new ArgumentOutOfRangeException(nameof(id), id, "No case produces this row.");
        }
    }

    private static async Task<string[]> ReattachedLinesAsync()
    {
        await using var server = await FakeBriosaServer.StartAsync();
        McpQueryOutcomeTests.Arrange("dropped", server);
        await using var run = McpRun.Start(server.Endpoint);
        await run.InitializeAsync();
        var dropped = await run.ToolAsync(320, "briosa_query", Query);
        var reattached = await run.ToolAsync(321, "briosa_status", "{\"reattach_attachment_id\":\"" + dropped.AttachmentId + "\"}");
        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("attached", reattached.SessionState);
        return McpWire.ErrorLines(run.StandardError);
    }

    private static async Task<string[]> AbandonedOutputLinesAsync()
    {
        await using var blocked = new McpSendBoundaryTests.BlockingOutput();
        List<string> lines = [];
        await using var guard = new JsonRpcOutputStream(blocked, lines.Add);
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":{}}""" + "\n"));
        await guard.FlushAsync();
        await guard.WriteAsync(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":2,"result":{}}""" + "\n"));
        guard.AbandonAfter(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAsync<IOException>(() => guard.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        return [.. lines];
    }

    private static async Task<string[]> GuardLinesAsync(string written)
    {
        using var output = new MemoryStream();
        List<string> lines = [];
        await using var guard = new JsonRpcOutputStream(output, lines.Add);
        await guard.WriteAsync(Encoding.UTF8.GetBytes(written));
        await guard.FlushAsync();
        Assert.Equal(0, output.Length);
        return [.. lines];
    }

    private static async Task<string[]> CommandLinesAsync(string[] arguments, int exitCode = 2)
    {
        await using var run = McpRun.StartCommand(arguments);
        var exit = await run.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(exitCode, exit);
        Assert.Empty(run.Lines);
        return McpWire.ErrorLines(run.StandardError);
    }

    private static async Task<string[]> FailedCommandLinesAsync()
    {
        using var output = new MemoryStream();
        await using var error = new LockedWriter();
        var exit = await CliApplication.RunAsync(["mcp"], new CliHost(output, error, TestEnvironment.Shared.Environment)
        {
            OpenStandardInput = () => throw new IOException("Standard input cannot be opened.")
        }, CancellationToken.None);
        Assert.Equal(1, exit);
        Assert.Equal(0, output.Length);
        return McpWire.ErrorLines(error.ToString());
    }
}
