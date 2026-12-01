using System.Text.Json;
using Briosa.Worker.Control;
using Briosa.Worker.Sdk;
using Briosa.Worker.Testing;

namespace Briosa.Worker.Tests;

// The readiness probe (Make a System String, SA Version) proves the execution channel
// and reads the connected SpatialAnalyzer version; the worker arms execution in the
// same step, under its gate, only when the exact-target rule allows it.
public sealed class ReadinessProbeIdentityTests
{
    private const string Mismatch = "SA 2026.1.0529.7 ( x64 )";
    // Unrecognized text that a careless parser might still read as a version; the
    // sentinel proves the text never leaves the worker.
    private const string Unrecognized = "SA 2024.1.0508.5 ( x86 ) SENTINEL-c4f1";

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The connection manager owns and disposes the adapter, and the adapter owns the fake SDK calls.")]
    public async Task ProbeSendsExactlyMakeASystemStringWithSaVersion()
    {
        var calls = new SpatialAnalyzerSdkAdapterTests.RecordingSdkCalls();
        var manager = new SdkConnectionManager("localhost",
            new SdkConnectionPolicy(1, TimeSpan.Zero), () => new SpatialAnalyzerSdkAdapter(calls));
        await using var lifetime = manager.ConfigureAwait(false);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var verified = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);

