using Briosa.Worker.Control;
namespace Briosa.Worker.Sdk;

// ConnectedSpatialAnalyzerVersion is the canonical version the readiness probe read
// for the current attachment, or null when the probe has not run on it or did not
// recognize the text. It never holds the probe's raw text.
internal sealed record SdkConnectionSnapshot(
    SdkConnectionState State,
    string TargetHost,
    int? StatusCode,
    int Attempt,
    int MaximumAttempts,
    string DiagnosticCode,
    DateTimeOffset TransitionedAt,
    SdkExecutionReadinessState ExecutionReadinessState =
        SdkExecutionReadinessState.Unverified,
    string? ActivatedSdkVersion = null,
    WorkerConnectionFailure Failure = WorkerConnectionFailure.None,
    string? ConnectedSpatialAnalyzerVersion = null);
