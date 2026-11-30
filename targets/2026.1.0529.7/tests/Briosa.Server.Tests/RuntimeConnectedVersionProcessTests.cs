using Briosa.Server.Workers;
using Briosa.Worker.Control;
using ServerIdentityEvidence = Briosa.Server.Workers.RuntimeIdentityEvidence;
using ServerIdentityMatchState = Briosa.Server.Workers.RuntimeIdentityMatchState;
using ServerIdentitySource = Briosa.Server.Workers.RuntimeIdentityEvidenceSource;

namespace Briosa.Server.Tests;

// The readiness exchange over the real private named pipe, with a worker process
// that applies the production worker's arming rule.
[Collection("Worker process lifecycle")]
public sealed class RuntimeConnectedVersionProcessTests
{
    private const string Target = "2026.1.0529.7";
    private static readonly TimeSpan ProcessBound = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ARuntimeMatchNeedsNoAttestationOfEitherKind()
    {
        var record = Path.GetTempFileName();
        try
        {
            await using var supervisor = CreateSupervisor("runtime-verified-match", record,
                ExactTargetIdentityPolicy.CreateRuntimeOnly(Target));

            Assert.True((await supervisor.StartAsync().WaitAsync(ProcessBound)).Succeeded,
                supervisor.Current.DiagnosticCode);

            Assert.True(supervisor.Current.ReadyForExecution);
            Assert.Equal(new ServerIdentityEvidence(Target, ServerIdentitySource.RuntimeVerification,
                ServerIdentityMatchState.ExactMatch), supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer);
            Assert.Equal(ServerIdentitySource.RuntimeVerification, supervisor.Current.RuntimeIdentity.ActivatedSdk.Source);
            var outcome = await supervisor.ExecuteAsync(Command()).WaitAsync(ProcessBound);
            Assert.Equal(WorkerExecutionStatus.Completed, outcome.Status);

            await supervisor.StopAsync().WaitAsync(ProcessBound);
            Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
            Assert.Equal([$"1 {Target} False"], await File.ReadAllLinesAsync(record));
        }
        finally
        {
            File.Delete(record);
        }
    }

    [Fact]
    public async Task ARuntimeMismatchStaysSupervisedAndStoppableOverThePipe()
    {
        var record = Path.GetTempFileName();
        try
        {
            var clock = new HeartbeatTestClock();
            await using var supervisor = CreateSupervisor("runtime-verified-mismatch", record,
                ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target), clock);

            // Retained, not failed: the worker is healthy and only held back.
            Assert.True((await supervisor.StartAsync().WaitAsync(ProcessBound)).Succeeded);
            var blocked = supervisor.Current;
            Assert.Equal(WorkerLifecycleState.Ready, blocked.State);
            Assert.Equal(WorkerLifecycleFailure.IdentityRejected, blocked.LifecycleFailure);
            Assert.Equal(WorkerExecutionReadinessState.Unverified, blocked.Connection!.ExecutionReadinessState);
            Assert.Equal("runtime-identity-not-ready", blocked.Connection.DiagnosticCode);
            Assert.Equal(new ServerIdentityEvidence("2024.1.0508.5", ServerIdentitySource.RuntimeVerification,
                ServerIdentityMatchState.Mismatch), blocked.RuntimeIdentity!.ConnectedSpatialAnalyzer);
            Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);

            var outcome = await supervisor.ExecuteAsync(Command()).WaitAsync(ProcessBound);
            Assert.Equal(WorkerExecutionStatus.Unavailable, outcome.Status);
            Assert.Equal("runtime-identity-not-ready", outcome.DiagnosticCode);

            // The heartbeat runs against the held-back attachment and finds it healthy;
            // a rescheduled heartbeat proves the iteration has finished.
            await clock.TickAsync().WaitAsync(ProcessBound);
            Assert.Equal(WorkerLifecycleState.Ready, supervisor.Current.State);
            Assert.Equal(WorkerLifecycleFailure.IdentityRejected, supervisor.Current.LifecycleFailure);

            await supervisor.StopAsync().WaitAsync(ProcessBound);
            Assert.Equal(WorkerLifecycleState.Stopped, supervisor.Current.State);
            Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
            Assert.Equal([$"1 {Target} True"], await File.ReadAllLinesAsync(record));
        }
        finally
        {
            File.Delete(record);
        }
    }

    // The default fake worker cannot recognize the probe's text, as a station whose
    // output format differs: only a matching connected-SA attestation admits it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnrecognizedTextNeedsAMatchingAttestation(bool attested)
    {
        var record = Path.GetTempFileName();
        try
        {
            await using var supervisor = CreateSupervisor("normal", record,
                ExactTargetIdentityPolicy.CreateForTesting(Target, Target, attested ? Target : null));

            Assert.True((await supervisor.StartAsync().WaitAsync(ProcessBound)).Succeeded);

            Assert.Equal(attested, supervisor.Current.ReadyForExecution);
            Assert.Equal(attested ? WorkerLifecycleFailure.None : WorkerLifecycleFailure.IdentityRejected,
                supervisor.Current.LifecycleFailure);
            Assert.Equal(attested ? ServerIdentitySource.OperatorAttestation : ServerIdentitySource.Unavailable,
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
            await supervisor.StopAsync().WaitAsync(ProcessBound);
            Assert.Equal([$"1 {Target} {attested}"], await File.ReadAllLinesAsync(record));
        }
        finally
        {
            File.Delete(record);
        }
    }

    private static WorkerMpCommand Command() =>
        new("file_operations.get_working_directory", "Get Working Directory", [],
            [new WorkerMpOutputArgument("Directory", WorkerMpValueKind.Text, "GetStringArg")]);

    private static WorkerProcessSupervisor CreateSupervisor(
        string scenario, string verificationRecord, ExactTargetIdentityPolicy identityPolicy,
        TimeProvider? clock = null)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "worker-test-host", "Briosa.Worker.TestHost.exe");
        Assert.True(File.Exists(executable), $"The fake worker executable was not found at '{executable}'.");
        File.WriteAllText(verificationRecord, string.Empty);
        return new WorkerProcessSupervisor(
            new NamedPipeWorkerProcessFactory(_ => new WorkerProcessLaunch(executable,
                ["--scenario", scenario, "--verification-record", verificationRecord],
                Path.GetDirectoryName(executable))),
            new WorkerLifecyclePolicy(
                heartbeatInterval: TimeSpan.FromHours(1),
                heartbeatTimeout: TimeSpan.FromSeconds(5),
                startupTimeout: TimeSpan.FromSeconds(20),
                shutdownTimeout: TimeSpan.FromSeconds(5),
                readinessProbeTimeout: TimeSpan.FromSeconds(10)),
            TestDurationClasses.SyntheticQuickPolicy(),
            clock,
            identityPolicy: identityPolicy);
    }
}