        Assert.Equal(
            [
                "SetStep:Make a System String",
                "SetSystemStringArg:String Content",
                "ExecuteStep",
                "GetMPStepResult",
                "GetStringArg:Resultant String"
            ],
            calls.Events);
        Assert.Equal("SA Version", calls.StringArguments["String Content"]);
        Assert.False(calls.StringArguments.ContainsKey("Format String (Optional)"));
        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, verified.ExecutionReadinessState);
        Assert.Equal("2024.1.0508.5", verified.ConnectedSpatialAnalyzerVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuntimeExactMatchArmsWhateverTheAttestationSays(bool attested)
    {
        var plan = new ScriptedSdkPlan();
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var verified = await manager.VerifyExecutionAsync(Request(attested));
        var executed = await manager.ExecuteAsync(new WorkerMpCommand("after", "After", [], []));

        Assert.Equal(SdkConnectionState.Connected, verified.State);
        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, verified.ExecutionReadinessState);
        Assert.Equal("execution-readiness-verified", verified.DiagnosticCode);
        Assert.Equal("2024.1.0508.5", verified.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(SdkRequestStatus.Completed, executed.Status);
        var identity = WorkerControlHost.ToControlSnapshot(verified).RuntimeIdentity!.ConnectedSpatialAnalyzer;
        Assert.Equal(new WorkerRuntimeIdentityEvidence("2024.1.0508.5", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified), identity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuntimeMismatchStaysConnectedAndUnverifiedEvenWithAMatchingAttestation(bool attested)
    {
        var plan = new ScriptedSdkPlan { SaVersionText = Mismatch };
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var blocked = await manager.VerifyExecutionAsync(Request(attested));
        var rejected = await manager.ExecuteAsync(new WorkerMpCommand("after", "After", [], []));
        var heartbeat = await manager.ProbeLivenessAsync();

        Assert.Equal(SdkConnectionState.Connected, blocked.State);
        Assert.Equal(SdkExecutionReadinessState.Unverified, blocked.ExecutionReadinessState);
        Assert.Equal(WorkerConnectionFailure.None, blocked.Failure);
        Assert.Equal(SdkConnectionManager.IdentityNotReadyDiagnosticCode, blocked.DiagnosticCode);
        Assert.Equal("runtime-identity-not-ready", blocked.DiagnosticCode);
        Assert.Equal("2026.1.0529.7", blocked.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(SdkRequestStatus.Unavailable, rejected.Status);
        Assert.Null(rejected.Execution);
        Assert.Same(blocked, heartbeat);
        // Only the probe reached the SDK.
        var started = Assert.Single(plan.Events, item => item.Phase == ScriptedCallPhase.Started);
        Assert.Equal(SdkConnectionManager.VerificationOperationId, started.OperationId);
    }

    [Fact]
    public async Task UnrecognizedTextWithoutAttestationFailsClosedWithAValueFreeNote()
    {
        var plan = new ScriptedSdkPlan { SaVersionText = Unrecognized };
        var diagnostics = new StringWriter();
        await using var manager = CreateManager(plan, diagnostics);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var blocked = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);

        Assert.Equal(SdkConnectionState.Connected, blocked.State);
        Assert.Equal(SdkExecutionReadinessState.Unverified, blocked.ExecutionReadinessState);
        Assert.Equal("runtime-identity-not-ready", blocked.DiagnosticCode);
        Assert.Null(blocked.ConnectedSpatialAnalyzerVersion);
        AssertValueFreeNote(diagnostics.ToString());
        AssertTextNeverLeft(manager);
    }

    [Fact]
    public async Task UnrecognizedTextWithAMatchingAttestationArmsWithTheVersionUnavailable()
    {
        var plan = new ScriptedSdkPlan { SaVersionText = Unrecognized };
        var diagnostics = new StringWriter();
        await using var manager = CreateManager(plan, diagnostics);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var armed = await manager.VerifyExecutionAsync(VerificationRequests.Attested);

        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, armed.ExecutionReadinessState);
        Assert.Equal("execution-readiness-verified", armed.DiagnosticCode);
        Assert.Null(armed.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(WorkerRuntimeIdentityEvidenceSource.Unavailable,
            WorkerControlHost.ToControlSnapshot(armed).RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
        AssertValueFreeNote(diagnostics.ToString());
        AssertTextNeverLeft(manager);
    }

    // A getter that returns false, or an output of the wrong shape, is a failed probe:
    // the attestation never stands in for a channel the probe did not prove.
    [Theory]
    [InlineData("getter-false")]
    [InlineData("outputs-not-retrieved")]
    [InlineData("no-output")]
    public async Task OutputNotRetrievedStaysTerminalEvenWithAMatchingAttestation(string behavior)
    {
        var plan = new ScriptedSdkPlan { SaVersionText = behavior == "getter-false" ? null : ScriptedSdkPlan.ObservedSaVersionText };
        if (behavior == "outputs-not-retrieved") plan.Then(ScriptedExecution.OutputNotRetrieved());
        if (behavior == "no-output") plan.Then(ScriptedExecution.MalformedOutput());
        var diagnostics = new StringWriter();
        await using var manager = CreateManager(plan, diagnostics);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var failed = await manager.VerifyExecutionAsync(VerificationRequests.Attested);

        Assert.Equal(SdkExecutionReadinessState.OperatorRecoveryRequired, failed.ExecutionReadinessState);
        Assert.Equal("execution-readiness-probe-output-invalid", failed.DiagnosticCode);
        Assert.Null(failed.ConnectedSpatialAnalyzerVersion);
        Assert.Empty(diagnostics.ToString());
    }

    [Theory]
    [InlineData("execute-rejected", "execution-readiness-probe-rejected")]
    [InlineData("mp-failure", "execution-readiness-probe-mp-failed")]
    [InlineData("adapter-failure", "execution-readiness-probe-failed")]
    public async Task ProbeFailuresStayTerminalEvenWithAMatchingAttestation(string behavior, string expected)
    {
        var plan = new ScriptedSdkPlan().Then(behavior switch
        {
            "execute-rejected" => ScriptedExecution.ExecuteRejected(),
            "mp-failure" => ScriptedExecution.MpFailure(),
            _ => ScriptedExecution.Crash()
        });
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var failed = await manager.VerifyExecutionAsync(VerificationRequests.Attested);

        Assert.Equal(SdkExecutionReadinessState.OperatorRecoveryRequired, failed.ExecutionReadinessState);
        Assert.Equal(expected, failed.DiagnosticCode);
        Assert.Null(failed.ConnectedSpatialAnalyzerVersion);
    }

    [Theory]
    [InlineData("SA 2024.1.0508.5 ( x64 )")]
    [InlineData(Mismatch)]
    [InlineData(Unrecognized)]
    public async Task ASecondVerificationOnTheSameAttachmentSendsNoSecondProbe(string text)
    {
        var plan = new ScriptedSdkPlan { SaVersionText = text };
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var first = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        // Even a request that would now arm an unrecognized version changes nothing.
        var second = await manager.VerifyExecutionAsync(VerificationRequests.Attested);

        Assert.Same(first, second);
        Assert.Single(plan.Events, item => item.Phase == ScriptedCallPhase.Started);
    }

    [Fact]
    public async Task ConcurrentVerificationOfABlockedAttachmentSharesTheOneProbe()
    {
        using var release = new ManualResetEventSlim();
        var plan = new ScriptedSdkPlan { SaVersionText = Mismatch }.Then(ScriptedExecution.Delay(release));
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        var first = manager.VerifyExecutionAsync(VerificationRequests.Attested);
        Task<SdkConnectionSnapshot> second;
        try
        {
            Assert.Equal(SdkExecutionReadinessState.Verifying, manager.Current.ExecutionReadinessState);
            second = manager.VerifyExecutionAsync(VerificationRequests.Attested);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SdkExecutionReadinessState.Unverified, results[0].ExecutionReadinessState);
        Assert.Same(results[0], results[1]);
        Assert.Single(plan.Events, item => item.Phase == ScriptedCallPhase.Started);
    }

    [Fact]
    public async Task EvidenceIsKeptAcrossIdempotentStartAndConnect()
    {
        var plan = new ScriptedSdkPlan();
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();
        var verified = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);

        var started = await manager.StartAsync();
        var connected = await manager.ConnectAsync();

        Assert.Same(verified, started);
        Assert.Same(verified, connected);
        Assert.Equal("2024.1.0508.5", connected.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(1, plan.ConnectionCallCount);
        Assert.Equal(1, plan.AdapterCreationCount);
    }

    [Theory]
    [InlineData((int)SdkLivenessStatus.ProcessExited)]
    [InlineData((int)SdkLivenessStatus.Unavailable)]
    public async Task AttachmentLossClearsTheEvidenceAndTheNextAttachmentIsProbedAgain(int liveness)
    {
        var status = SdkLivenessStatus.Alive;
        var plan = new ScriptedSdkPlan { SaVersionText = Mismatch, GetLiveness = () => status };
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();
        Assert.Equal("2026.1.0529.7", (await manager.VerifyExecutionAsync(VerificationRequests.Unattested))
            .ConnectedSpatialAnalyzerVersion);

        status = (SdkLivenessStatus)liveness;
        var lost = await manager.ProbeLivenessAsync();
        Assert.Equal(SdkConnectionState.Faulted, lost.State);
        Assert.Null(lost.ConnectedSpatialAnalyzerVersion);
        Assert.Null(WorkerControlHost.ToControlSnapshot(lost).RuntimeIdentity!.ConnectedSpatialAnalyzer.Version);

        // A new ConnectEx attempt is a new attachment, probed afresh.
        status = SdkLivenessStatus.Alive;
        plan.SaVersionText = ScriptedSdkPlan.ObservedSaVersionText;
        var reattached = await manager.ConnectAsync();
        Assert.Equal(SdkConnectionState.Connected, reattached.State);
        Assert.Null(reattached.ConnectedSpatialAnalyzerVersion);
        var armed = await manager.VerifyExecutionAsync(VerificationRequests.Unattested);
        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, armed.ExecutionReadinessState);
        Assert.Equal("2024.1.0508.5", armed.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(2, plan.Events.Count(item => item.Phase == ScriptedCallPhase.Started));
    }

    [Fact]
    public async Task StopClearsTheEvidence()
    {
        var plan = new ScriptedSdkPlan();
        var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();
        Assert.Equal("2024.1.0508.5",
            (await manager.VerifyExecutionAsync(VerificationRequests.Unattested)).ConnectedSpatialAnalyzerVersion);

        await manager.DisposeAsync();

        Assert.Equal(SdkConnectionState.Stopping, manager.Current.State);
        Assert.Null(manager.Current.ConnectedSpatialAnalyzerVersion);
    }

    [Fact]
    public async Task ANonCanonicalExpectedVersionIsRefusedBeforeAnyProbe()
    {
        var plan = new ScriptedSdkPlan();
        await using var manager = CreateManager(plan);
        await manager.StartAsync();
        await manager.ConnectAsync();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            manager.VerifyExecutionAsync(new WorkerExecutionVerificationRequest("2026.1", false)));
        Assert.Empty(plan.Events);
    }

    [Fact]
    public async Task AFailingDiagnosticsWriterNeverChangesTheOutcome()
    {
        var plan = new ScriptedSdkPlan { SaVersionText = Unrecognized };
        await using var manager = CreateManager(plan, new ThrowingWriter());
        await manager.StartAsync();
        await manager.ConnectAsync();

        var armed = await manager.VerifyExecutionAsync(VerificationRequests.Attested);

        Assert.Equal(SdkExecutionReadinessState.ExecutionReady, armed.ExecutionReadinessState);
    }

    private static WorkerExecutionVerificationRequest Request(bool attested) =>
        attested ? VerificationRequests.Attested : VerificationRequests.Unattested;

    private static SdkConnectionManager CreateManager(ScriptedSdkPlan plan, TextWriter? diagnostics = null) =>
        new("localhost", new SdkConnectionPolicy(1, TimeSpan.Zero), plan.CreateSdk, diagnostics: diagnostics);

    private static void AssertValueFreeNote(string written)
    {
        Assert.Contains(SdkConnectionManager.UnrecognizedVersionDiagnostic, written, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", written, StringComparison.Ordinal);
        Assert.DoesNotContain("x86", written, StringComparison.Ordinal);
        Assert.DoesNotContain("2024.1.0508.5", written, StringComparison.Ordinal);
    }

    // Neither the snapshots nor what the worker would send over the pipe hold the text.
    private static void AssertTextNeverLeft(SdkConnectionManager manager)
    {
        foreach (var snapshot in manager.History)
        {
            Assert.DoesNotContain("SENTINEL", snapshot.ToString(), StringComparison.Ordinal);
            var wire = JsonSerializer.Serialize(WorkerControlHost.ToControlSnapshot(snapshot));
            Assert.DoesNotContain("SENTINEL", wire, StringComparison.Ordinal);
            Assert.DoesNotContain("x86", wire, StringComparison.Ordinal);
        }
    }

    private sealed class ThrowingWriter : TextWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void WriteLine(string? value) => throw new IOException("The diagnostics stream is gone.");
    }
}
