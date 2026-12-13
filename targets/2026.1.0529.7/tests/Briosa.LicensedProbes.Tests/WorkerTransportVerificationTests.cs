using Briosa.LicensedProbes;
using Briosa.Worker.Control;

namespace Briosa.LicensedProbes.Tests;

// The harness uses the current worker protocol and, like the server, accepts the worker's
// armed readiness reply only when its connected-SA evidence satisfies the exact-target rule.
public sealed class WorkerTransportVerificationTests
{
    private const string Target = "2026.1.0529.7";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheRequestNamesTheProbeTargetAndOnlyTheAttestationFlag(bool attested)
    {
        await using var transport = new WorkerTransport(@"C:\SENTINEL\Briosa.Worker.exe", TimeSpan.FromSeconds(5),
            new NoProcesses(), matchingConnectedSaAttestation: attested);

        Assert.Equal(new WorkerExecutionVerificationRequest(ProbeTarget.SpatialAnalyzerTarget, attested),
            transport.VerificationRequest);
        Assert.Equal(Target, ProbeTarget.SpatialAnalyzerTarget);
    }

    [Fact]
    public async Task ByDefaultTheHarnessFailsClosedOnUnrecognizedText()
    {
        await using var transport = new WorkerTransport(@"C:\SENTINEL\Briosa.Worker.exe", TimeSpan.FromSeconds(5),
            new NoProcesses());

        Assert.False(transport.VerificationRequest.MatchingConnectedSpatialAnalyzerAttestation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheProductionFactoryPassesTheConfiguredAttestationFlag(bool attested)
    {
        var arguments = new List<string>
        {
            "--phase", "worker", ProbeTarget.ConfirmFlag, "--fixtures", "manifest.json", "--output-directory", "out",
            "--worker-path", "Briosa.Worker.exe"
        };
        if (attested)
        {
            arguments.AddRange(["--connected-sa-attested-version", Target, "--connected-sa-attestation-reference", "sa-title-bar"]);
        }

        await using var transport = Assert.IsType<WorkerTransport>(
            LicensedProbeProgram.CreateTransport(ProbeOptions.Parse(arguments)));
        Assert.Equal(attested, transport.VerificationRequest.MatchingConnectedSpatialAnalyzerAttestation);
    }

    [Theory]
    // A runtime-verified exact match arms whatever the attestation says.
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, Target, false, true)]
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, Target, true, true)]
    // A runtime-verified mismatch never stands, even when the worker claims it armed.
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, "2024.1.0508.5", true, false)]
    // Unrecognized text stands only on a matching attestation.
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, null, true, true)]
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, null, false, false)]
    // A held-back or failed attachment is refused.
    [InlineData(WorkerExecutionReadinessState.Unverified, "2024.1.0508.5", true, false)]
    [InlineData(WorkerExecutionReadinessState.Unverified, null, false, false)]
    [InlineData(WorkerExecutionReadinessState.OperatorRecoveryRequired, Target, true, false)]
    public void OnlyAnArmedReplyWithAcceptableEvidenceStands(
        WorkerExecutionReadinessState readiness, string? connectedVersion, bool attested, bool accepted)
    {
        var connection = new WorkerConnectionSnapshot(WorkerConnectionState.Connected, readiness, 0, 1, 1,
            "execution-readiness-verified", DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(
                new(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                connectedVersion is null
                    ? new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable)
                    : new(connectedVersion, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)));

        Assert.Equal(accepted, WorkerTransport.AcceptsArmedReply(connection, ReadySdk, attested));
    }

    [Fact]
    public void AReplyWithoutIdentityEvidenceNeverStands()
    {
        var connection = new WorkerConnectionSnapshot(WorkerConnectionState.Connected,
            WorkerExecutionReadinessState.ExecutionReady, 0, 1, 1, "execution-readiness-verified",
            DateTimeOffset.UnixEpoch);

        Assert.False(WorkerTransport.AcceptsArmedReply(connection, ReadySdk, matchingConnectedSaAttestation: true));
        Assert.False(WorkerTransport.AcceptsArmedReply(null, ReadySdk, matchingConnectedSaAttestation: true));
    }

    // P2 (#492 review): the activated SDK observed at Ready must not change later in the
    // generation. A runtime-verified 2024 SDK with the 2026 application never stands.
    [Theory]
    [InlineData("2024.1.0508.5", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)]
    [InlineData(null, WorkerRuntimeIdentityEvidenceSource.Unavailable)]
    public void AnArmedReplyWithAnotherActivatedSdkNeverStands(string? sdkVersion, WorkerRuntimeIdentityEvidenceSource source)
    {
        var connection = Snapshot(WorkerExecutionReadinessState.ExecutionReady,
            new WorkerRuntimeIdentityEvidence(sdkVersion, source),
            new WorkerRuntimeIdentityEvidence(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified));

        Assert.False(WorkerTransport.AcceptsArmedReply(connection, ReadySdk, matchingConnectedSaAttestation: true));
        Assert.True(WorkerTransport.AcceptsArmedReply(connection with
        {
            RuntimeIdentity = connection.RuntimeIdentity! with { ActivatedSdk = ReadySdk }
        }, ReadySdk, matchingConnectedSaAttestation: true));
    }

    // The fresh attachment is checked before VerifyExecution is sent: same SDK, not yet
    // verified, and no connected SA version, which only the probe supplies.
    [Theory]
    [InlineData("fresh", true)]
    [InlineData("other-sdk", false)]
    [InlineData("connected-version-before-probe", false)]
    [InlineData("already-armed", false)]
    public void OnlyAFreshAttachmentOfTheSameGenerationIsProbed(string attachment, bool accepted)
    {
        var connected = attachment == "connected-version-before-probe"
            ? new WorkerRuntimeIdentityEvidence(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
            : new WorkerRuntimeIdentityEvidence(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable);
        var connection = Snapshot(
            attachment == "already-armed" ? WorkerExecutionReadinessState.ExecutionReady : WorkerExecutionReadinessState.Unverified,
            attachment == "other-sdk"
                ? new WorkerRuntimeIdentityEvidence("2024.1.0508.5", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                : ReadySdk,
            connected);

        Assert.Equal(accepted, WorkerTransport.AcceptsAttachment(connection, ReadySdk));
    }

    private static readonly WorkerRuntimeIdentityEvidence ReadySdk =
        new(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified);

    private static WorkerConnectionSnapshot Snapshot(WorkerExecutionReadinessState readiness,
        WorkerRuntimeIdentityEvidence activatedSdk, WorkerRuntimeIdentityEvidence connected) =>
        new(WorkerConnectionState.Connected, readiness, 0, 1, 1, "connect-ex-connected", DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(activatedSdk, connected));

    private sealed class NoProcesses : IProcessCensus
    {
        public int Count(string processName) => 0;
    }
}
