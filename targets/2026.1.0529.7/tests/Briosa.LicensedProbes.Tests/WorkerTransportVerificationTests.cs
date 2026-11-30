using Briosa.LicensedProbes;
using Briosa.Worker.Control;

namespace Briosa.LicensedProbes.Tests;

// The harness speaks worker protocol 27 and, like the server, accepts the worker's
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

        Assert.Equal(accepted, WorkerTransport.AcceptsArmedReply(connection, attested));
    }

    [Fact]
    public void AReplyWithoutIdentityEvidenceNeverStands()
    {
        var connection = new WorkerConnectionSnapshot(WorkerConnectionState.Connected,
            WorkerExecutionReadinessState.ExecutionReady, 0, 1, 1, "execution-readiness-verified",
            DateTimeOffset.UnixEpoch);

        Assert.False(WorkerTransport.AcceptsArmedReply(connection, matchingConnectedSaAttestation: true));
        Assert.False(WorkerTransport.AcceptsArmedReply(null, matchingConnectedSaAttestation: true));
    }

    private sealed class NoProcesses : IProcessCensus
    {
        public int Count(string processName) => 0;
    }
}
