using System.Text;
using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Tests.Mcp;

/// <summary>
/// With <c>keep_result_local</c>, a <c>briosa_query</c> result carries no text that the
/// server or SpatialAnalyzer supplied: only reviewed diagnostic codes, fixed text, and the
/// CLI's own values. The text goes into the result file with the result, under
/// <c>server_text</c>; a call that ends without a result file drops it and says so. It
/// never comes back in either copy of the envelope. Every free-text field is planted with
/// a sentinel. Without <c>keep_result_local</c> nothing changes.
/// </summary>
public sealed class McpLocalServerTextTests
{
    private const string Sentinel = "zz-sentinel";

    private static string LocalArguments(string operationId = CallOutcomeTests.Operation) =>
        """{"operation_id":""" + "\"" + operationId + "\"" + ""","request":""" + CallOutcomeTests.Request +
        ""","keep_result_local":true}""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AResultsServerTextGoesOnlyIntoTheResultFile(bool keepLocal)
    {
        using var environment = TestEnvironment.Create();
        await using var server = await FakeBriosaServer.StartAsync();
        PlantServerText(server);
        server.Reply = _ => FakeReply.Ok(CallOutcomeTests.Result(MpExecutionState.Succeeded, 2));
        await using var run = McpRun.Start(server.Endpoint, environment.Environment, maximumInlineBytes: 1_000_000);
        await run.InitializeAsync();

        var result = await run.ToolAsync(130, "briosa_query", keepLocal ? LocalArguments() : McpQueryOutcomeTests.Arguments);

        Assert.Equal(0, await run.CloseAsync());
        Assert.Equal("succeeded", result.Outcome);
        CallOutcomeTests.AssertOneRestrictedMpCall(server);
        McpQueryOutcomeTests.AssertShape(result);
        if (!keepLocal)
        {
            // Unchanged: the text is in the result, and the result is inline.
            Assert.Contains(run.Lines, line => Encoding.UTF8.GetString(line).Contains(Sentinel, StringComparison.Ordinal));
            Assert.DoesNotContain(McpWire.ServerTextKept, result.Warnings);
            Assert.Equal(Sentinel + "-version", result.Structured["server"]!["briosa_version"]!.GetValue<string>());
            return;
        }

        AssertNoSentinel(run);
        Assert.Contains(McpWire.ServerTextKept, result.Warnings);
        Assert.DoesNotContain(McpWire.ServerTextWithheld, result.Warnings);
        foreach (var claim in new[] { "briosa_version", "source_revision", "protocol_package", "spatial_analyzer_target", "interop_fingerprint" })
        {
            Assert.Null(result.Structured["server"]![claim]);
        }

        Assert.True(result.Structured["server"]!["verified"]!.GetValue<bool>());
        Assert.Null(result.Data["operation"]!["mp_step"]);
        Assert.Equal(CallOutcomeTests.Operation, result.Data["operation"]!["operation_id"]!.GetValue<string>());
        Assert.Null(result.Data["result"]);
        Assert.Equal("file", result.Data["result_delivery"]!.GetValue<string>());
        var file = result.Data["result_file"]!;
        Assert.Equal("matched", file["verification"]!.GetValue<string>());
        var bytes = await File.ReadAllBytesAsync(file["path"]!.GetValue<string>());
        Assert.Equal(bytes.Length, result.Data["result_json_bytes"]!.GetValue<int>());
        var stored = JsonNode.Parse(bytes)!.AsObject();
        Assert.Equal(["result", "server_text"], stored.Select(member => member.Key).ToArray());
        Assert.NotNull(stored["result"]!["complete_point_name"]);
        Assert.True(JsonNode.DeepEquals(new JsonObject
        {
            ["server.briosa_version"] = Sentinel + "-version",
            ["server.source_revision"] = Sentinel + "-revision",
            ["server.protocol_package"] = "briosa",
            ["server.spatial_analyzer_target"] = "2026.1.0529.7",
            ["server.interop_fingerprint"] = Sentinel + "-fingerprint",
            // Output rows name the result's fields; the server supplied those names too.
            ["execution.mp_execution.output_retrievals[0].field_name"] = "complete_point_name",
            ["execution.mp_execution.output_retrievals[1].field_name"] = "point_name_only",
            ["execution.mp_execution.output_retrievals[2].field_name"] = "vector_in_working",
            ["data.operation.mp_step"] = Sentinel + " MP step"
        }, stored["server_text"]), stored["server_text"]!.ToJsonString());
    }

    public static TheoryData<string, bool> Failures()
    {
        var rows = new TheoryData<string, bool>();
        foreach (var label in new[] { "policy-denial", "profile-denial", "caller-denial", "validation", "outputs-incomplete", "row-denied", "wrong-target", "no-trailer" })
        {
            rows.Add(label, true);
            rows.Add(label, false);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task ACallThatEndsWithoutAResultFileDropsTheServersText(string label, bool keepLocal)
    {
        {
            using var environment = TestEnvironment.Create();
            await using var server = await FakeBriosaServer.StartAsync();
            PlantServerText(server);
            var operationId = Arrange(label, server);
            await using var run = McpRun.Start(server.Endpoint, environment.Environment);
            await run.InitializeAsync();
            var arguments = keepLocal
                ? LocalArguments(operationId)
                : """{"operation_id":""" + "\"" + operationId + "\"" + ""","request":""" + CallOutcomeTests.Request + "}";

            var result = await run.ToolAsync(131, "briosa_query", arguments);

            Assert.Equal(0, await run.CloseAsync());
            McpQueryOutcomeTests.AssertShape(result);
            if (!keepLocal)
            {
                Assert.Contains(run.Lines, line => Encoding.UTF8.GetString(line).Contains(Sentinel, StringComparison.Ordinal));
                Assert.DoesNotContain(McpWire.ServerTextWithheld, result.Warnings);
                return;
            }

            AssertNoSentinel(run);
            Assert.Contains(McpWire.ServerTextWithheld, result.Warnings);
            Assert.DoesNotContain(McpWire.ServerTextKept, result.Warnings);
            Assert.Empty(environment.SpilledFiles());
            Assert.Null(result.Structured["server"]!["briosa_version"]);
            var failure = result.Structured["failure"]!;
            switch (label)
            {
                case "policy-denial":
                    Assert.Equal("not_started", result.Outcome);
                    // A code that is not a reviewed one is replaced by a fixed one.
                    Assert.Equal("server-diagnostic", result.DiagnosticCode);
                    Assert.Equal("POLICY_DENIAL_RULE_FLAG", failure["policy_denial"]!["rule"]!.GetValue<string>());
                    Assert.Null(failure["policy_denial"]!["denied_flag"]);
                    Assert.Null(failure["policy_denial"]!["request_option_field"]);
                    break;
                case "profile-denial":
                    Assert.Equal("not_started", result.Outcome);
                    Assert.Equal("operation-policy-denied", result.DiagnosticCode);
                    Assert.Null(failure["policy_denial"]!["admission_profile"]);
                    break;
                case "caller-denial":
                    // A reviewed code and a known risk flag stay.
                    Assert.Equal("caller-restriction-option-denied", result.DiagnosticCode);
                    Assert.Equal("interactive_ui", failure["policy_denial"]!["caller_denied_flag"]!.GetValue<string>());
                    Assert.Null(failure["policy_denial"]!["request_option_field"]);
                    break;
                case "validation":
                    Assert.Equal("invalid_request", result.Outcome);
                    Assert.Equal("request-validation-failed", result.DiagnosticCode);
                    Assert.Null(failure["request_validation"]!["field_path"]);
                    Assert.Equal("REQUEST_FIELD_CONSTRAINT_NOT_BLANK", failure["request_validation"]!["constraint"]!.GetValue<string>());
                    break;
                case "outputs-incomplete":
                    Assert.Equal("outputs_incomplete", result.Outcome);
                    Assert.True(result.DoNotRetry);
                    var rows = result.Execution["mp_execution"]!["output_retrievals"]!.AsArray();
                    Assert.All(rows, row => Assert.Null(row!["field_name"]));
                    Assert.Equal("server-diagnostic", rows[1]!["diagnostic_code"]!.GetValue<string>());
                    break;
                case "row-denied":
                    Assert.Equal("rejected_locally", result.Outcome);
                    Assert.Null(result.Data["operation"]!["mp_step"]);
                    Assert.Null(result.Data["operation"]!["policy_denial"]!["admission_profile"]);
                    break;
                case "wrong-target":
                    Assert.Equal("server_incompatible", result.Outcome);
                    Assert.Null(result.Structured["server"]!["spatial_analyzer_target"]);
                    Assert.Equal("2026.1.0529.7",
                        result.Structured["server"]!["expected_spatial_analyzer_target"]!.GetValue<string>());
                    break;
                default:
                    Assert.Equal("completion_evidence_unavailable", result.Outcome);
                    Assert.True(result.DoNotRetry);
                    Assert.True(result.Execution["request_sent"]!.GetValue<bool>());
                    break;
            }
        }
    }

    // Every free-text field the server reports for any call, planted with a sentinel.
    private static void PlantServerText(FakeBriosaServer server)
    {
        var info = FakeBriosaServer.DefaultServerInfo();
        info.Version.BriosaVersion = Sentinel + "-version";
        info.Version.SourceRevision = Sentinel + "-revision";
        info.Version.InteropFingerprint = Sentinel + "-fingerprint";
        server.ServerInfo = info;
        var capabilities = ServerProjection.AllCapabilities.Clone();
        foreach (var operation in capabilities.Operations)
        {
            operation.MpStep = Sentinel + " MP step";
        }

        server.AllCapabilities = capabilities;
    }

    // Arranges the failure and returns the operation the call names.
    private static string Arrange(string label, FakeBriosaServer server)
    {
        switch (label)
        {
            case "policy-denial":
                var denied = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, Sentinel + "-code",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                denied.PolicyDenial = new PolicyDenialDetails
                {
                    Rule = PolicyDenialRule.Flag,
                    DeniedFlag = Sentinel + "-flag",
                    RequestOptionField = Sentinel + "_option"
                };
                server.Reply = _ => FakeReply.Error(StatusCode.PermissionDenied, denied);
                break;
            case "profile-denial":
                var profile = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, "operation-policy-denied",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                profile.PolicyDenial = new PolicyDenialDetails { Rule = PolicyDenialRule.Profile, AdmissionProfile = Sentinel + "-profile" };
                server.Reply = _ => FakeReply.Error(StatusCode.PermissionDenied, profile);
                break;
            case "caller-denial":
                var restricted = CallOutcomeTests.Error(OperationFailureKind.PolicyDenied, "caller-restriction-option-denied",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                restricted.PolicyDenial = new PolicyDenialDetails
                {
                    Rule = PolicyDenialRule.CallerFlag,
                    CallerDeniedFlag = "interactive_ui",
                    RequestOptionField = Sentinel + "_option"
                };
                server.Reply = _ => FakeReply.Error(StatusCode.PermissionDenied, restricted);
                break;
            case "validation":
                var invalid = CallOutcomeTests.Error(OperationFailureKind.Validation, "request-validation-failed",
                    ExecutionDisposition.NotStarted, ReplayGuidance.DoNotReplay);
                invalid.RequestValidation = new RequestValidationDetails
                {
                    FieldPath = Sentinel + ".path",
                    Constraint = RequestFieldConstraint.NotBlank
                };
                server.Reply = _ => FakeReply.Error(StatusCode.InvalidArgument, invalid);
                break;
            case "outputs-incomplete":
                server.Reply = _ => FakeReply.Error(StatusCode.DataLoss, CallOutcomeTests.Error(
                    OperationFailureKind.OutputRetrievalFailure, "sdk-output-retrieval-failed", ExecutionDisposition.Completed,
                    ReplayGuidance.DoNotReplay, new MpExecutionDetails
                    {
                        State = MpExecutionState.Succeeded,
                        MpResultCode = 2,
                        OutputRetrievals =
                        {
                            new OutputRetrievalDetails { FieldName = "complete_point_name", State = OutputRetrievalState.Retrieved },
                            new OutputRetrievalDetails
                            {
                                FieldName = "point_name_only",
                                State = OutputRetrievalState.Failed,
                                DiagnosticCode = Sentinel + "-row-code"
                            },
                            new OutputRetrievalDetails { FieldName = "vector_in_working", State = OutputRetrievalState.Retrieved }
                        }
                    }));
                break;
            case "row-denied":
                // An operation the bridge does not serve is refused before anything is sent.
                var mutating = server.AllCapabilities.Operations.First(operation =>
                    operation.Effect == OperationEffect.Mutating && operation.RiskFlags.Count == 0 &&
                    operation.ExecutionScope == OperationExecutionScope.GlobalStateMutation);
                mutating.PolicyDenial = new PolicyDenialDetails { Rule = PolicyDenialRule.Profile, AdmissionProfile = Sentinel + "-row-profile" };
                return mutating.OperationId;
            case "wrong-target":
                server.ServerInfo.Version.SpatialAnalyzerTarget = Sentinel + "-target";
                break;
            default:
                server.Reply = _ => FakeReply.Status(StatusCode.Internal);
                break;
        }

        return CallOutcomeTests.Operation;
    }

    private static void AssertNoSentinel(McpRun run)
    {
        Assert.DoesNotContain(run.Lines, line => Encoding.UTF8.GetString(line).Contains(Sentinel, StringComparison.Ordinal));
        Assert.DoesNotContain("zz", run.StandardError, StringComparison.Ordinal);
    }
}
