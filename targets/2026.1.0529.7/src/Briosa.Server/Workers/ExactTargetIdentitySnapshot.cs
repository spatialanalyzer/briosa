using Briosa.Worker.Control;

namespace Briosa.Server.Workers;

internal sealed record ExactTargetIdentitySnapshot(
    RuntimeIdentityEvidence ActivatedSdk,
    RuntimeIdentityEvidence ConnectedSpatialAnalyzer)
{
    public bool AllowsExecution =>
        ActivatedSdk.MatchState == RuntimeIdentityMatchState.ExactMatch &&
        ConnectedSpatialAnalyzer.MatchState == RuntimeIdentityMatchState.ExactMatch;

    /// <summary>
    /// Whether the host may send the readiness probe, which reads the connected
    /// SpatialAnalyzer version. Only the activated SDK claim gates it: the probe runs
    /// even when a connected-SA attestation is absent or names another release,
    /// because the version it reads takes precedence over any attestation.
    /// </summary>
    public bool PermitsReadinessProbe =>
        ActivatedSdk.MatchState == RuntimeIdentityMatchState.ExactMatch;
}
