using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Engine;

internal sealed class LifecycleTransport(BriosaConnection connection)
{
    private const string SdkService = "/briosa.SpatialAnalyzerSdkLifecycle/";
    public const string SdkStateMethod = SdkService + "GetSpatialAnalyzerSdkState";
    public const string ApplicationStateMethod = "/briosa.SpatialAnalyzerLifecycle/GetSpatialAnalyzerState";

    private readonly SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient _sdk = new(connection.Invoker);
    private readonly SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient _application = new(connection.Invoker);

    public async Task<SpatialAnalyzerSdkLifecycleState?> ReadSdkAsync(CancellationToken cancellationToken)
    {
        using var call = _sdk.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest(),
            deadline: DateTime.UtcNow.Add(BridgeContract.DiscoveryDeadline), cancellationToken: cancellationToken);
        return (await call.ResponseAsync.ConfigureAwait(false)).State;
    }

    public async Task<SpatialAnalyzerLifecycleState?> ReadApplicationAsync(GetServerInfoResponse info,
        CancellationToken cancellationToken)
    {
        using var call = _application.GetSpatialAnalyzerStateAsync(new GetSpatialAnalyzerStateRequest(),
            deadline: DateTime.UtcNow.AddMilliseconds(ApplicationBound(info.LifecycleBounds) + 10_000L),
            cancellationToken: cancellationToken);
        return (await call.ResponseAsync.ConfigureAwait(false)).State;
    }

    internal static long ApplicationBound(LifecycleBounds? bounds) =>
        Math.Max(UseBound(bounds?.LaunchSpatialAnalyzerMilliseconds, 30_000),
            UseBound(bounds?.CloseOwnedSpatialAnalyzerMilliseconds, 30_000));

    internal static long UseBound(uint? bound, int fallback) => bound is > 0 ? bound.Value : fallback;

    public static JsonObject Describe(string method, StatusCode status) => new()
    {
        ["method"] = method,
        ["status"] = ProtocolJson.StatusName(status)
    };
}

internal static class LifecycleStates
{
    public static bool Understood(SpatialAnalyzerSdkLifecycleState state) =>
        state.StateRevision > 0 && state.SdkState != SpatialAnalyzerSdkState.Unspecified &&
        Enum.IsDefined(state.SdkState) && Enum.IsDefined(state.ConnectionState) &&
        Enum.IsDefined(state.ExecutionReadinessState) && Enum.IsDefined(state.RecoveryState) &&
        (!state.HasSdkGeneration || state.SdkGeneration > 0) &&
        (!state.HasApplicationGeneration || state.ApplicationGeneration > 0) &&
        (state.LastIncident is not { } incident ||
            (incident.SdkGeneration > 0 && Enum.IsDefined(incident.TerminationKind) &&
                (!incident.HasExecutionDisposition || Enum.IsDefined(incident.ExecutionDisposition))));

    public static bool Understood(SpatialAnalyzerLifecycleState state) =>
        state.StateRevision > 0 && state.ApplicationState != SpatialAnalyzerApplicationState.Unspecified &&
        Enum.IsDefined(state.ApplicationState) && Enum.IsDefined(state.Ownership) &&
        (!state.HasApplicationGeneration || state.ApplicationGeneration > 0);
}
