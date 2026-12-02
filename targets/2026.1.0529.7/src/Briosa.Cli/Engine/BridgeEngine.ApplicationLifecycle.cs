using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Engine;

internal sealed partial class BridgeEngine
{
    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Every fault after transport hand-off preserves the fact that the request may have been sent.")]
    public async Task<BridgeEnvelope> ChangeApplicationLifecycleAsync(ApplicationLifecycleRequest request,
        CancellationToken cancellationToken)
    {
        var envelope = new BridgeEnvelope(ApplicationLifecycleActions.Command(request.Action), BridgeOutcome.Succeeded)
        {
            Endpoint = _endpoint.Text
        };
        var data = CreateLifecycleData(request.Allowed, ApplicationLifecycleActions.Rpc(request.Action));
        envelope.Data = data;
        var facts = data["request"]!.AsObject();
        if (!request.Allowed.Contains(BridgeGrants.ApplicationLifecycle))
        {
            return RejectLifecycle(envelope, "lifecycle-not-allowed",
                "Grant application-lifecycle explicitly to launch or close SpatialAnalyzer.");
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
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelLifecycleBeforeSend(envelope);
            }

            if (info is null)
            {
                return envelope;
            }

            if (info.Compatibility!.Revision < BridgeContract.MinimumExecutionRevision)
            {
                envelope.Outcome = BridgeOutcome.ServerIncompatible;
                envelope.Failure = Failure("cli", "lifecycle-server-too-old");
                envelope.Guidance.Add("Application lifecycle changes require Server 0.10.2 or later for SA 2026.1.0529.7.");
                return envelope;
            }

            if (request.GenerationShown is { } shown &&
                !await shown(request.ExpectedGeneration, cancellationToken).ConfigureAwait(false))
            {
                return cancellationToken.IsCancellationRequested
                    ? CancelLifecycleBeforeSend(envelope)
                    : RejectLifecycle(envelope, "lifecycle-generation-not-read",
                        "Read briosa_lifecycle_status and use the application generation shown in this attachment.");
            }

            var deadlineMilliseconds = LifecycleTransport.DeadlineMilliseconds(request, info.LifecycleBounds);
            var deadline = DateTime.UtcNow.AddMilliseconds(deadlineMilliseconds);
            facts["deadline_milliseconds"] = deadlineMilliseconds;
            if (cancellationToken.IsCancellationRequested)
            {
                return CancelLifecycleBeforeSend(envelope);
            }

            var lifecycle = new LifecycleTransport(connection);
            facts["request_sent"] = true;
            sent = true;
            request.Sending?.Invoke();
            await SendApplicationLifecycleAsync(envelope, data, facts, lifecycle, connection, request, method, deadline,
                cancellationToken).ConfigureAwait(false);
            return envelope;
        }
        catch (Exception) when (sent)
        {
            envelope.Transport = LifecycleTransport.Describe(method, StatusCode.Unknown);
            UnknownApplicationResult(envelope, facts, request.Action, "cli", MpOutcome.FaultAfterSendCode);
            return envelope;
        }
    }

    private async Task SendApplicationLifecycleAsync(BridgeEnvelope envelope, JsonObject data, JsonObject facts,
        LifecycleTransport lifecycle, BriosaConnection connection, ApplicationLifecycleRequest request, string method,
        DateTime deadline, CancellationToken cancellationToken)
    {
        LifecycleResponse<SpatialAnalyzerLifecycleState>? response = null;
        RpcException? failure = null;
        try
        {
            response = await lifecycle.ChangeAsync(request, deadline, cancellationToken).ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            failure = exception;
        }

        _afterSend?.Invoke();
        envelope.Transport = LifecycleTransport.Describe(method, failure?.StatusCode ?? StatusCode.OK);
        if (failure is null)
        {
            ApplyApplicationOk(envelope, data, facts, request, response!);
        }
        else
        {
            var (error, malformed) = ApplicationLifecycleResult.ReadError(failure.Trailers, request.Action);
            var foreign = ApplicationLifecycleResult.HasForeignError(failure.Trailers);
            if (error is null)
            {
                var code = connection.ResendBlocked ? "request-resend-blocked" : ProtocolJson.TransportCode(failure.StatusCode);
                if (malformed || foreign)
                {
                    ApplicationLifecycleResult.Conflict(envelope, facts, request, state: null, "lifecycle_error");
                }
                else
                {
                    UnknownApplicationResult(envelope, facts, request.Action, "transport", code);
                }
                return;
            }

            data["spatial_analyzer_state"] = ProtocolJson.ToNode(error.State);
            data["state_source"] = "lifecycle_error";
            ApplicationLifecycleResult.ApplyError(envelope, facts, request, failure.StatusCode, error, foreign);
        }

        if (envelope.Outcome != BridgeOutcome.LifecycleContinuing)
        {
            await RefreshLifecycleAsync(envelope, data, lifecycle, connection, identityFailure: null, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static void ApplyApplicationOk(BridgeEnvelope envelope, JsonObject data, JsonObject facts,
        ApplicationLifecycleRequest request, LifecycleResponse<SpatialAnalyzerLifecycleState> response)
    {
        data["state_source"] = "response";
        if (response.State is not { } state || !LifecycleStates.ApplicationEvidenceUnderstood(state))
        {
            ApplicationLifecycleResult.Conflict(envelope, facts, request, state: null, "response");
            return;
        }

        data["spatial_analyzer_state"] = ProtocolJson.ToNode(state);
        if (!ApplicationLifecycleResult.ResponseReached(request, state) ||
            ApplicationLifecycleResult.HasApplicationError(response.Trailers) ||
            ApplicationLifecycleResult.HasForeignError(response.Trailers))
        {
            ApplicationLifecycleResult.Conflict(envelope, facts, request, state, "response");
            return;
        }

        facts["acceptance"] = "accepted";
        facts["completion"] = "ended";
        facts["effect"] = "reached";
        facts["evidence"] = "response";
    }

    internal static void UnknownApplicationResult(BridgeEnvelope envelope, JsonObject facts,
        ApplicationLifecycleAction action, string source, string code, string? evidence = null)
    {
        LifecycleResult.Unknown(envelope, facts, source, code, evidence);
        if (action == ApplicationLifecycleAction.Close)
        {
            envelope.Guidance.Add("Do not send Close again on the strength of a state read alone.");
        }
    }
}
