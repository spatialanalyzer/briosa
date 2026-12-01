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

    // Real time: a graceful stop waits this long for the fake to exit after its Stop
    // acknowledgement, generous so a slow runner does not turn it into a forced one.
    private static readonly TimeSpan ShutdownBound = TimeSpan.FromSeconds(20);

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
            // Only the heartbeat runs on the test's clock; the shutdown and cleanup bounds
            // run in real time, so a fake that never exits fails this test within them
            // (and is terminated) instead of holding the stop and teardown open.
            var clock = new HeartbeatTestClock();
            await using var supervisor = CreateSupervisor("runtime-verified-mismatch", record,
                ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target), new HeartbeatOnlyClock(clock));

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

    // P2 (#492 review): the conformance fake worker's scenarios, through the real
    // supervisor and pipe. It starts disconnected and reports its activated SDK
    // observation from Ready on, so Connect keeps the generation's evidence.
    [Theory]
    [InlineData("runtime-verified-match", "runtime-only", true, "RuntimeVerification")]
    [InlineData("runtime-verified-mismatch", "both-attested", false, "RuntimeVerification")]
    [InlineData("ready", "both-attested", true, "OperatorAttestation")]
    [InlineData("ready", "sdk-attested", false, "Unavailable")]
    public async Task TheConformanceFakeWorkerScenariosWorkEndToEnd(
        string scenario, string attestation, bool ready, string connectedSource)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var smokeWorker = SmokeWorkerPath();
        var previous = Environment.GetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO");
        // This collection runs alone, so no other test's worker inherits the scenario.
        Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", scenario);
        try
        {
            var supervisor = new WorkerProcessSupervisor(
                new NamedPipeWorkerProcessFactory(_ => new WorkerProcessLaunch(smokeWorker, [],
                    Path.GetDirectoryName(smokeWorker))),
                new WorkerLifecyclePolicy(
                    heartbeatInterval: HeartbeatInterval,
                    heartbeatTimeout: TimeSpan.FromSeconds(5),
                    startupTimeout: TimeSpan.FromSeconds(20),
                    shutdownTimeout: ShutdownBound,
                    readinessProbeTimeout: TimeSpan.FromSeconds(10)),
                TestDurationClasses.SyntheticQuickPolicy(),
                identityPolicy: attestation switch
                {
                    "runtime-only" => ExactTargetIdentityPolicy.CreateRuntimeOnly(Target),
                    "both-attested" => ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target),
                    _ => ExactTargetIdentityPolicy.CreateForTesting(Target, Target)
                });
            await using var supervisorScope = supervisor.ConfigureAwait(true);

            Assert.True((await supervisor.StartAsync().WaitAsync(ProcessBound)).Succeeded,
                supervisor.Current.DiagnosticCode);
            Assert.Equal(WorkerConnectionState.Disconnected, supervisor.Current.Connection!.State);
            var connected = await supervisor.ConnectAsync(1).WaitAsync(ProcessBound);

            Assert.Equal(ready, connected.Succeeded);
            Assert.Equal(ready, supervisor.Current.ReadyForExecution);
            Assert.Equal(Enum.Parse<ServerIdentitySource>(connectedSource),
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
            if (ready)
            {
                Assert.Equal(WorkerExecutionStatus.Completed,
                    (await supervisor.ExecuteAsync(Command()).WaitAsync(ProcessBound)).Status);
            }
            else
            {
                Assert.Equal(WorkerLifecycleState.Ready, supervisor.Current.State);
                Assert.Equal(WorkerLifecycleFailure.IdentityRejected, supervisor.Current.LifecycleFailure);
                Assert.Equal("runtime-identity-not-ready", supervisor.Current.DiagnosticCode);
            }

            if (scenario.StartsWith("runtime-verified", StringComparison.Ordinal))
            {
                Assert.Equal(ServerIdentitySource.RuntimeVerification, supervisor.Current.RuntimeIdentity.ActivatedSdk.Source);
                Assert.Equal(scenario == "runtime-verified-match" ? Target : "2024.1.0508.5",
                    supervisor.Current.RuntimeIdentity.ConnectedSpatialAnalyzer.Version);
            }

            await supervisor.StopAsync().WaitAsync(ProcessBound);
            Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", previous);
        }
    }

    // P3 (#492 review, rounds 1 and 2): the performance fake keeps its verification
    // decision for the attachment. Held back, a second request with other values does
    // not rearm it, Ping reports it, and work is refused, as the production worker does.
    [Fact]
    public async Task ThePerformanceFakeKeepsAHeldBackDecision()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "worker-test-host", "Briosa.Worker.TestHost.exe");
        var report = Path.GetTempFileName();
        try
        {
            await ExchangeWithFakeWorkerAsync(new WorkerProcessLaunch(executable,
                ["--performance", "--report", report], Path.GetDirectoryName(executable)), async exchange =>
            {
                var held = await exchange(WorkerControlMessage.VerifyExecution(Guid.NewGuid(),
                    new WorkerExecutionVerificationRequest("2024.1.0508.5", false))).ConfigureAwait(true);
                // The request that would have armed it, sent to the same attachment.
                var again = await exchange(WorkerControlMessage.VerifyExecution(Guid.NewGuid(),
                    new WorkerExecutionVerificationRequest(Target, true))).ConfigureAwait(true);
                var pong = await exchange(WorkerControlMessage.Ping(Guid.NewGuid())).ConfigureAwait(true);
                var executed = await exchange(WorkerControlMessage.Execute(Guid.NewGuid(), Command())).ConfigureAwait(true);

                Assert.Equal(WorkerExecutionReadinessState.Unverified, held.Connection!.ExecutionReadinessState);
                Assert.Equal(WorkerExecutionReadinessState.Unverified, again.Connection!.ExecutionReadinessState);
                Assert.Equal(held.Connection.RuntimeIdentity, again.Connection.RuntimeIdentity);
                Assert.Equal(WorkerExecutionReadinessState.Unverified, pong.Connection!.ExecutionReadinessState);
                Assert.Equal(held.Connection.RuntimeIdentity, pong.Connection.RuntimeIdentity);
                Assert.Equal(WorkerExecutionResponseStatus.Unavailable, executed.ExecutionResponse!.Status);
                Assert.Null(executed.ExecutionResponse.Execution);
            }).ConfigureAwait(true);
        }
        finally
        {
            File.Delete(report);
        }
    }

    // P3 (#492 review, round 2): the conformance fake also keeps its decision for the
    // attachment and refuses work while held back, whether the version it read differs
    // or its text was not recognized and the first request had no matching attestation.
    [Theory]
    [InlineData("runtime-verified-mismatch")]
    [InlineData("ready")]
    public async Task TheConformanceFakeRefusesWorkWhileHeldBack(string scenario)
    {
        var previous = Environment.GetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO");
        // This collection runs alone, so no other test's worker inherits the scenario.
        Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", scenario);
        try
        {
            var smokeWorker = SmokeWorkerPath();
            await ExchangeWithFakeWorkerAsync(new WorkerProcessLaunch(smokeWorker, [], Path.GetDirectoryName(smokeWorker)),
                async exchange =>
                {
                    var connected = await exchange(WorkerControlMessage.Connect(Guid.NewGuid())).ConfigureAwait(true);
                    var held = await exchange(WorkerControlMessage.VerifyExecution(Guid.NewGuid(),
                        new WorkerExecutionVerificationRequest(Target, false))).ConfigureAwait(true);
                    // With a matching attestation the unrecognized text would have armed it.
                    var again = await exchange(WorkerControlMessage.VerifyExecution(Guid.NewGuid(),
                        new WorkerExecutionVerificationRequest(Target, true))).ConfigureAwait(true);
                    var executed = await exchange(WorkerControlMessage.Execute(Guid.NewGuid(), Command())).ConfigureAwait(true);
                    var pong = await exchange(WorkerControlMessage.Ping(Guid.NewGuid())).ConfigureAwait(true);

                    Assert.Equal(WorkerConnectionState.Connected, connected.Connection!.State);
                    Assert.Equal(WorkerExecutionReadinessState.Unverified, held.Connection!.ExecutionReadinessState);
                    Assert.Equal(held.Connection, again.Connection);
                    Assert.Equal(WorkerExecutionResponseStatus.Unavailable, executed.ExecutionResponse!.Status);
                    Assert.Null(executed.ExecutionResponse.Execution);
                    Assert.Equal(WorkerExecutionReadinessState.Unverified, pong.Connection!.ExecutionReadinessState);
                }).ConfigureAwait(true);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", previous);
        }
    }

    // P3 (#492 review, round 3): from its disconnected Ready, a fake has no attachment to
    // verify or arm. Like the production worker, it stops (exit code 3) without a reply,
    // so a host that verifies before connecting cannot get an armed fake.
    [Theory]
    [InlineData("smoke", "ready", true)]
    [InlineData("smoke", "runtime-verified-match", false)]
    [InlineData("test-host", "disconnected", true)]
    public async Task AFakeWorkerRefusesToVerifyBeforeItIsAttached(string fake, string scenario, bool attested)
    {
        var previous = Environment.GetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO");
        // This collection runs alone, so no other test's worker inherits the scenario.
        Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", fake == "smoke" ? scenario : null);
        try
        {
            var executable = fake == "smoke"
                ? SmokeWorkerPath()
                : Path.Combine(AppContext.BaseDirectory, "worker-test-host", "Briosa.Worker.TestHost.exe");
            var exitCode = await ExchangeWithFakeWorkerAsync(new WorkerProcessLaunch(executable,
                    fake == "smoke" ? [] : ["--scenario", scenario], Path.GetDirectoryName(executable)),
                async exchange =>
                {
                    var pong = await exchange(WorkerControlMessage.Ping(Guid.NewGuid())).ConfigureAwait(true);
                    Assert.Equal(WorkerConnectionState.Disconnected, pong.Connection!.State);
                    await Assert.ThrowsAnyAsync<IOException>(() => exchange(WorkerControlMessage.VerifyExecution(
                        Guid.NewGuid(), new WorkerExecutionVerificationRequest(Target, attested)))).ConfigureAwait(true);
                }, stop: false).ConfigureAwait(true);

            Assert.Equal(3, exitCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BRIOSA_TEST_WORKER_SCENARIO", previous);
        }
    }

    // Drives one fake worker process directly over the real pipe. Stopped is sent before
    // the process returns, so the helper waits, bounded, for the exit; a fake that is
    // still running when the test ends (a failed assertion, a slow exit) is terminated
    // before its handles are released, so neither error is masked.
    // With stop false the exchanges end the conversation themselves, and the helper only
    // waits for the exit. It returns the process's exit code.
    private static async Task<int?> ExchangeWithFakeWorkerAsync(
        WorkerProcessLaunch launch, Func<Func<WorkerControlMessage, Task<WorkerControlMessage>>, Task> exchanges,
        bool stop = true)
    {
        var worker = await new NamedPipeWorkerProcessFactory(_ => launch).StartAsync(1).ConfigureAwait(true);
        using var bound = new CancellationTokenSource(ProcessBound);
        try
        {
            await worker.WaitForControlConnectionAsync(bound.Token).ConfigureAwait(true);
            Assert.Equal(WorkerControlMessageKind.Ready, (await worker.ReceiveAsync(bound.Token).ConfigureAwait(true)).Kind);

            async Task<WorkerControlMessage> Exchange(WorkerControlMessage request)
            {
                await worker.SendAsync(request, bound.Token).ConfigureAwait(true);
                var response = await worker.ReceiveAsync(bound.Token).ConfigureAwait(true);
                Assert.Equal(request.CorrelationId, response.CorrelationId);
                return response;
            }

            await exchanges(Exchange).ConfigureAwait(true);
            if (stop)
            {
                Assert.Equal(WorkerControlMessageKind.Stopped,
                    (await Exchange(WorkerControlMessage.Stop(Guid.NewGuid())).ConfigureAwait(true)).Kind);
            }

            await worker.WaitForExitAsync(bound.Token).ConfigureAwait(true);
            return worker.ExitCode;
        }
        finally
        {
            if (!worker.HasExited)
            {
                using var termination = new CancellationTokenSource(ProcessBound);
                await worker.TerminateAsync(termination.Token).ConfigureAwait(true);
            }

            await worker.DisposeAsync().ConfigureAwait(true);
        }
    }

    // The fake worker built in this test run's configuration, beside this project:
    // tests/Briosa.SmokeWorker/bin/<configuration>/<framework>.
    private static string SmokeWorkerPath()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var smokeWorker = Path.Combine(output.Parent!.Parent!.Parent!.Parent!.FullName,
            "Briosa.SmokeWorker", "bin", output.Parent.Name, output.Name, "Briosa.SmokeWorker.exe");
        Assert.True(File.Exists(smokeWorker), $"The conformance fake worker was not built at '{smokeWorker}'.");
        return smokeWorker;
    }

    private static WorkerMpCommand Command() =>
        new("file_operations.get_working_directory", "Get Working Directory", [],
            [new WorkerMpOutputArgument("Directory", WorkerMpValueKind.Text, "GetStringArg")]);

    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromHours(1);

    // Virtual time for the heartbeat only: timers with the heartbeat interval run on the
    // test's clock, which the test advances; every other bound (startup, readiness,
    // heartbeat timeout, shutdown, cleanup) is a real timer, so it elapses in real time.
    // Timestamps stay virtual, so a fired heartbeat finds its interval elapsed.
    private sealed class HeartbeatOnlyClock(HeartbeatTestClock heartbeat) : TimeProvider
    {
        public override long TimestampFrequency => heartbeat.TimestampFrequency;

        public override long GetTimestamp() => heartbeat.GetTimestamp();

        public override DateTimeOffset GetUtcNow() => heartbeat.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            dueTime == HeartbeatInterval
                ? heartbeat.CreateTimer(callback, state, dueTime, period)
                : System.CreateTimer(callback, state, dueTime, period);
    }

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
                heartbeatInterval: HeartbeatInterval,
                heartbeatTimeout: TimeSpan.FromSeconds(5),
                startupTimeout: TimeSpan.FromSeconds(20),
                shutdownTimeout: ShutdownBound,
                readinessProbeTimeout: TimeSpan.FromSeconds(10)),
            TestDurationClasses.SyntheticQuickPolicy(),
            clock,
            identityPolicy: identityPolicy);
    }
}
