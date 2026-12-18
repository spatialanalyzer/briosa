using System.Text.Json.Nodes;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Grpc.Core;

namespace Briosa.Cli.Engine;

/// <summary>
/// Reads one MP call's outcome without collapsing its dimensions. On gRPC OK it
/// checks <c>execution</c> and that no error trailer contradicts the OK; on failure
/// it decodes the typed <c>OperationError</c> trailer and uses it only when
/// <see cref="EvidenceConsistency"/> accepts it as evidence about this call. It
/// never infers a disposition the server did not send.
/// </summary>
internal static class MpOutcome
{
    public const string ResultExecutionMissing = "result-execution-missing";
    public const string TrailerMalformed = "operation-error-trailer-malformed";
    public const string ClientCancelled = "client-cancelled";
    public const string ClientDeadlineExceeded = "client-deadline-exceeded";
    public const string ResendBlocked = "request-resend-blocked";
    public const string ServerConnectionReplaced = "server-connection-replaced";
    public const string CallerRestrictionInvalid = "caller-restriction-invalid";

    /// <summary>The guidance of a validation failure whose detail names the field the server found.</summary>
    public const string NamedFieldGuidance =
        "The server rejected the request before running it. Correct the field named in failure.request_validation, " +
        "which is the first invalid field the server found, and send it again.";

    /// <summary>The guidance of a validation failure whose detail has an empty field path: no field is named.</summary>
    public const string UnnamedFieldGuidance =
        "The server rejected the request before running it. failure.request_validation gives the constraint the " +
        "request broke, but the server named no field. Correct the request and send it again.";

    /// <summary>The warning of every outcome whose completion evidence is unavailable.</summary>
    public const string CompletionEvidenceUnavailableMessage =
        "Briosa began sending the request, and no trustworthy evidence of how it ended came back. The operation may " +
        "have run.";

    private const string ReconcileGuidance =
        "Check SpatialAnalyzer's state before trying again. The CLI never retries or replays a call.";

    /// <summary>
    /// Fills the envelope's transport, failure, and execution members and returns the
    /// outcome. The result payload, if any, is delivered separately.
    /// </summary>
    public static BridgeOutcome Classify(MpCallObservation observation, MpCallContext call, BridgeEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(observation);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(envelope);
        envelope.Transport = new JsonObject
        {
            ["method"] = call.FullyQualifiedMethod,
            ["status"] = ProtocolJson.StatusName(observation.Status)
        };
        var execution = Members(requestSent: true, call.CallerRestriction);
        envelope.Execution = execution;
        if (observation.ResendBlocked)
        {
            // The HTTP stack tried to submit the request a second time; the CLI
            // stopped it, so whatever else arrived is not evidence of one call. The
            // CLI saw only the second attempt, not why the first one ended.
            envelope.Warn(ResendBlocked,
                "The HTTP client tried to send the request a second time on this connection, and the CLI blocked " +
                "that attempt, so the request was submitted at most once. Whether the server received or processed " +
                "the first attempt is not known.");
            return EvidenceUnavailable(execution, envelope, "cli", ResendBlocked);
        }

        return observation.Response is { } response
            ? ClassifySuccess(response, observation.Trailers, call, execution, envelope)
            : ClassifyFailure(observation, call, execution, envelope);
    }

    /// <summary>The diagnostic code of a fault after the request may have been sent.</summary>
    public const string FaultAfterSendCode = "client-fault-after-send";

