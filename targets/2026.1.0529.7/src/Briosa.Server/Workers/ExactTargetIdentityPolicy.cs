using Briosa.Worker.Control;

namespace Briosa.Server.Workers;

internal sealed class ExactTargetIdentityPolicy
{
    internal const string ActivatedSdkVersionKey =
        "Briosa:SpatialAnalyzer:Identity:ActivatedSdk:OperatorAttestation:Version";
    internal const string ActivatedSdkReferenceKey =
        "Briosa:SpatialAnalyzer:Identity:ActivatedSdk:OperatorAttestation:Reference";
    internal const string ConnectedSpatialAnalyzerVersionKey =
        "Briosa:SpatialAnalyzer:Identity:ConnectedSpatialAnalyzer:OperatorAttestation:Version";
    internal const string ConnectedSpatialAnalyzerReferenceKey =
        "Briosa:SpatialAnalyzer:Identity:ConnectedSpatialAnalyzer:OperatorAttestation:Reference";

    private readonly OperatorAttestation? _activatedSdkAttestation;
    private readonly OperatorAttestation? _connectedSpatialAnalyzerAttestation;

    private ExactTargetIdentityPolicy(
        string targetVersion,
        OperatorAttestation? activatedSdkAttestation,
        OperatorAttestation? connectedSpatialAnalyzerAttestation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);
        TargetVersion = targetVersion;
        _activatedSdkAttestation = activatedSdkAttestation;
        _connectedSpatialAnalyzerAttestation = connectedSpatialAnalyzerAttestation;
    }

    public string TargetVersion { get; }

    public static ExactTargetIdentityPolicy Create(
        SpatialAnalyzerIdentityOptions identityOptions,
        string targetVersion)
    {
        ArgumentNullException.ThrowIfNull(identityOptions);
        return new ExactTargetIdentityPolicy(
            targetVersion,
            CreateAttestation(identityOptions.ActivatedSdk),
            CreateAttestation(identityOptions.ConnectedSpatialAnalyzer));
    }

    internal static ExactTargetIdentityPolicy CreateForTesting(
        string targetVersion,
        string? activatedSdkVersion = null,
        string? connectedSpatialAnalyzerVersion = null) =>
        new(
            targetVersion,
            activatedSdkVersion is null
                ? null
                : new OperatorAttestation(activatedSdkVersion, "portable-test"),
            connectedSpatialAnalyzerVersion is null
                ? null
                : new OperatorAttestation(connectedSpatialAnalyzerVersion, "portable-test"));

    internal static ExactTargetIdentityPolicy CreateRuntimeOnly(string targetVersion) =>
        new(targetVersion, activatedSdkAttestation: null, connectedSpatialAnalyzerAttestation: null);

    public ExactTargetIdentitySnapshot Evaluate(WorkerRuntimeIdentitySnapshot? runtimeIdentity) =>
        new(
            Evaluate(
                runtimeIdentity?.ActivatedSdk,
                _activatedSdkAttestation),
            Evaluate(
                runtimeIdentity?.ConnectedSpatialAnalyzer,
                _connectedSpatialAnalyzerAttestation));

    /// <summary>
    /// Whether an operator attestation of the connected SpatialAnalyzer names exactly
    /// the target release. Only this flag reaches the worker; the attestation's
    /// reference stays in the host.
    /// </summary>
    public bool HasMatchingConnectedSpatialAnalyzerAttestation =>
        _connectedSpatialAnalyzerAttestation is { } attestation &&
        string.Equals(attestation.Version, TargetVersion, StringComparison.Ordinal);

    /// <summary>
    /// The request for the one readiness exchange: the target release and whether a
    /// matching connected-SA attestation may stand in for a version the probe could
    /// not recognize. The worker applies the same rule as <see cref="Evaluate"/>.
    /// </summary>
    public WorkerExecutionVerificationRequest CreateVerificationRequest() =>
        new(TargetVersion, HasMatchingConnectedSpatialAnalyzerAttestation);

    public static bool IsWellFormed(WorkerRuntimeIdentitySnapshot? runtimeIdentity) =>
        runtimeIdentity is null ||
        IsWellFormed(runtimeIdentity.ActivatedSdk, IsValidVersion) &&
        IsWellFormed(runtimeIdentity.ConnectedSpatialAnalyzer, WorkerSpatialAnalyzerVersion.IsCanonical);

    private RuntimeIdentityEvidence Evaluate(
        WorkerRuntimeIdentityEvidence? runtimeEvidence,
        OperatorAttestation? attestation)
    {
        if (runtimeEvidence?.Source == WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
        {
            return CreateEvidence(
                runtimeEvidence.Version!,
                RuntimeIdentityEvidenceSource.RuntimeVerification);
        }

        return attestation is null
            ? new RuntimeIdentityEvidence(
                Version: null,
                RuntimeIdentityEvidenceSource.Unavailable,
                RuntimeIdentityMatchState.Unavailable)
            : CreateEvidence(
                attestation.Version,
                RuntimeIdentityEvidenceSource.OperatorAttestation);
    }

    private RuntimeIdentityEvidence CreateEvidence(
        string version,
        RuntimeIdentityEvidenceSource source) =>
        new(
            version,
            source,
            string.Equals(version, TargetVersion, StringComparison.Ordinal)
                ? RuntimeIdentityMatchState.ExactMatch
                : RuntimeIdentityMatchState.Mismatch);

    // A runtime-verified connected SpatialAnalyzer version is derived from
    // SpatialAnalyzer output, so it must be canonical (digits and dots only) before it
    // can reach discovery, the CLI or a log. The activated SDK version keeps its shape.
    private static bool IsWellFormed(
        WorkerRuntimeIdentityEvidence? evidence, Func<string?, bool> isValidVersion) =>
        evidence is not null && evidence.Source switch
        {
            WorkerRuntimeIdentityEvidenceSource.Unavailable => evidence.Version is null,
            WorkerRuntimeIdentityEvidenceSource.RuntimeVerified =>
                isValidVersion(evidence.Version),
            _ => false
        };

    private static bool IsValidVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) &&
        version.Length <= 128 &&
        !version.Contains('\r', StringComparison.Ordinal) &&
        !version.Contains('\n', StringComparison.Ordinal);

    private static OperatorAttestation? CreateAttestation(
        OperatorAttestationOptions? options) =>
        options is null
            ? null
            : new OperatorAttestation(options.Version, options.Reference);

    private sealed record OperatorAttestation(string Version, string Reference);
}
