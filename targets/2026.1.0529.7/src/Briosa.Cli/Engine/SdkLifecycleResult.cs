using Google.Protobuf;
using Grpc.Core;
using System.Text.Json.Nodes;
using Action = Briosa.Cli.Engine.SdkLifecycleAction;
using Guidance = Briosa.LifecycleRecoveryGuidance;
using Kind = Briosa.SpatialAnalyzerSdkLifecycleFailureKind;

namespace Briosa.Cli.Engine;

internal static class SdkLifecycleResult
{
    public const string ErrorTrailer = "briosa-spatial-analyzer-sdk-lifecycle-error-bin";
    public const string RequestWithdrawnCode = "sdk-lifecycle-request-withdrawn";
    public const string IdentityNotReadyCode = "runtime-identity-not-ready";
    public const string ReadStateGuidance = "Read lifecycle status before deciding what to do next. Do not resend this request automatically.";

    private enum Evidence
    {
        Unknown,
        Refusal,
        RefusalWithRevision,
        Ended,
        Continuing
    }

    private readonly record struct Key(Action Rpc, StatusCode Status, Kind Kind, Guidance Guidance, string? Code);

    // Mirrors the SDK coordinator, including the fresh-state recheck after a
    // supervisor exception. A null diagnostic leaves the worker's code as data.
    private static readonly Dictionary<Key, Evidence> FailureShapes = BuildFailureShapes();

    private static Dictionary<Key, Evidence> BuildFailureShapes()
    {
        var table = new Dictionary<Key, Evidence>();
        void Add(Action rpc, StatusCode status, Kind kind, Guidance guidance, Evidence evidence, string? code = null) =>
            table.Add(new Key(rpc, status, kind, guidance, code), evidence);

        foreach (var rpc in Enum.GetValues<Action>())
        {
            Add(rpc, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, Evidence.RefusalWithRevision,
                "sdk-lifecycle-transition-in-progress");
            // An accepted transition can return withdrawal if it faults while the caller cancels.
            Add(rpc, StatusCode.Cancelled, Kind.CallerCancelled, Guidance.None, Evidence.Unknown, RequestWithdrawnCode);
            Add(rpc, StatusCode.DeadlineExceeded, Kind.CallerDeadlineExceeded, Guidance.None, Evidence.Unknown,
                RequestWithdrawnCode);
            if (rpc != Action.Stop)
            {
                Add(rpc, StatusCode.Cancelled, Kind.CallerCancelled, Guidance.RefreshState, Evidence.Continuing,
                    "sdk-lifecycle-caller-stopped-waiting");
                Add(rpc, StatusCode.DeadlineExceeded, Kind.CallerDeadlineExceeded, Guidance.RefreshState,
                    Evidence.Continuing, "sdk-lifecycle-caller-stopped-waiting");
            }

            Add(rpc, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, Evidence.Unknown,
                "sdk-lifecycle-state-changed");
            Add(rpc, StatusCode.Unavailable, Kind.SdkNotRunning, Guidance.RetryAfterStateChange, Evidence.Unknown,
                "worker-supervisor-stopping");
            if (rpc != Action.Start)
            {
                Add(rpc, StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState, Evidence.Refusal,
                    "sdk-generation-required");
                Add(rpc, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, Evidence.RefusalWithRevision,
                    "sdk-generation-stale");
            }
        }

        Add(Action.Start, StatusCode.FailedPrecondition, Kind.SdkAlreadyActive, Guidance.RefreshState,
            Evidence.RefusalWithRevision, "sdk-already-active");
        Add(Action.Start, StatusCode.Unavailable, Kind.SdkStartFailed, Guidance.CorrectEnvironment, Evidence.Ended);
        Add(Action.Start, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.RefreshState, Evidence.Ended);

        foreach (var rpc in new[] { Action.Connect, Action.Reconnect })
        {
            Add(rpc, StatusCode.FailedPrecondition, Kind.SdkNotRunning, Guidance.RetryAfterStateChange,
                Evidence.RefusalWithRevision, "sdk-not-running");
            Add(rpc, StatusCode.FailedPrecondition, Kind.SdkRecoveryRequired, Guidance.RecoverSdkWithoutReplay,
                Evidence.RefusalWithRevision, "sdk-recovery-required");
            Add(rpc, StatusCode.NotFound, Kind.ApplicationNotFound, Guidance.RetryAfterStateChange, Evidence.Refusal,
                "spatial-analyzer-application-not-found");
            Add(rpc, StatusCode.FailedPrecondition, Kind.IdentityMismatch, Guidance.CorrectEnvironment,
                Evidence.RefusalWithRevision, "activated-sdk-version-mismatch");
            Add(rpc, StatusCode.FailedPrecondition, Kind.IdentityMismatch, Guidance.CorrectEnvironment, Evidence.Ended,
                IdentityNotReadyCode);
            Add(rpc, StatusCode.FailedPrecondition, Kind.OperatorActionRequired, Guidance.OperatorActionRequired,
                Evidence.Ended);
            Add(rpc, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.OperatorActionRequired, Evidence.Ended);
            foreach (var guidance in new[] { Guidance.RetryAfterStateChange, Guidance.RecoverSdkWithoutReplay })
            {
                Add(rpc, StatusCode.Unavailable, Kind.SdkConnectionFailed, guidance, Evidence.Ended);
                Add(rpc, StatusCode.DeadlineExceeded, Kind.Timeout, guidance, Evidence.Ended);
            }
        }

        Add(Action.Connect, StatusCode.FailedPrecondition, Kind.SdkAlreadyConnected, Guidance.RefreshState,
            Evidence.RefusalWithRevision, "sdk-already-connected");
        Add(Action.Reconnect, StatusCode.FailedPrecondition, Kind.SdkAlreadyConnected, Guidance.StopSdkFirst,
            Evidence.RefusalWithRevision, "sdk-already-connected");
        Add(Action.Reconnect, StatusCode.FailedPrecondition, Kind.ReconnectNotRequired, Guidance.None,
            Evidence.RefusalWithRevision, "sdk-reconnect-not-required");
        Add(Action.Reconnect, StatusCode.FailedPrecondition, Kind.IdentityMismatch, Guidance.StopSdkFirst,
            Evidence.RefusalWithRevision, IdentityNotReadyCode);

        Add(Action.Recover, StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState, Evidence.Refusal,
            "sdk-recovery-mode-invalid");
        Add(Action.Recover, StatusCode.FailedPrecondition, Kind.RecoveryNotRequired, Guidance.None,
            Evidence.RefusalWithRevision, "sdk-recovery-not-required");
        Add(Action.Recover, StatusCode.Unavailable, Kind.SdkRecoveryFailed, Guidance.CorrectEnvironment, Evidence.Ended);
        Add(Action.Recover, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.RefreshState, Evidence.Ended);

        Add(Action.Stop, StatusCode.FailedPrecondition, Kind.SdkNotRunning, Guidance.None,
            Evidence.RefusalWithRevision, "sdk-not-running");
        Add(Action.Stop, StatusCode.Unavailable, Kind.SdkStopFailed, Guidance.RefreshState, Evidence.Ended);
        Add(Action.Stop, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.RefreshState, Evidence.Ended);
        return table;
    }

