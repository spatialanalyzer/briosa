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
            () => lifecycle.ReadSdkAsync(cancellationToken), LifecycleStates.Understood).ConfigureAwait(false);
        if (sdk is null)
        {
            return envelope;
        }

        data["sdk_state"] = ProtocolJson.ToNode(sdk);
        data["state_source"] = "read";

        var application = await ReadLifecycleStateAsync(envelope, LifecycleTransport.ApplicationStateMethod,
            () => lifecycle.ReadApplicationAsync(info, cancellationToken),
            allowed.Contains(BridgeGrants.ApplicationLifecycle)
                ? LifecycleStates.ApplicationEvidenceUnderstood
                : LifecycleStates.Understood).ConfigureAwait(false);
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
        ["server_info_read"] = null
    };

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

    private static async Task<T?> ReadLifecycleStateAsync<T>(BridgeEnvelope envelope, string method,
        Func<Task<T?>> read, Func<T, bool> understood) where T : class, IMessage
    {
        T? state;
        try
        {
            state = await read().ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            envelope.Transport = LifecycleTransport.Describe(method, exception.StatusCode);
            envelope.Outcome = BridgeOutcome.ServerUnreachable;
            envelope.Failure = Failure("transport", "lifecycle-read-failed");
            envelope.Guidance.Add("Read the lifecycle state again when the Briosa server is reachable.");
            return null;
        }

        envelope.Transport = LifecycleTransport.Describe(method, StatusCode.OK);
        if (state is null || !understood(state))
        {
            envelope.Outcome = BridgeOutcome.RejectedLocally;
            envelope.Failure = Failure("cli", "lifecycle-state-not-understood");
            return null;
        }

        return state;
    }
}
