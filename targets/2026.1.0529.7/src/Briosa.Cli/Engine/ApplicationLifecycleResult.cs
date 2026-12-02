using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;
using Action = Briosa.Cli.Engine.ApplicationLifecycleAction;
using Guidance = Briosa.LifecycleRecoveryGuidance;
using Kind = Briosa.SpatialAnalyzerLifecycleFailureKind;
using State = Briosa.SpatialAnalyzerApplicationState;

namespace Briosa.Cli.Engine;

internal static class ApplicationLifecycleResult
{
    public const string ErrorTrailer = "briosa-spatial-analyzer-lifecycle-error-bin";
    private const string Withdrawal = "application-lifecycle-request-withdrawn";
    private const string Detached = "application-lifecycle-caller-stopped-waiting";
    private const string Busy = "application-lifecycle-transition-in-progress";
    private const string StartupTimeout = "spatial-analyzer-startup-timeout";
    private const string ShutdownTimeout = "spatial-analyzer-shutdown-timeout";
    internal const string CloseAttemptFailed = "spatial-analyzer-close-not-accepted";

    private enum Evidence
    {
        Unknown,
        Refused,
        Failed,
        Continuing,
        StartupBound,
        ShutdownBound
    }

    private readonly record struct Key(Action Rpc, StatusCode Status, Kind Kind, Guidance Guidance, string? Code);

