using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Engine;

internal sealed partial class BridgeEngine
{
    private const string ConsumerFailed = "worker-execution-consumer-failed";
    private const string ModalDialog = "sa-modal-dialog-open";
    private const string ExternalUnconfirmed = "external-spatial-analyzer-unconfirmed";

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Every fault after transport hand-off preserves the fact that the request may have been sent.")]
    public async Task<BridgeEnvelope> ChangeLifecycleAsync(LifecycleRequest request, CancellationToken cancellationToken)
    {
        var envelope = new BridgeEnvelope(SdkLifecycleActions.Command(request.Action), BridgeOutcome.Succeeded)
        {
            Endpoint = _endpoint.Text
        };
        var data = CreateLifecycleData(request.Allowed, SdkLifecycleActions.Rpc(request.Action));
        envelope.Data = data;
        var facts = data["request"]!.AsObject();
        if (!request.Allowed.Contains(BridgeGrants.SdkLifecycle))
        {
            return RejectLifecycle(envelope, "lifecycle-not-allowed", "Grant sdk-lifecycle explicitly to make SDK changes.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return CancelLifecycleBeforeSend(envelope);
        }

        var method = LifecycleTransport.ChangingMethod(request.Action);
        var sent = false;
        try
        {
            using var lease = Connect();
            var connection = lease.Connection;
            var info = await VerifyLifecycleServerAsync(envelope, data, connection, cancellationToken).ConfigureAwait(false);
            if (info is null)
            {
                return envelope;
            }

            if (info.Compatibility!.Revision < BridgeContract.MinimumExecutionRevision)
            {
                envelope.Outcome = BridgeOutcome.ServerIncompatible;
                envelope.Failure = Failure("cli", "lifecycle-server-too-old");
                envelope.Guidance.Add("SDK lifecycle changes require Server 0.10.2 or later for SA 2026.1.0529.7.");
                return envelope;
            }

            var lifecycle = new LifecycleTransport(connection);
            SpatialAnalyzerLifecycleState? application = null;
            if (SdkLifecycleActions.IsAttach(request.Action))
            {
                application = await ReadLifecycleStateAsync(envelope, LifecycleTransport.ApplicationStateMethod,
                    () => lifecycle.ReadApplicationAsync(info, cancellationToken), AttachmentTargetUnderstood,
                    beforeChange: true, cancellationToken).ConfigureAwait(false);
                if (application is null)
                {
                    return envelope;
                }

                if (LifecycleStates.ApplicationEvidenceUnderstood(application))
                {
                    data["spatial_analyzer_state"] = ProtocolJson.ToNode(application);
                    data["state_source"] = "read";
                }
            }

            var canClearFault = SdkLifecycleActions.CanClearFault(request.Action);
            var before = await ReadLifecycleStateAsync(envelope, LifecycleTransport.SdkStateMethod,
                () => lifecycle.ReadSdkAsync(cancellationToken),
                state => LifecycleStates.Understood(state) && (!canClearFault || FaultEvidenceUnderstood(state)),
                beforeChange: true, cancellationToken).ConfigureAwait(false);
            if (before is null)
            {
                return envelope;
            }

            data["sdk_state"] = ProtocolJson.ToNode(before);
            data["state_source"] = "read";
            if (application is { ApplicationState: SpatialAnalyzerApplicationState.Ambiguous } or
                { DiagnosticCode: ExternalUnconfirmed })
            {
                return RejectLifecycle(envelope, "lifecycle-application-not-identified",
                    "Ask the operator to identify the target SpatialAnalyzer, then read lifecycle status.");
            }

            if (request.GenerationShown is { } shown &&
                !await shown(request.ExpectedGeneration, cancellationToken).ConfigureAwait(false))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return CancelLifecycleBeforeSend(envelope);
                }

                return RejectLifecycle(envelope, "lifecycle-generation-not-read",
                    "Read briosa_lifecycle_status and use the SDK generation shown in this attachment.");
            }

            if (canClearFault && ApplyFaultRule(envelope, before))
            {
                return envelope;
            }

            var deadlineMilliseconds = LifecycleTransport.DeadlineMilliseconds(request, info.LifecycleBounds);
            var deadline = DateTime.UtcNow.AddMilliseconds(deadlineMilliseconds);
            facts["deadline_milliseconds"] = deadlineMilliseconds;
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelLifecycleBeforeSend(envelope);
            }

