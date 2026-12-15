using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;

namespace Briosa.Cli.Engine;

internal sealed partial class BridgeEngine
{
    public async Task<BridgeEnvelope> LifecycleStatusAsync(IReadOnlyList<string> allowed,
        CancellationToken cancellationToken)
    {
        var envelope = new BridgeEnvelope("lifecycle status", BridgeOutcome.Succeeded);
        var data = CreateLifecycleData(allowed);
        envelope.Data = data;
        using var lease = Connect();
        var connection = lease.Connection;
        var info = await VerifyLifecycleServerAsync(envelope, data, connection, cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            return envelope;
        }

        var lifecycle = new LifecycleTransport(connection);
        var sdk = await ReadLifecycleStateAsync(envelope, LifecycleTransport.SdkStateMethod,
            () => lifecycle.ReadSdkAsync(cancellationToken), LifecycleStates.Understood, beforeChange: false,
            cancellationToken).ConfigureAwait(false);
        if (sdk is null)
        {
            return envelope;
        }

        data["sdk_state"] = ProtocolJson.ToNode(sdk);
        data["state_source"] = "read";

        var application = await ReadLifecycleStateAsync(envelope, LifecycleTransport.ApplicationStateMethod,
            () => lifecycle.ReadApplicationAsync(info, cancellationToken), LifecycleStates.ApplicationEvidenceUnderstood,
            beforeChange: false, cancellationToken).ConfigureAwait(false);
        if (application is not null)
        {
            data["spatial_analyzer_state"] = ProtocolJson.ToNode(application);
            if (sdk.ConnectionState == SpatialAnalyzerConnectionState.Connected &&
                application.ApplicationState is SpatialAnalyzerApplicationState.NotRunning or SpatialAnalyzerApplicationState.Exited)
            {
                envelope.Warn("sdk-connected-application-not-running",
                    "The SDK reports a connection, and the server observes that SpatialAnalyzer is no longer running.");
            }
        }

        return envelope;
    }

    internal static JsonObject CreateLifecycleData(IReadOnlyList<string> allowed, string? rpc = null) => new()
    {
        ["lifecycle_version"] = 1,
        ["allowed"] = new JsonArray(allowed.Select(value => (JsonNode)value).ToArray()),
        ["request"] = rpc is null ? null : LifecycleResult.CreateRequest(rpc),
        ["sdk_state"] = null,
        ["spatial_analyzer_state"] = null,
        ["state_source"] = null,
        ["server_info"] = null,
        ["server_info_read"] = null,
        [LifecycleRequestTimings.Member] = new JsonArray()
    };

    // The same check as every other command, before any lifecycle read or change. A
    // server this build does not work with gets nothing after the first discovery read,
    // with or without a lifecycle grant.
    private static async Task<GetServerInfoResponse?> VerifyLifecycleServerAsync(BridgeEnvelope envelope, JsonObject data,
        BriosaConnection connection, CancellationToken cancellationToken)
    {
        var assessment = await AttachAsync(envelope, connection, cancellationToken, info =>
        {
            data["server_info"] = ProtocolJson.ToNode(info);
            data["server_info_read"] = "before_request";
        }).ConfigureAwait(false);
        if (assessment is null)
        {
            return null;
        }

        return await ListAsync(envelope, connection, includeDenied: false, cancellationToken).ConfigureAwait(false) is null
            ? null
            : assessment.Info;
    }

    // A read that fails after the caller cancelled is a cancellation before any change was
    // sent, whatever status the client reported for it. Before a change it is reported as
    // the command's other pre-send cancellations are; for lifecycle status, as a cancelled
    // discovery read is. transport keeps the status the client observed.
    private static async Task<T?> ReadLifecycleStateAsync<T>(BridgeEnvelope envelope, string method,
        Func<Task<LifecycleResponse<T>>> read, Func<T, bool> understood, bool beforeChange,
        CancellationToken cancellationToken) where T : class, IMessage
    {
        T? state;
        try
        {
            state = LifecycleStates.ReadEvidence(await read().ConfigureAwait(false), understood);
        }
        catch (RpcException exception)
        {
            envelope.Transport = LifecycleTransport.Describe(method, exception.StatusCode);
            if (cancellationToken.IsCancellationRequested)
            {
                if (beforeChange)
                {
                    CancelLifecycleBeforeSend(envelope);
                }
                else
                {
                    RejectLocally(envelope, "client-cancelled-before-send");
                }

                return null;
            }

            envelope.Outcome = BridgeOutcome.ServerUnreachable;
            envelope.Failure = Failure("transport", "lifecycle-read-failed");
            envelope.Guidance.Add("Read the lifecycle state again when the Briosa server is reachable.");
            return null;
        }

        envelope.Transport = LifecycleTransport.Describe(method, StatusCode.OK);
        if (state is null)
        {
            envelope.Outcome = BridgeOutcome.RejectedLocally;
            envelope.Failure = Failure("cli", "lifecycle-state-not-understood");
            return null;
        }

        return state;
    }
}