    // The application coordinator has no post-dispatch recheck that can emit the
    // precondition failures. Each classification requires the full server tuple.
    private static readonly Dictionary<Key, Evidence> FailureShapes = new()
    {
        [new(Action.Launch, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, Busy)] = Evidence.Refused,
        [new(Action.Close, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState, Busy)] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.StopSdkFirst,
            "sdk-state-prevents-spatial-analyzer-launch")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.RefreshState,
            "spatial-analyzer-already-running")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.ApplicationAmbiguous, Guidance.RefreshState,
            "spatial-analyzer-already-running")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState,
            "spatial-analyzer-job-file-invalid")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.NotFound, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-job-file-not-found")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState,
            "spatial-analyzer-instrument-name-invalid")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-installation-not-found")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-installation-ambiguous")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-executable-invalid")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.FailedPrecondition, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-file-version-mismatch")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.NotFound, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-installation-not-found")] = Evidence.Refused,
        [new(Action.Launch, StatusCode.Unavailable, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-launch-failed")] = Evidence.Failed,
        [new(Action.Launch, StatusCode.Unavailable, Kind.LaunchFailed, Guidance.CorrectEnvironment,
            "spatial-analyzer-exited-during-startup")] = Evidence.Failed,
        [new(Action.Launch, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.RefreshState, null)] = Evidence.StartupBound,
        // An independent startup timer fault can surface through the caller-cancellation catch after start.
        [new(Action.Launch, StatusCode.Cancelled, Kind.CallerCancelled, Guidance.None, Withdrawal)] = Evidence.Unknown,
        [new(Action.Launch, StatusCode.DeadlineExceeded, Kind.CallerDeadlineExceeded, Guidance.None, Withdrawal)] =
            Evidence.Unknown,
        [new(Action.Launch, StatusCode.Cancelled, Kind.CallerCancelled, Guidance.RefreshState, Detached)] =
            Evidence.Continuing,
        [new(Action.Launch, StatusCode.DeadlineExceeded, Kind.CallerDeadlineExceeded, Guidance.RefreshState, Detached)] =
            Evidence.Continuing,
        [new(Action.Close, StatusCode.InvalidArgument, Kind.Validation, Guidance.RefreshState,
            "application-generation-required")] = Evidence.Refused,
        [new(Action.Close, StatusCode.Aborted, Kind.StateConflict, Guidance.RefreshState,
            "application-generation-stale")] = Evidence.Refused,
        [new(Action.Close, StatusCode.FailedPrecondition, Kind.NotOwned, Guidance.None,
            "spatial-analyzer-not-owned")] = Evidence.Refused,
        [new(Action.Close, StatusCode.FailedPrecondition, Kind.SdkNotStopped, Guidance.StopSdkFirst,
            "sdk-must-be-stopped-first")] = Evidence.Refused,
        [new(Action.Close, StatusCode.FailedPrecondition, Kind.StateConflict, Guidance.RefreshState, CloseAttemptFailed)] =
            Evidence.Failed,
        [new(Action.Close, StatusCode.DeadlineExceeded, Kind.Timeout, Guidance.RefreshState, null)] = Evidence.ShutdownBound
    };

    public static bool HasForeignError(Metadata trailers) => trailers.Any(entry =>
        string.Equals(entry.Key, SdkLifecycleResult.ErrorTrailer, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(entry.Key, BridgeContract.OperationErrorTrailer, StringComparison.OrdinalIgnoreCase));

    public static bool HasApplicationError(Metadata trailers) => trailers.Any(entry =>
        string.Equals(entry.Key, ErrorTrailer, StringComparison.OrdinalIgnoreCase));

    public static (SpatialAnalyzerLifecycleError? Error, bool Malformed) ReadError(Metadata trailers, Action action)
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
            var error = SpatialAnalyzerLifecycleError.Parser.ParseFrom(entries[0].ValueBytes);
            return error.Rpc == ApplicationLifecycleActions.Rpc(action) && !string.IsNullOrWhiteSpace(error.DiagnosticCode) &&
                error.Kind != Kind.Unspecified && error.RecoveryGuidance != Guidance.Unspecified &&
                error.State is not null && LifecycleStates.ApplicationEvidenceUnderstood(error.State)
                ? (error, false)
                : (null, true);
        }
        catch (InvalidProtocolBufferException)
        {
            return (null, true);
        }
    }

    public static bool Reached(ApplicationLifecycleRequest request, SpatialAnalyzerLifecycleState state) =>
        request.Action switch
        {
            Action.Launch => IsOwned(state, SpatialAnalyzerApplicationState.Running),
            Action.Close => state.ApplicationState == SpatialAnalyzerApplicationState.NotRunning ||
                ExitedForRequest(request, state),
            _ => throw new ArgumentOutOfRangeException(nameof(request))
        };

    public static bool ResponseReached(ApplicationLifecycleRequest request, SpatialAnalyzerLifecycleState state) =>
        Reached(request, state) && (state.ApplicationState switch
        {
            SpatialAnalyzerApplicationState.Running => state.DiagnosticCode == "spatial-analyzer-running",
            SpatialAnalyzerApplicationState.NotRunning => state.DiagnosticCode == "spatial-analyzer-not-running",
            SpatialAnalyzerApplicationState.Exited => state.DiagnosticCode is "owned-spatial-analyzer-exited" or
                "external-spatial-analyzer-exited" or "spatial-analyzer-exited-during-startup",
            _ => false
        });

    public static void ApplyError(BridgeEnvelope envelope, JsonObject facts, ApplicationLifecycleRequest request,
        StatusCode status, SpatialAnalyzerLifecycleError error, bool hasForeignError = false)
    {
        var key = new Key(request.Action, status, error.Kind, error.RecoveryGuidance, error.DiagnosticCode);
        var exact = FailureShapes.TryGetValue(key, out var evidence);
        var timeout = !exact && FailureShapes.TryGetValue(key with { Code = null }, out evidence);
        if (hasForeignError || (exact || timeout) && !Correlates(request, key, evidence, error.State) ||
            !exact && KnownDiagnostic(error.DiagnosticCode) && !timeout)
        {
            Conflict(envelope, facts, request, error.State, "lifecycle_error");
            return;
        }

        var shutdownPending = evidence == Evidence.ShutdownBound && !ExitedForRequest(request, error.State);
        facts["evidence"] = "lifecycle_error";
        facts["failure_kind"] = ProtocolJson.EnumNode(error.Kind);
        facts["recovery_guidance"] = ProtocolJson.EnumNode(error.RecoveryGuidance);
        facts["effect"] = shutdownPending ? "unknown" : Reached(request, error.State) ? "reached" : "not_reached";
        envelope.Failure = BridgeEngine.Failure("server", error.DiagnosticCode);

        var (acceptance, completion, outcome) = evidence switch
        {
            Evidence.Refused => ("not_accepted", null, BridgeOutcome.LifecycleRefused),
            Evidence.Failed => ("accepted", "ended", BridgeOutcome.LifecycleFailed),
            Evidence.ShutdownBound when !shutdownPending => ("accepted", "ended", BridgeOutcome.LifecycleFailed),
            Evidence.StartupBound or Evidence.ShutdownBound =>
                ("accepted", "server_stopped_waiting", BridgeOutcome.LifecycleContinuing),
            Evidence.Continuing => ("accepted", "continuing", BridgeOutcome.LifecycleContinuing),
            _ => ("unknown", "unknown", BridgeOutcome.LifecycleOutcomeUnknown)
        };
        facts["acceptance"] = acceptance;
        facts["completion"] = completion;
        envelope.Outcome = outcome;
        AddGuidance(envelope, request, key, evidence, shutdownPending);
    }

    public static void Conflict(BridgeEnvelope envelope, JsonObject facts, ApplicationLifecycleRequest request,
        SpatialAnalyzerLifecycleState? state, string source)
    {
        BridgeEngine.UnknownApplicationResult(envelope, facts, request.Action, "cli", "lifecycle-evidence-conflict", source);
        if (state is not null)
        {
            facts["effect"] = Reached(request, state) ? "reached" : "not_reached";
        }
    }

    private static bool KnownDiagnostic(string code) =>
        code is StartupTimeout or ShutdownTimeout || FailureShapes.Keys.Any(candidate => candidate.Code == code);

    private static bool Correlates(ApplicationLifecycleRequest request, Key key, Evidence evidence,
        SpatialAnalyzerLifecycleState state)
    {
        if (evidence == Evidence.StartupBound)
        {
            return BoundDiagnosticMatches(key.Code!, StartupTimeout) && IsOwned(state, State.Starting);
        }

        if (evidence == Evidence.ShutdownBound)
        {
            return BoundDiagnosticMatches(key.Code!, ShutdownTimeout) && request.ExpectedGeneration > 0;
        }

        var hasExpectedGeneration = state.HasApplicationGeneration &&
            state.ApplicationGeneration == request.ExpectedGeneration;
        var owned = state.Ownership == SpatialAnalyzerOwnership.ServerLaunched;
        var launchable = state.ApplicationState is State.NotRunning or State.Exited or State.Faulted;
        return key.Code switch
        {
            // Busy and caller-interruption replies can race the observations or a
            // different transition. They have no fixed application snapshot.
            Busy or Withdrawal or Detached => true,
            "sdk-state-prevents-spatial-analyzer-launch" => state.ApplicationState != State.Starting || owned,
            "spatial-analyzer-already-running" => key.Kind == Kind.ApplicationAmbiguous
                ? state.ApplicationState == State.Ambiguous
                : state.ApplicationState is State.Running or State.Closing || IsOwned(state, State.Starting),
            // Launch exposes no initial content on either surface.
            "spatial-analyzer-job-file-invalid" or "spatial-analyzer-job-file-not-found" or
                "spatial-analyzer-instrument-name-invalid" => false,
            "spatial-analyzer-installation-not-found" or "spatial-analyzer-installation-ambiguous" or
                "spatial-analyzer-executable-invalid" or "spatial-analyzer-file-version-mismatch" => launchable,
            "spatial-analyzer-launch-failed" => state.ApplicationState == State.Faulted,
            "spatial-analyzer-exited-during-startup" => state.DiagnosticCode == key.Code,
            "application-generation-required" => request.ExpectedGeneration <= 0,
            "application-generation-stale" => request.ExpectedGeneration > 0 && !hasExpectedGeneration &&
                (state.ApplicationState != State.Starting || owned),
            "spatial-analyzer-not-owned" => hasExpectedGeneration && !owned &&
                state.ApplicationState is State.Running or State.Exited,
            "sdk-must-be-stopped-first" => hasExpectedGeneration && owned,
            CloseAttemptFailed => hasExpectedGeneration && state.DiagnosticCode == CloseAttemptFailed,
            _ => false
        };
    }

    private static bool BoundDiagnosticMatches(string code, string expected) =>
        code == expected || !KnownDiagnostic(code);

    private static void AddGuidance(BridgeEnvelope envelope, ApplicationLifecycleRequest request, Key key,
        Evidence evidence, bool shutdownPending)
    {
        if (evidence == Evidence.StartupBound)
        {
            envelope.Guidance.Add("The server stopped waiting at the startup bound. SpatialAnalyzer can keep starting, " +
                "or it may already be ready or have exited.");
        }
        else if (shutdownPending)
        {
            envelope.Guidance.Add("The server's close request returned true. The server stopped waiting without observing exit.");
        }
        else if (evidence == Evidence.Failed && key.Code == CloseAttemptFailed)
        {
            envelope.Guidance.Add("The server's normal close attempt failed.");
        }

        envelope.Guidance.Add(evidence == Evidence.Refused
            ? "Read lifecycle status before choosing another request."
            : request.Action == Action.Close && envelope.Outcome is BridgeOutcome.LifecycleOutcomeUnknown or
                BridgeOutcome.LifecycleContinuing
                ? "Read lifecycle status. Do not send Close again on the strength of a state read alone."
                : LifecycleResult.ReadStateGuidance);
    }

    private static bool IsOwned(SpatialAnalyzerLifecycleState state, SpatialAnalyzerApplicationState expected) =>
        state.ApplicationState == expected && state.Ownership == SpatialAnalyzerOwnership.ServerLaunched &&
        state.HasApplicationGeneration && state.ApplicationGeneration > 0;

    private static bool ExitedForRequest(ApplicationLifecycleRequest request, SpatialAnalyzerLifecycleState state) =>
        state.ApplicationState == SpatialAnalyzerApplicationState.Exited && state.HasApplicationGeneration &&
        request.ExpectedGeneration > 0 && state.ApplicationGeneration == request.ExpectedGeneration;
}
