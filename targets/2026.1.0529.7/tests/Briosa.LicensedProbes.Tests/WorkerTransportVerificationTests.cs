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

    [Theory]
    [InlineData("timeout")]
    [InlineData("lost")]
    [InlineData("wrong-correlation")]
    [InlineData("execute-rejected")]
    [InlineData("result-unavailable")]
    public async Task UnsignedRadialFaultAbandonsBeforeTerminationAndNeverSendsAgain(string fault)
    {
        var plan = ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [61]);
        var step = Assert.Single(plan.Steps, item => item.Id == "p61-z");
        var terminations = 0;
        using var wire = new AnswerStream(fault);
        await using (var transport = new WorkerTransport("unused", TimeSpan.FromSeconds(5), new NoProcesses()))
        {
            transport.OpenChannel(wire, () =>
            {
                terminations++;
                return Task.CompletedTask;
            });
            var answer = await transport.ExecuteAsync(step, CancellationToken.None);

            Assert.True(answer.CompletionUnknown);
            if (fault is "execute-rejected" or "result-unavailable")
                Assert.Equal(ProbeOutcome.StartedOutcomeUnknown, answer.ExecutionDisposition);
            else
                Assert.Null(answer.ExecutionDisposition);
            Assert.Null(answer.MpResultCode);
            Assert.Equal(fault switch
            {
                "timeout" => WorkerTransport.TimeoutDiagnosticCode,
                "lost" or "wrong-correlation" => "worker-channel-lost",
                "execute-rejected" => "execute-step-rejected",
                _ => "sdk-mp-result-retrieval-failed"
            }, answer.DiagnosticCode);
            Assert.Equal(0, terminations);
            var next = await transport.ExecuteAsync(plan.Steps[^1], CancellationToken.None);
            Assert.Equal(ProbeOutcomeKind.RefusedByHarness, next.Kind);
        }

        Assert.Equal(0, terminations);
        Assert.Equal(1, wire.Requests);
    }

    [Fact]
    public async Task ATimeoutInAnOrdinaryWorkerPlanStillTerminatesTheWorker()
    {
        var plan = ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [34]);
        var terminations = 0;
        using var wire = new AnswerStream("timeout");
        await using var transport = new WorkerTransport("unused", TimeSpan.FromSeconds(5), new NoProcesses());
        transport.OpenChannel(wire, () =>
        {
            terminations++;
            return Task.CompletedTask;
        });
        var answer = await transport.ExecuteAsync(plan.Steps[0], CancellationToken.None);
        Assert.True(answer.CompletionUnknown);
        Assert.Equal(1, terminations);
        Assert.Equal(1, wire.Requests);
    }

    // Receive the real request frame and return a correlated worker response or a transport fault.
    private sealed class AnswerStream(string fault) : MemoryStream
    {
        public int Requests { get; private set; }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            AnswerRequest();
            return Task.CompletedTask;
        }

        // Use synchronous in-memory calls on the peer so its reply flush cannot reenter FlushAsync.
        private void AnswerRequest()
        {
            Requests++;
            Position = 0;
            using var peer = new WorkerControlChannel(this, leaveOpen: true);
            var request = peer.Receive();
            Assert.Equal(WorkerControlMessageKind.Execute, request.Kind);
            Assert.Equal(Length, Position);
            if (fault == "timeout")
                throw new TimeoutException();
            if (fault == "lost")
                throw new IOException();

            var response = new WorkerExecutionResponse(WorkerExecutionResponseStatus.Completed,
                fault == "result-unavailable"
                    ? new WorkerMpResultUnavailable(1, "sdk-mp-result-retrieval-failed")
                    : new WorkerExecuteRejected(1, "execute-step-rejected"),
                new WorkerConnectionSnapshot(WorkerConnectionState.Connected, WorkerExecutionReadinessState.ExecutionReady,
                    0, 1, 1, "connect-ex-connected", DateTimeOffset.UnixEpoch), null);
            var offset = Position;
            peer.Send(WorkerControlMessage.ExecutionResult(
                fault == "wrong-correlation" ? Guid.NewGuid() : request.CorrelationId, response));
            Position = offset;
        }
    }

    private sealed class NoProcesses : IProcessCensus
    {
        public int Count(string processName) => 0;
    }
}