    /// <summary>
    /// The outcome when something failed after the request was handed to the transport:
    /// the request counts as sent, nothing about how it ended is relied on, and the
    /// outcome is unknown. Built from fixed parts only, so that it cannot fail itself.
    /// </summary>
    public static BridgeEnvelope FaultAfterSend(BridgeEnvelope envelope, string callerRestriction, string? method)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        envelope.Transport = method is null
            ? null
            : new JsonObject { ["method"] = method, ["status"] = ProtocolJson.StatusName(StatusCode.Unknown) };
        var execution = Members(requestSent: true, callerRestriction);
        envelope.Execution = execution;
        envelope.Outcome = EvidenceUnavailable(execution, envelope, "cli", FaultAfterSendCode);
        return envelope;
    }

    /// <summary>The execution member for a call the CLI never sent: provably not started.</summary>
    public static JsonObject NotSent()
    {
        var execution = Members(requestSent: false, callerRestriction: null);
        execution["disposition"] = "EXECUTION_DISPOSITION_NOT_STARTED";
        execution["disposition_source"] = "cli";
        execution["completion_evidence"] = "available";
        return execution;
    }

    // Every execution member, always in this order; classification only fills values.
    private static JsonObject Members(bool requestSent, string? callerRestriction) => new()
    {
        ["request_sent"] = requestSent,
        ["caller_restriction"] = callerRestriction,
        ["disposition"] = null,
        ["disposition_source"] = null,
        ["completion_evidence"] = null,
        ["recovery_guidance"] = null,
        ["replay_guidance"] = null,
        ["replay_safety"] = null,
        ["worker_generation"] = null,
        ["mp_execution"] = null
    };

    private static BridgeOutcome ClassifySuccess(IMessage response, Metadata? trailers, MpCallContext call,
        JsonObject execution, BridgeEnvelope envelope)
    {
        var (error, malformed) = ReadOperationError(trailers);
        if (error is not null || malformed)
        {
            // An error trailer on a successful response contradicts the success.
            return Conflict(execution, envelope, EvidenceConsistency.OkWithError);
        }

        var field = ProtocolCatalog.FindExecutionField(response.Descriptor);
        var details = field is null ? null : field.Accessor.GetValue(response) as MpExecutionDetails;
        if (details is null)
        {
            return Conflict(execution, envelope, ResultExecutionMissing);
        }

        if (EvidenceConsistency.CheckResult(details, call, response, out var outputsOnly) is { } conflict)
        {
            // The server answers OK only with MP code 2 or 4 and every output
            // retrieved, in rows that name and cover this result's fields. Anything
            // else is not evidence of a success, with one reviewed exception.
            if (conflict == EvidenceConsistency.ResultExecutionContractViolation)
            {
                if (ReviewedOutputGetterRefusals.Accepts(response, details, call))
                {
                    // The call completed and returned what was retrieved. The rows keep
                    // the three refused getters, and the warning says that their lists
                    // are empty because they were not delivered.
                    Completed(execution, details);
                    envelope.Warn(ReviewedOutputGetterRefusals.WarningCode, ReviewedOutputGetterRefusals.WarningMessage);
                    return BridgeOutcome.Succeeded;
                }

                execution["mp_execution"] = ProtocolJson.ToNode(details);
            }
            else if (outputsOnly)
            {
                execution["mp_execution"] = Reported(details);
            }

            return Conflict(execution, envelope, conflict);
        }

        var partial = details.State == MpExecutionState.PartialSuccess;
        Completed(execution, details);
        if (partial)
        {
            envelope.Warn("partial-success",
                "SpatialAnalyzer returned MP code 4 (partial success): the command did its work but not its full " +
                "intended effect. The call is complete. Do not run it again to change the outcome.");
            return BridgeOutcome.PartialSuccess;
        }

        return BridgeOutcome.Succeeded;
    }

    // gRPC OK with a consistent MP result is the server's statement that the
    // operation completed (execution outcomes guide).
    private static void Completed(JsonObject execution, MpExecutionDetails details)
    {
        execution["disposition"] = "EXECUTION_DISPOSITION_COMPLETED";
        execution["disposition_source"] = "grpc_ok";
        execution["completion_evidence"] = "available";
        execution["mp_execution"] = ProtocolJson.ToNode(details);
    }

    private static BridgeOutcome ClassifyFailure(MpCallObservation observation, MpCallContext call, JsonObject execution,
        BridgeEnvelope envelope)
    {
        var (error, malformed) = ReadOperationError(observation.Trailers);
        if (error is null)
        {
            // Without a typed trailer nothing proves where the call stopped, and no
            // disposition is invented for it.
            var code = malformed ? TrailerMalformed
                : observation.CallerCancelled ? ClientCancelled
                : observation.CallerDeadlineReached && observation.Status == StatusCode.DeadlineExceeded
                    ? ClientDeadlineExceeded
                : observation.ReconnectRefused ? ServerConnectionReplaced
                : ProtocolJson.TransportCode(observation.Status);
            return EvidenceUnavailable(execution, envelope, malformed ? "cli" : "transport", code);
        }

        if (EvidenceConsistency.CheckError(error, observation.Status, call, out var outputsOnly) is { } conflict)
        {
            if (outputsOnly)
            {
                execution["mp_execution"] = Reported(error.MpExecution);
            }

            return Conflict(execution, envelope, conflict);
        }

        execution["disposition"] = ProtocolJson.EnumNode(error.ExecutionDisposition);
        execution["disposition_source"] = "operation_error";
        execution["recovery_guidance"] = ProtocolJson.EnumNode(error.RecoveryGuidance);
        execution["replay_guidance"] = ProtocolJson.EnumNode(error.ReplayGuidance);
        execution["replay_safety"] = ProtocolJson.EnumNode(error.ReplaySafety);
        execution["worker_generation"] = error.HasWorkerGeneration ? error.WorkerGeneration : null;
        execution["mp_execution"] = ProtocolJson.Optional(error.MpExecution);
        var failure = BridgeEngine.Failure("server", error.DiagnosticCode);
        failure["kind"] = ProtocolJson.EnumNode(error.Kind);
        failure["policy_denial"] = ProtocolJson.Optional(error.PolicyDenial);
        failure["request_validation"] = ProtocolJson.Optional(error.RequestValidation);
        envelope.Failure = failure;

        switch (error.ExecutionDisposition)
        {
            case ExecutionDisposition.NotStarted:
                execution["completion_evidence"] = "available";
                if (error.Kind == OperationFailureKind.Validation)
                {
                    envelope.Guidance.Add(string.Equals(error.DiagnosticCode, CallerRestrictionInvalid, StringComparison.Ordinal)
                        ? "The server rejected the restriction header this CLI sent, which is a defect in the CLI, not in " +
                          "the request. Nothing ran. Do not retry; report the defect."
                        : error.RequestValidation is null
                            ? "The server rejected the request before running it. Correct the request and send it again."
                            : error.RequestValidation.FieldPath.Length == 0
                                ? UnnamedFieldGuidance
                                : NamedFieldGuidance);
                    return BridgeOutcome.InvalidRequest;
                }

                if (error.PolicyDenial?.Rule is PolicyDenialRule.CallerProfile or PolicyDenialRule.CallerFlag)
                {
                    envelope.Warn("caller-restriction-denied",
                        "The server's own configuration admits this request, but the read-only restriction this CLI " +
                        "sends denied it. call cannot run it.");
                }

                envelope.Guidance.Add("The server did not start the operation. See failure.kind and " +
                    "execution.recovery_guidance for why.");
                return BridgeOutcome.NotStarted;
            case ExecutionDisposition.Completed:
                execution["completion_evidence"] = "available";
                if (error.Kind == OperationFailureKind.MpFailure)
                {
                    envelope.Guidance.Add("The operation ran and did not succeed. The call is complete; do not replay it.");
                    return BridgeOutcome.MpFailed;
                }

                // Every other completed failure follows a terminal MP result whose
                // outputs, or whole result, the server could not deliver.
                if (error.MpExecution?.State == MpExecutionState.PartialSuccess)
                {
                    envelope.Warn("partial-success",
                        "SpatialAnalyzer returned MP code 4 (partial success) before an output failed.");
                }

                envelope.Guidance.Add("The operation completed, but its result was not fully delivered. The call is " +
                    "complete; running it again to recover the result is not safe in general.");
                return BridgeOutcome.OutputsIncomplete;
            default:
                // STARTED_OUTCOME_UNKNOWN: the consistency rules admit no other disposition.
                execution["completion_evidence"] = "available";
                envelope.Warn("outcome-unknown",
                    "The server reports that the operation may have started and that its outcome is unknown.");
                envelope.Guidance.Add(ReconcileGuidance);
                return BridgeOutcome.StartedOutcomeUnknown;
        }
    }

    // The MP state and code of a reply whose only conflict is in its output rows or values
    // (#630). They agree with everything else the reply said and are shown for inspection,
    // but the outcome stays unavailable and nothing is decided from them. The rows, and any
    // text in them, are left out.
    private static JsonObject Reported(MpExecutionDetails details) => new()
    {
        ["state"] = ProtocolJson.EnumNode(details.State),
        ["mp_result_code"] = details.MpResultCode
    };

    // Conflicting evidence: nothing from the trailer or result is relied on.
    private static BridgeOutcome Conflict(JsonObject execution, BridgeEnvelope envelope, string code)
    {
        envelope.Warn("operation-evidence-conflict",
            "What the server returned is not consistent evidence about this call (see failure.diagnostic_code), so " +
            "the CLI does not rely on any of it.");
        return EvidenceUnavailable(execution, envelope, "cli", code);
    }

    private static BridgeOutcome EvidenceUnavailable(JsonObject execution, BridgeEnvelope envelope, string source, string code)
    {
        execution["disposition"] = null;
        execution["disposition_source"] = null;
        execution["recovery_guidance"] = null;
        execution["replay_guidance"] = null;
        execution["replay_safety"] = null;
        execution["worker_generation"] = null;
        execution["completion_evidence"] = "unavailable";
        envelope.Failure = BridgeEngine.Failure(source, code);
        envelope.Warn("completion-evidence-unavailable", CompletionEvidenceUnavailableMessage);
        envelope.Guidance.Add(ReconcileGuidance);
        return BridgeOutcome.CompletionEvidenceUnavailable;
    }

    /// <summary>
    /// Exactly one binary <c>briosa-operation-error-bin</c> entry that decodes is a
    /// typed error. None is "no typed detail"; several, a text entry, or bytes that do
    /// not decode are malformed.
    /// </summary>
    internal static (OperationError? Error, bool Malformed) ReadOperationError(Metadata? trailers)
    {
        if (trailers is null)
        {
            return (null, false);
        }

        var entries = trailers.Where(entry => string.Equals(entry.Key, BridgeContract.OperationErrorTrailer,
            StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length == 0)
        {
            return (null, false);
        }

        if (entries.Length > 1 || !entries[0].IsBinary)
        {
            return (null, true);
        }

        try
        {
            return (OperationError.Parser.ParseFrom(entries[0].ValueBytes), false);
        }
        catch (InvalidProtocolBufferException)
        {
            return (null, true);
        }
    }
}

/// <summary>
/// What the classifier needs to know about the call it reads. The replay safety is
/// the one discovery reported for the operation. <see cref="CodeFourMayBeFailure"/>
/// says whether the server may report MP code 4 as an MP failure for it, which it
/// does only for a few reviewed operations, none of them in the read-only tier.
/// </summary>
internal sealed record MpCallContext(
    string OperationId,
    string FullyQualifiedMethod,
    string CallerRestriction,
    MessageDescriptor ResultDescriptor,
    ReplaySafety ReplaySafety,
    bool CodeFourMayBeFailure,
    bool AllowPartialResults = false,
    FixtureEncoding Fixture = FixtureEncoding.None);