    public static JsonObject CreateRequest(SdkLifecycleAction action) => new()
    {
        ["rpc"] = SdkLifecycleActions.Rpc(action),
        ["request_sent"] = false,
        ["acceptance"] = "not_accepted",
        ["completion"] = null,
        ["effect"] = null,
        ["evidence"] = "cli",
        ["failure_kind"] = null,
        ["recovery_guidance"] = null,
        ["deadline_milliseconds"] = null
    };

    public static (SpatialAnalyzerSdkLifecycleError? Error, bool Malformed) ReadError(Metadata trailers,
        SdkLifecycleAction action)
    {
        var entries = trailers.Where(entry => string.Equals(entry.Key, ErrorTrailer,
            StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length == 0)
        {
            return (null, false);
        }

        if (entries.Length != 1 || !entries[0].IsBinary)
        {
            return (null, true);
        }

        try
        {
            var error = SpatialAnalyzerSdkLifecycleError.Parser.ParseFrom(entries[0].ValueBytes);
            return error.Rpc == SdkLifecycleActions.Rpc(action) && error.DiagnosticCode.Length > 0 &&
                error.Kind != Kind.Unspecified && error.RecoveryGuidance != Guidance.Unspecified &&
                error.State is not null && LifecycleStates.Understood(error.State)
                ? (error, false)
                : (null, true);
        }
        catch (InvalidProtocolBufferException)
        {
            return (null, true);
        }
    }

    public static bool Reached(LifecycleRequest request, SpatialAnalyzerSdkLifecycleState state) =>
        request.Action switch
        {
            Action.Start => IsRunning(state),
            Action.Recover => request.ExpectedGeneration > 0 && IsRunning(state) &&
                state.SdkGeneration > request.ExpectedGeneration,
            Action.Connect or Action.Reconnect => request.ExpectedGeneration > 0 &&
                state.SdkGeneration == request.ExpectedGeneration && IsMpReady(state),
            Action.Stop => state is
            {
                SdkState: SpatialAnalyzerSdkState.Stopped,
                HasSdkGeneration: false,
                HasApplicationGeneration: false,
                ConnectionState: SpatialAnalyzerConnectionState.Disconnected,
                ExecutionReadinessState: SpatialAnalyzerExecutionReadinessState.Unverified,
                ReadyForMp: false,
                RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired
            },
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };

    private static bool IsRunning(SpatialAnalyzerSdkLifecycleState state) =>
        state.SdkGeneration > 0 && (IsMpReady(state) || IsRunningWithoutAdmission(state));

    // A rejected ConnectEx can leave the worker running with a faulted connection.
    // A verified connection can also be published before its admission queue opens.
    private static bool IsRunningWithoutAdmission(SpatialAnalyzerSdkLifecycleState state) =>
        state is
        {
            SdkState: SpatialAnalyzerSdkState.Running,
            ReadyForMp: false,
            RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired
        } && (state.ConnectionState, state.ExecutionReadinessState) switch
        {
            (SpatialAnalyzerConnectionState.Disconnected or SpatialAnalyzerConnectionState.Faulted,
                SpatialAnalyzerExecutionReadinessState.Unverified) => !state.HasApplicationGeneration,
            (SpatialAnalyzerConnectionState.Connected,
                SpatialAnalyzerExecutionReadinessState.Unverified or SpatialAnalyzerExecutionReadinessState.ExecutionReady) => true,
            _ => false
        };

    private static bool IsMpReady(SpatialAnalyzerSdkLifecycleState state) => state is
    {
        SdkState: SpatialAnalyzerSdkState.Ready,
        ConnectionState: SpatialAnalyzerConnectionState.Connected,
        ExecutionReadinessState: SpatialAnalyzerExecutionReadinessState.ExecutionReady,
        ReadyForMp: true,
        RecoveryState: SpatialAnalyzerSdkRecoveryState.NotRequired
    };

    public static void ApplyError(BridgeEnvelope envelope, JsonObject facts, LifecycleRequest request,
        StatusCode status, SpatialAnalyzerSdkLifecycleError error, ulong beforeRevision)
    {
        var key = new Key(request.Action, status, error.Kind, error.RecoveryGuidance, error.DiagnosticCode);
        if (!FailureShapes.TryGetValue(key, out var evidence))
        {
            FailureShapes.TryGetValue(key with { Code = null }, out evidence);
        }

        var refused = evidence == Evidence.Refusal ||
            (evidence == Evidence.RefusalWithRevision && error.State.StateRevision == beforeRevision);
        facts["evidence"] = "lifecycle_error";
        facts["failure_kind"] = ProtocolJson.EnumNode(error.Kind);
        facts["recovery_guidance"] = ProtocolJson.EnumNode(error.RecoveryGuidance);
        facts["effect"] = Reached(request, error.State) ? "reached" : "not_reached";
        envelope.Failure = BridgeEngine.Failure("server", error.DiagnosticCode);

        if (refused)
        {
            facts["acceptance"] = "not_accepted";
            facts["completion"] = null;
            envelope.Outcome = BridgeOutcome.LifecycleRefused;
            envelope.Guidance.Add("Read lifecycle status before choosing another request.");
            return;
        }

        var (acceptance, completion, outcome) = evidence switch
        {
            Evidence.Ended => ("accepted", "ended", BridgeOutcome.LifecycleFailed),
            Evidence.Continuing => ("accepted", "continuing", BridgeOutcome.LifecycleContinuing),
            _ => ("unknown", "unknown", BridgeOutcome.LifecycleOutcomeUnknown)
        };
        facts["acceptance"] = acceptance;
        facts["completion"] = completion;
        envelope.Outcome = outcome;
        envelope.Guidance.Add(ReadStateGuidance);
    }

    public static void Unknown(BridgeEnvelope envelope, JsonObject facts, string source, string code,
        string? evidence = null)
    {
        envelope.Outcome = BridgeOutcome.LifecycleOutcomeUnknown;
        envelope.Failure = BridgeEngine.Failure(source, code);
        facts["acceptance"] = "unknown";
        facts["completion"] = "unknown";
        facts["effect"] = "unknown";
        facts["evidence"] = evidence;
        facts["failure_kind"] = null;
        facts["recovery_guidance"] = null;
        envelope.Guidance.Clear();
        envelope.Guidance.Add(ReadStateGuidance);
    }
}