            // After hand-off an interrupted call may have reached the server, even
            // if transport reports a deadline or cannot deliver a response.
            facts["request_sent"] = true;
            sent = true;
            request.Sending?.Invoke();
            await SendLifecycleAsync(envelope, data, facts, lifecycle, connection, request, before, method, deadline,
                cancellationToken).ConfigureAwait(false);
            return envelope;
        }
        catch (Exception) when (sent)
        {
            envelope.Transport = LifecycleTransport.Describe(method, StatusCode.Unknown);
            LifecycleResult.Unknown(envelope, facts, "cli", MpOutcome.FaultAfterSendCode);
            return envelope;
        }
    }

    // An explicit unconfirmed observation is sufficient to hold the request.
    // A snapshot that could clear the hold needs complete evidence.
    private static bool AttachmentTargetUnderstood(SpatialAnalyzerLifecycleState state) =>
        state.DiagnosticCode == ExternalUnconfirmed ||
        (state.ApplicationState == SpatialAnalyzerApplicationState.Ambiguous && LifecycleStates.Understood(state)) ||
        LifecycleStates.ApplicationEvidenceUnderstood(state);

    private static SpatialAnalyzerSdkIncident? CurrentIncident(SpatialAnalyzerSdkLifecycleState state) =>
        state.HasSdkGeneration && state.LastIncident is { } incident && incident.SdkGeneration == state.SdkGeneration
            ? incident : null;

    private static bool FaultEvidenceUnderstood(SpatialAnalyzerSdkLifecycleState state) =>
        state.SdkState != SpatialAnalyzerSdkState.Faulted ||
        CurrentIncident(state) is not { } incident ||
        NeedsOperator(state, incident) || !string.IsNullOrWhiteSpace(incident.DiagnosticCode);

    private static bool ApplyFaultRule(BridgeEnvelope envelope, SpatialAnalyzerSdkLifecycleState before)
    {
        if (before.SdkState == SpatialAnalyzerSdkState.Faulted)
        {
            var incident = CurrentIncident(before);
            if (NeedsOperator(before, incident))
            {
                RejectLifecycle(envelope, "lifecycle-operator-action-required",
                    "Ask the operator to inspect SpatialAnalyzer and the SDK, then read lifecycle status.");
                return true;
            }

            if (incident is { ExecutionDisposition: ExecutionDisposition.StartedOutcomeUnknown })
            {
                envelope.Warn("earlier-command-may-have-run",
                    "An earlier command may have run. Inspect SpatialAnalyzer before doing more work.");
            }
        }

        return false;
    }

    internal static bool NeedsOperator(SpatialAnalyzerSdkLifecycleState state, SpatialAnalyzerSdkIncident? incident) =>
        state.RecoveryState != SpatialAnalyzerSdkRecoveryState.RecoveryAvailable ||
        state.ExecutionReadinessState is SpatialAnalyzerExecutionReadinessState.CompetingClientSuspected or
            SpatialAnalyzerExecutionReadinessState.OperatorRecoveryRequired ||
        incident is { TerminationKind: SpatialAnalyzerSdkTerminationKind.WatchdogTerminated } ||
        incident?.DiagnosticCode == ModalDialog ||
        incident is { DiagnosticCode: ConsumerFailed } &&
            incident.ExecutionDisposition != ExecutionDisposition.NotStarted;

    private static BridgeEnvelope RejectLifecycle(BridgeEnvelope envelope, string code, string guidance)
    {
        envelope.Outcome = BridgeOutcome.RejectedLocally;
        envelope.Failure = Failure("cli", code);
        envelope.Guidance.Add(guidance);
        return envelope;
    }

    private static BridgeEnvelope CancelLifecycleBeforeSend(BridgeEnvelope envelope) =>
        RejectLifecycle(envelope, "client-cancelled-before-send", "The lifecycle request was cancelled before transport hand-off.");

    // The code of a changing request that ended with a bare status: no typed lifecycle error
    // and no malformed one. A blocked resend comes first, as on the MP path. Then the caller's
    // own cancellation decides, whatever status the client reported: Grpc.Net.Client can
    // report INTERNAL or UNAVAILABLE when the cancellation lands as the response begins to
    // arrive. transport and grpc_requests keep the status the client observed.
    private static string ChangeTransportCode(BriosaConnection connection, StatusCode status,
        CancellationToken cancellationToken) =>
        connection.ResendBlocked
            ? "request-resend-blocked"
            : ProtocolJson.TransportCode(cancellationToken.IsCancellationRequested ? StatusCode.Cancelled : status);

    private async Task SendLifecycleAsync(BridgeEnvelope envelope, JsonObject data, JsonObject facts,
        LifecycleTransport lifecycle, BriosaConnection connection, LifecycleRequest request,
        SpatialAnalyzerSdkLifecycleState before, string method, DateTime deadline, CancellationToken cancellationToken)
    {
        LifecycleResponse<SpatialAnalyzerSdkLifecycleState>? response = null;
        RpcException? failure = null;
        try
        {
            response = await lifecycle.ChangeAsync(request, deadline, cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            failure = exception;
        }

        _afterSend?.Invoke(cancellationToken);
        envelope.Transport = LifecycleTransport.Describe(method, failure?.StatusCode ?? StatusCode.OK);
        if (failure is null)
        {
            var state = LifecycleStates.Observed(response!.State, LifecycleStates.Understood);
            if (state is null || !SdkLifecycleResult.Reached(request, state) || LifecycleStates.HasErrorTrailer(response.Trailers))
            {
                if (state is not null)
                {
                    data["sdk_state"] = ProtocolJson.ToNode(state);
                    data["state_source"] = "response";
                }

                LifecycleResult.Unknown(envelope, facts, "cli", "lifecycle-evidence-conflict", "response");
                await RefreshLifecycleAsync(envelope, data, lifecycle, connection, identityFailure: null, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            facts["acceptance"] = "accepted";
            facts["completion"] = "ended";
            facts["effect"] = "reached";
            facts["evidence"] = "response";
            data["sdk_state"] = ProtocolJson.ToNode(state);
            data["state_source"] = "response";
            if (SdkLifecycleActions.IsAttach(request.Action))
            {
                if (!state.HasApplicationGeneration)
                {
                    envelope.Warn("application-not-associated",
                        "The server did not associate this attachment with an observed SpatialAnalyzer generation.");
                }

                envelope.Guidance.Add("Inspect the working frame, active collection, and units after a new attachment.");
            }

            await RefreshLifecycleAsync(envelope, data, lifecycle, connection, identityFailure: null, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var (error, malformed) = SdkLifecycleResult.ReadError(failure.Trailers, request.Action);
        if (error is null)
        {
            LifecycleResult.Unknown(envelope, facts, malformed ? "cli" : "transport",
                malformed ? "lifecycle-evidence-conflict" : ChangeTransportCode(connection, failure.StatusCode, cancellationToken));
            return;
        }

        data["sdk_state"] = ProtocolJson.ToNode(error.State);
        data["state_source"] = "lifecycle_error";
        SdkLifecycleResult.ApplyError(envelope, facts, request, failure.StatusCode, error, before.StateRevision);
        var identityFailure = SdkLifecycleActions.IsAttach(request.Action) &&
            envelope.Outcome == BridgeOutcome.LifecycleFailed &&
            failure.StatusCode == StatusCode.FailedPrecondition &&
            error is
            {
                Kind: SpatialAnalyzerSdkLifecycleFailureKind.IdentityMismatch,
                RecoveryGuidance: LifecycleRecoveryGuidance.CorrectEnvironment,
                DiagnosticCode: SdkLifecycleResult.IdentityNotReadyCode
            } && IsAttachmentHeldBack(error.State, request.ExpectedGeneration) ? error.State : null;
        if (identityFailure is not null)
        {
            envelope.Warn("connected-not-ready",
                "The server established a connection but held back MP readiness. Read the lifecycle state.");
        }

        if (envelope.Outcome != BridgeOutcome.LifecycleContinuing)
        {
            await RefreshLifecycleAsync(envelope, data, lifecycle, connection, identityFailure, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Supplementary reads do not replace the known result of the changing request.")]
    private static async Task RefreshLifecycleAsync(BridgeEnvelope envelope, JsonObject data,
        LifecycleTransport lifecycle, BriosaConnection connection, SpatialAnalyzerSdkLifecycleState? identityFailure,
        CancellationToken cancellationToken)
    {
        try
        {
            GetServerInfoResponse? info;
            try
            {
                info = await connection.GetServerInfoAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException)
            {
                info = null;
            }

            var reply = connection.Unusable || cancellationToken.IsCancellationRequested
                ? null
                : await lifecycle.ReadSdkAsync(cancellationToken).ConfigureAwait(false);
            var state = reply is null ? null : LifecycleStates.ReadEvidence(reply, LifecycleStates.Understood);
            if (info is not null && state is not null && ServerAssessment.Assess(info).Verified)
            {
                data["server_info"] = ProtocolJson.ToNode(info);
                data["server_info_read"] = "after_request";
                if (identityFailure is not null && state.StateRevision == identityFailure.StateRevision &&
                    IsAttachmentHeldBack(state, identityFailure.SdkGeneration))
                {
                    AddIdentityGuidance(envelope, info);
                }

                return;
            }
        }
        catch (Exception)
        {
        }

        envelope.Warn("lifecycle-refresh-failed",
            "The lifecycle refresh did not finish. Read lifecycle status for current state.");
    }

    private static bool IsAttachmentHeldBack(SpatialAnalyzerSdkLifecycleState state, int generation) =>
        state.SdkGeneration == generation && generation > 0 && state is
        {
            SdkState: SpatialAnalyzerSdkState.Running,
            ConnectionState: SpatialAnalyzerConnectionState.Connected,
            ExecutionReadinessState: SpatialAnalyzerExecutionReadinessState.Unverified,
            ReadyForMp: false,
            RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired
        };

    private static void AddIdentityGuidance(BridgeEnvelope envelope, GetServerInfoResponse info)
    {
        var guidance = (info.ActivatedSdkIdentity, info.ConnectedSpatialAnalyzerIdentity) switch
        {
            ({ MatchState: RuntimeIdentityMatchState.Unavailable }, _) =>
                "Ask the operator to confirm the activated SDK version or correct the SDK registration.",
            ({ MatchState: RuntimeIdentityMatchState.ExactMatch },
                { Source: RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState: RuntimeIdentityMatchState.Mismatch }) =>
                "Ask the operator to make the target release the only SpatialAnalyzer running. The current SDK attachment must end first.",
            ({ MatchState: RuntimeIdentityMatchState.ExactMatch },
                { Source: RuntimeIdentityEvidenceSource.OperatorAttestation, MatchState: RuntimeIdentityMatchState.Mismatch }) =>
                "Ask the operator to correct or clear the configured connected SpatialAnalyzer version evidence and restart the Briosa server.",
            ({ MatchState: RuntimeIdentityMatchState.ExactMatch }, { MatchState: RuntimeIdentityMatchState.Unavailable }) =>
                "Ask the operator to check the connected SpatialAnalyzer version and configure matching evidence if needed.",
            _ => null
        };
        if (guidance is not null)
        {
            envelope.Guidance.Add(guidance);
        }
    }
}
