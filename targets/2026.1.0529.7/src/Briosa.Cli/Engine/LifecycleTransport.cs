using System.Text.Json.Nodes;
using Grpc.Core;

namespace Briosa.Cli.Engine;

internal sealed class LifecycleTransport(BriosaConnection connection)
{
    private const string SdkService = "/briosa.SpatialAnalyzerSdkLifecycle/";
    private const string ApplicationService = "/briosa.SpatialAnalyzerLifecycle/";
    public const string SdkStateMethod = SdkService + "GetSpatialAnalyzerSdkState";
    public const string ApplicationStateMethod = ApplicationService + "GetSpatialAnalyzerState";

    private readonly SpatialAnalyzerSdkLifecycle.SpatialAnalyzerSdkLifecycleClient _sdk = new(connection.Invoker);
    private readonly SpatialAnalyzerLifecycle.SpatialAnalyzerLifecycleClient _application = new(connection.Invoker);

    public Task<LifecycleResponse<SpatialAnalyzerSdkLifecycleState>> ReadSdkAsync(CancellationToken cancellationToken) =>
        ReadAsync(_sdk.GetSpatialAnalyzerSdkStateAsync(new GetSpatialAnalyzerSdkStateRequest(),
            deadline: DateTime.UtcNow.Add(BridgeContract.DiscoveryDeadline), cancellationToken: cancellationToken),
            reply => reply.State);

    public Task<LifecycleResponse<SpatialAnalyzerLifecycleState>> ReadApplicationAsync(GetServerInfoResponse info,
        CancellationToken cancellationToken) =>
        ReadAsync(_application.GetSpatialAnalyzerStateAsync(new GetSpatialAnalyzerStateRequest(),
            deadline: DateTime.UtcNow.AddMilliseconds(ApplicationBound(info.LifecycleBounds) + 10_000L),
            cancellationToken: cancellationToken), reply => reply.State);

    public static string ChangingMethod(SdkLifecycleAction action) => SdkService + SdkLifecycleActions.Rpc(action);

    public static string ChangingMethod(ApplicationLifecycleAction action) =>
        ApplicationService + ApplicationLifecycleActions.Rpc(action);

    public static long DeadlineMilliseconds(ApplicationLifecycleRequest request, LifecycleBounds? bounds) =>
        request.Deadline is { } deadline
            ? checked((long)deadline.TotalMilliseconds)
            : UseBound(request.Action switch
            {
                ApplicationLifecycleAction.Launch => bounds?.LaunchSpatialAnalyzerMilliseconds,
                ApplicationLifecycleAction.Close => bounds?.CloseOwnedSpatialAnalyzerMilliseconds,
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            }, 30_000) + 10_000L;

    public static long DeadlineMilliseconds(LifecycleRequest request, LifecycleBounds? bounds) =>
        request.Deadline is { } deadline
            ? checked((long)deadline.TotalMilliseconds)
            : request.Action switch
            {
                SdkLifecycleAction.Start => UseBound(bounds?.StartSdkMilliseconds, 45_000) + 10_000L,
                SdkLifecycleAction.Connect or SdkLifecycleAction.Reconnect =>
                    UseBound(bounds?.ConnectSpatialAnalyzerMilliseconds, 60_000) + ApplicationBound(bounds) + 10_000L,
                SdkLifecycleAction.Recover => UseBound(bounds?.RecoverSdkMilliseconds, 55_000) + 10_000L,
                SdkLifecycleAction.Stop => UseBound(bounds?.StopSdkMilliseconds, 15_000) + 40_000L,
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };

    public Task<LifecycleResponse<SpatialAnalyzerSdkLifecycleState>> ChangeAsync(LifecycleRequest request, DateTime deadline,
        CancellationToken cancellationToken)
    {
        var generation = request.ExpectedGeneration;
        return request.Action switch
        {
            SdkLifecycleAction.Start => ReadAsync(_sdk.StartSpatialAnalyzerSdkAsync(
                new StartSpatialAnalyzerSdkRequest(), deadline: deadline, cancellationToken: cancellationToken),
                reply => reply.State),
            SdkLifecycleAction.Connect => ReadAsync(_sdk.ConnectToSpatialAnalyzerAsync(
                new ConnectToSpatialAnalyzerRequest { ExpectedSdkGeneration = generation },
                deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
            SdkLifecycleAction.Reconnect => ReadAsync(_sdk.ReconnectToSpatialAnalyzerAsync(
                new ReconnectToSpatialAnalyzerRequest { ExpectedSdkGeneration = generation },
                deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
            SdkLifecycleAction.Recover => ReadAsync(_sdk.RecoverSpatialAnalyzerSdkAsync(
                new RecoverSpatialAnalyzerSdkRequest
                {
                    ExpectedSdkGeneration = generation,
                    Mode = SpatialAnalyzerSdkRecoveryMode.ReplaceWithoutReplay
                }, deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
            SdkLifecycleAction.Stop => ReadAsync(_sdk.StopSpatialAnalyzerSdkAsync(
                new StopSpatialAnalyzerSdkRequest { ExpectedSdkGeneration = generation },
                deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };
    }

    public Task<LifecycleResponse<SpatialAnalyzerLifecycleState>> ChangeAsync(ApplicationLifecycleRequest request,
        DateTime deadline, CancellationToken cancellationToken) => request.Action switch
    {
        ApplicationLifecycleAction.Launch => ReadAsync(_application.LaunchSpatialAnalyzerAsync(
            new LaunchSpatialAnalyzerRequest { StartMinimized = request.StartMinimized },
            deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
        ApplicationLifecycleAction.Close => ReadAsync(_application.CloseOwnedSpatialAnalyzerAsync(
            new CloseOwnedSpatialAnalyzerRequest { ExpectedApplicationGeneration = request.ExpectedGeneration },
            deadline: deadline, cancellationToken: cancellationToken), reply => reply.State),
        _ => throw new ArgumentOutOfRangeException(nameof(request))
    };

    private static async Task<LifecycleResponse<TState>> ReadAsync<T, TState>(AsyncUnaryCall<T> call,
        Func<T, TState?> state) where TState : class
    {
        using (call)
        {
            var response = await call.ResponseAsync.ConfigureAwait(false);
            return new LifecycleResponse<TState>(state(response), call.GetTrailers());
        }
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

internal sealed record LifecycleResponse<TState>(TState? State, Metadata Trailers);

internal static class LifecycleStates
{
    public static bool HasErrorTrailer(Metadata trailers, string? except = null) => trailers.Any(entry =>
        !string.Equals(entry.Key, except, StringComparison.OrdinalIgnoreCase) &&
        (string.Equals(entry.Key, ApplicationLifecycleResult.ErrorTrailer, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Key, SdkLifecycleResult.ErrorTrailer, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(entry.Key, BridgeContract.OperationErrorTrailer, StringComparison.OrdinalIgnoreCase)));

    public static TState? ReadEvidence<TState>(LifecycleResponse<TState> reply, Func<TState, bool> understood)
        where TState : class =>
        HasErrorTrailer(reply.Trailers) ? null : Observed(reply.State, understood);

    public static TState? Observed<TState>(TState? state, Func<TState, bool> understood) where TState : class =>
        state is not null && understood(state) ? state : null;

    public static bool Understood(SpatialAnalyzerSdkLifecycleState state) =>
        state.StateRevision > 0 && state.SdkState != SpatialAnalyzerSdkState.Unspecified &&
        Enum.IsDefined(state.SdkState) &&
        state.ConnectionState != SpatialAnalyzerConnectionState.Unspecified && Enum.IsDefined(state.ConnectionState) &&
        state.ExecutionReadinessState != SpatialAnalyzerExecutionReadinessState.Unspecified &&
        Enum.IsDefined(state.ExecutionReadinessState) &&
        state.RecoveryState != SpatialAnalyzerSdkRecoveryState.Unspecified && Enum.IsDefined(state.RecoveryState) &&
        HasExpectedSdkGeneration(state) && HasConsistentReadiness(state) &&
        (!state.HasApplicationGeneration || state.ApplicationGeneration > 0 && state.HasSdkGeneration &&
            state.ConnectionState == SpatialAnalyzerConnectionState.Connected) &&
        (state.LastIncident is not { } incident ||
            (incident.SdkGeneration > 0 && (!state.HasSdkGeneration || incident.SdkGeneration <= state.SdkGeneration) &&
                incident.TerminationKind != SpatialAnalyzerSdkTerminationKind.Unspecified && Enum.IsDefined(incident.TerminationKind) &&
                (!incident.HasExecutionDisposition || Enum.IsDefined(incident.ExecutionDisposition))));

    private static bool HasConsistentReadiness(SpatialAnalyzerSdkLifecycleState state) =>
        state.SdkState == SpatialAnalyzerSdkState.Ready
            ? state is
            {
                ReadyForMp: true,
                ConnectionState: SpatialAnalyzerConnectionState.Connected,
                ExecutionReadinessState: SpatialAnalyzerExecutionReadinessState.ExecutionReady,
                RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired
            }
            : !state.ReadyForMp;

    // Hosting can publish STOPPING from the initial snapshot before any worker has started.
    private static bool HasExpectedSdkGeneration(SpatialAnalyzerSdkLifecycleState state) =>
        state.HasSdkGeneration
            ? state.SdkGeneration > 0 && state.SdkState != SpatialAnalyzerSdkState.Stopped
            : state.SdkState == SpatialAnalyzerSdkState.Stopped || state is
            {
                SdkState: SpatialAnalyzerSdkState.Stopping,
                ConnectionState: SpatialAnalyzerConnectionState.Disconnected,
                ExecutionReadinessState: SpatialAnalyzerExecutionReadinessState.Unverified,
                ReadyForMp: false,
                RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired,
                HasApplicationGeneration: false,
                LastIncident: null
            };

    public static bool Understood(SpatialAnalyzerLifecycleState state) =>
        state.StateRevision > 0 && state.ApplicationState != SpatialAnalyzerApplicationState.Unspecified &&
        Enum.IsDefined(state.ApplicationState) &&
        state.Ownership != SpatialAnalyzerOwnership.Unspecified && Enum.IsDefined(state.Ownership) &&
        (state.ApplicationState is not (SpatialAnalyzerApplicationState.Starting or SpatialAnalyzerApplicationState.Running
            or SpatialAnalyzerApplicationState.Closing or SpatialAnalyzerApplicationState.Exited) || state.HasApplicationGeneration) &&
        (!state.HasApplicationGeneration || state.ApplicationGeneration > 0);

    public static bool ApplicationEvidenceUnderstood(SpatialAnalyzerLifecycleState state) =>
        Understood(state) && ((state.ApplicationState, state.Ownership, state.DiagnosticCode) switch
        {
            (SpatialAnalyzerApplicationState.NotRunning, SpatialAnalyzerOwnership.None, "spatial-analyzer-not-running")
                or (SpatialAnalyzerApplicationState.Ambiguous, SpatialAnalyzerOwnership.None, "spatial-analyzer-selection-ambiguous")
                or (SpatialAnalyzerApplicationState.Faulted, SpatialAnalyzerOwnership.None, "spatial-analyzer-launch-failed") =>
                !state.HasApplicationGeneration,
            (SpatialAnalyzerApplicationState.Starting, SpatialAnalyzerOwnership.None or SpatialAnalyzerOwnership.ServerLaunched,
                "spatial-analyzer-starting") => true,
            (SpatialAnalyzerApplicationState.Running, SpatialAnalyzerOwnership.External,
                "external-spatial-analyzer-running" or "external-spatial-analyzer-unconfirmed") => true,
            (SpatialAnalyzerApplicationState.Running, SpatialAnalyzerOwnership.ServerLaunched,
                "spatial-analyzer-running" or ApplicationLifecycleResult.CloseAttemptFailed) => true,
            (SpatialAnalyzerApplicationState.Closing, SpatialAnalyzerOwnership.ServerLaunched,
                "spatial-analyzer-closing") => true,
            (SpatialAnalyzerApplicationState.Exited, SpatialAnalyzerOwnership.None, "owned-spatial-analyzer-exited" or
                "external-spatial-analyzer-exited" or "spatial-analyzer-exited-during-startup") => true,
            _ => false
        });
}
