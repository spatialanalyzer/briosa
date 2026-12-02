using Briosa.Server.Operations.ConstructionOperations;
using Briosa.Server.Security;
using Briosa.Server.Services;
using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Api = global::Briosa;
using ServerIdentityEvidence = Briosa.Server.Workers.RuntimeIdentityEvidence;
using ServerIdentityMatchState = Briosa.Server.Workers.RuntimeIdentityMatchState;
using ServerIdentitySource = Briosa.Server.Workers.RuntimeIdentityEvidenceSource;

namespace Briosa.Server.Tests;

// The supervisor's side of the one readiness exchange: it probes whenever the
// activated SDK claim is an exact match, re-evaluates the identity policy on the
// worker's decision, and keeps a held-back attachment supervised and stoppable.
public sealed class RuntimeConnectedVersionTests
{
    private const string Target = "2026.1.0529.7";
    private const string OtherRelease = "2024.1.0508.5";
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);
    private static readonly WorkerMpCommand Command = new("runtime-identity", "Runtime identity", [], []);

    public static TheoryData<string?> SdkClaimsThatBlockTheProbe => new()
    {
        // No runtime SDK observation and no SDK attestation.
        null,
        // An SDK attestation of another release.
        "2025.1.0101.1"
    };

    [Theory]
    [MemberData(nameof(SdkClaimsThatBlockTheProbe))]
    public async Task NoProbeIsSentUnlessTheActivatedSdkClaimIsAnExactMatch(string? attestedSdk)
    {
        foreach (var connectedAtReady in new[] { false, true })
        {
            var process = new ScriptedWorkerProcess(connectedAtReady: connectedAtReady)
            {
                ConnectedSpatialAnalyzerVersion = Target
            };
            await using var processScope = process.ConfigureAwait(true);
            await using var supervisor = CreateSupervisor(process,
                ExactTargetIdentityPolicy.CreateForTesting(Target, attestedSdk, Target));

            var started = await supervisor.StartAsync().WaitAsync(HangGuard);
            var result = connectedAtReady ? started : await ConnectAsync(supervisor);

            Assert.Equal(connectedAtReady, result.Succeeded);
            Assert.Equal(WorkerLifecycleFailure.IdentityRejected, result.Snapshot.LifecycleFailure);
            // Without a probe, each entry point keeps its existing rejection diagnostic.
            Assert.Equal(connectedAtReady ? "worker-ready-identity-not-ready" : "runtime-identity-not-ready",
                result.Snapshot.DiagnosticCode);
            Assert.Equal(WorkerLifecycleState.Ready, result.Snapshot.State);
            Assert.DoesNotContain(WorkerControlMessageKind.VerifyExecution, process.Received);
            Assert.Empty(process.VerificationRequests);
            Assert.Empty(process.Commands);
            Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        }
    }

    [Fact]
    public async Task ARuntimeMatchReachesReadyWithoutAnyConnectedSaAttestation()
    {
        var process = new ScriptedWorkerProcess(connectedAtReady: false) { ConnectedSpatialAnalyzerVersion = Target };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, activatedSdkVersion: Target));
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var result = await ConnectAsync(supervisor);

        Assert.True(result.Succeeded, result.Snapshot.DiagnosticCode);
        Assert.True(supervisor.Current.ReadyForExecution);
        Assert.Equal(new ServerIdentityEvidence(Target, ServerIdentitySource.RuntimeVerification,
            ServerIdentityMatchState.ExactMatch), supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer);
        Assert.Equal(new WorkerExecutionVerificationRequest(Target, false), Assert.Single(process.VerificationRequests));
        Assert.Equal(WorkerExecutionStatus.Completed, (await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard)).Status);

        var info = Discovery(supervisor).CreateServerInfo();
        Assert.True(info.ReadyForMp);
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch, info.ConnectedSpatialAnalyzerVersionState);
        Assert.Equal(Target, info.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, info.ConnectedSpatialAnalyzerIdentity.Source);
        Assert.Equal(Api.RuntimeIdentityMatchState.ExactMatch, info.ConnectedSpatialAnalyzerIdentity.MatchState);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(OtherRelease)]
    public async Task ARuntimeMatchOverridesAnAbsentOrMismatchedAttestation(string? attestedConnected)
    {
        var process = new ScriptedWorkerProcess { ConnectedSpatialAnalyzerVersion = Target };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, attestedConnected));

        var result = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.True(result.Succeeded);
        Assert.True(supervisor.Current.ReadyForExecution);
        // A mismatched attestation is not a matching one: the worker learns only that.
        Assert.False(Assert.Single(process.VerificationRequests).MatchingConnectedSpatialAnalyzerAttestation);
        Assert.Equal(ServerIdentitySource.RuntimeVerification,
            supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
    }

    [Fact]
    public async Task ARuntimeMismatchIsRefusedEvenWithAMatchingAttestation()
    {
        var process = new ScriptedWorkerProcess(connectedAtReady: false) { ConnectedSpatialAnalyzerVersion = OtherRelease };
        await using var processScope = process.ConfigureAwait(true);
        // A configured interaction mode would be the first command after arming.
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target),
            interactionMode: SpatialAnalyzerInteractionMode.Silent);
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var result = await ConnectAsync(supervisor);

        Assert.False(result.Succeeded);
        var blocked = supervisor.Current;
        AssertHeldBack(blocked, "runtime-identity-not-ready");
        Assert.Equal(new ServerIdentityEvidence(OtherRelease, ServerIdentitySource.RuntimeVerification,
            ServerIdentityMatchState.Mismatch), blocked.RuntimeIdentity!.ConnectedSpatialAnalyzer);
        Assert.True(Assert.Single(process.VerificationRequests).MatchingConnectedSpatialAnalyzerAttestation);
        Assert.Empty(process.Commands);
        Assert.False(process.HasExited);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);

        var outcome = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);
        Assert.Equal(WorkerExecutionStatus.Unavailable, outcome.Status);
        Assert.Equal("runtime-identity-not-ready", outcome.DiagnosticCode);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, outcome.ExecutionDisposition);
        Assert.Empty(process.Commands);

        var info = Discovery(supervisor).CreateServerInfo();
        Assert.False(info.ReadyForMp);
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.VerifiedMismatch, info.ConnectedSpatialAnalyzerVersionState);
        Assert.Equal(OtherRelease, info.ConnectedSpatialAnalyzerVersion);
        Assert.Equal(Api.SpatialAnalyzerExecutionReadinessState.Unverified, info.SpatialAnalyzerExecutionReadinessState);

        // The attached generation cannot be verified again; only a new one can.
        await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectAsync(supervisor));
        Assert.Single(process.VerificationRequests);

        var stopped = await supervisor.StopAsync().WaitAsync(HangGuard);
        Assert.True(stopped.Succeeded);
        Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
        Assert.Contains(WorkerControlMessageKind.Stop, process.Received);
    }

    [Fact]
    public async Task APreConnectedStartWithAMismatchStaysSupervisedAndStoppable()
    {
        var clock = new HeartbeatTestClock();
        var process = new ScriptedWorkerProcess { ConnectedSpatialAnalyzerVersion = OtherRelease };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target), clock);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        // The worker is retained: a held-back attachment is not a start failure.
        Assert.True(started.Succeeded);
        AssertHeldBack(supervisor.Current, "runtime-identity-not-ready");
        Assert.True(supervisor.Current.AdmissionOpen);

        // A rescheduled heartbeat proves the iteration, and its Ping, has finished.
        await clock.TickAsync().WaitAsync(HangGuard);
        Assert.Contains(WorkerControlMessageKind.Ping, process.Received);
        AssertHeldBack(supervisor.Current, "runtime-identity-not-ready");
        Assert.False(process.HasExited);
        Assert.Empty(process.Commands);
        Assert.Single(process.VerificationRequests);

        Assert.True((await supervisor.StopAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.Equal(WorkerLifecycleState.Stopped, supervisor.Current.State);
        Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
        Assert.Equal(WorkerLifecycleFailure.None, supervisor.Current.LifecycleFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrecognizedTextFallsBackToAMatchingAttestationWithAValueFreeLog(bool attested)
    {
        var logger = new InteractionModeApplicationTests.CapturingLogger();
        var process = new ScriptedWorkerProcess();
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, attested ? Target : null), logger: logger);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.True(started.Succeeded);
        Assert.Equal(attested, supervisor.Current.ReadyForExecution);
        if (attested)
        {
            Assert.Equal(new ServerIdentityEvidence(Target, ServerIdentitySource.OperatorAttestation,
                ServerIdentityMatchState.ExactMatch), supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer);
        }
        else
        {
            AssertHeldBack(supervisor.Current, "runtime-identity-not-ready");
            Assert.Equal(ServerIdentitySource.Unavailable, supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
        }

        var entry = Assert.Single(logger.Entries, item => item.EventId.Id == 1204);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(attested, entry.Value("MatchingAttestationConfigured"));
        Assert.Equal(1, entry.Value("Generation"));
        Assert.Equal(["Generation", "MatchingAttestationConfigured", "{OriginalFormat}"],
            entry.State.Select(pair => pair.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ARecognizedVersionWritesNoUnrecognizedVersionLog()
    {
        var logger = new InteractionModeApplicationTests.CapturingLogger();
        var process = new ScriptedWorkerProcess { ConnectedSpatialAnalyzerVersion = Target };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, Target), logger: logger);

        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        Assert.DoesNotContain(logger.Entries, item => item.EventId.Id == 1204);
    }

    public static TheoryData<string> Contradictions => new()
    {
        // The worker armed although the version it read differs.
        "armed-mismatch",
        // The worker armed on unrecognized text although no matching attestation exists.
        "armed-unattested",
        // The worker held back an attachment the policy accepts.
        "held-back-match",
        // The reply replaced the activated SDK evidence of the generation.
        "activated-sdk-changed",
        // A readiness state that no verification ends in.
        "verifying-reply"
    };

    [Theory]
    [MemberData(nameof(Contradictions))]
    public async Task AReplyThatContradictsTheIdentityPolicyQuarantinesTheGeneration(string contradiction)
    {
        var process = new ScriptedWorkerProcess
        {
            ConnectedSpatialAnalyzerVersion = contradiction switch
            {
                "armed-mismatch" => OtherRelease,
                "armed-unattested" => null,
                _ => Target
            },
            TransformReply = reply => reply.Kind == WorkerControlMessageKind.ExecutionVerificationResult
                ? reply with { Connection = Contradict(reply.Connection!, contradiction) }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target,
                contradiction == "armed-unattested" ? null : Target));

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.False(started.Succeeded);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, supervisor.Current.LifecycleFailure);
        Assert.Equal(WorkerExecutionReadinessState.OperatorRecoveryRequired,
            supervisor.Current.Connection!.ExecutionReadinessState);
        Assert.True(process.HasExited);
        Assert.Empty(process.Commands);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
    }

    [Fact]
    public async Task ATypedSdkFaultAfterTheEvidenceEndsRetiresUnderThatFault()
    {
        var clock = new HeartbeatTestClock();
        var faulted = false;
        var process = new ScriptedWorkerProcess
        {
            ConnectedSpatialAnalyzerVersion = Target,
            // The worker ends the attachment's connected-SA evidence with the attachment.
            TransformReply = reply => faulted && reply.Kind == WorkerControlMessageKind.Pong
                ? reply with
                {
                    Connection = reply.Connection! with
                    {
                        State = WorkerConnectionState.Faulted,
                        ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
                        Failure = WorkerConnectionFailure.ProcessExited,
                        DiagnosticCode = "sdk-process-exited",
                        RuntimeIdentity = reply.Connection.RuntimeIdentity! with
                        {
                            ConnectedSpatialAnalyzer = new(null, WorkerRuntimeIdentityEvidenceSource.Unavailable)
                        }
                    }
                }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target), clock);
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.True(supervisor.Current.ReadyForExecution);

        faulted = true;
        await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
        await process.WaitForExitAsync().WaitAsync(HangGuard);

        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal("sdk-process-exited", supervisor.Current.DiagnosticCode);
        Assert.Equal(WorkerConnectionFailure.ProcessExited, supervisor.Current.Connection!.Failure);
        Assert.Equal(ServerIdentitySource.Unavailable,
            supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
    }

    [Fact]
    public async Task EvidenceIsClearedOnStopAndReplacement()
    {
        var clock = new HeartbeatTestClock();
        var invalidPong = false;
        var factory = new ScriptedWorkerProcessFactory(generation => new ScriptedWorkerProcess(
            connectedAtReady: generation == 1)
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => invalidPong && reply.Kind == WorkerControlMessageKind.Pong
                ? reply with { Connection = reply.Connection! with { ExecutionReadinessState = WorkerExecutionReadinessState.Unverified } }
                : reply
        });
        var supervisor = new WorkerProcessSupervisor(factory, LifecyclePolicy(),
            TestDurationClasses.SyntheticQuickPolicy(), clock,
            identityPolicy: ExactTargetIdentityPolicy.CreateForTesting(Target, Target));
        await using var supervisorScope = supervisor.ConfigureAwait(true);
        try
        {
            Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
            Assert.Equal(ServerIdentitySource.RuntimeVerification,
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);

            // Replacement: the new generation has not been probed and reports nothing.
            invalidPong = true;
            await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
            await factory.Generations[1].WaitForExitAsync().WaitAsync(HangGuard);
            Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
            invalidPong = false;
            Assert.True((await supervisor.RecoverSdkAsync(1).WaitAsync(HangGuard)).Succeeded);
            Assert.Equal(2, supervisor.Current.Generation);
            Assert.Equal(ServerIdentitySource.Unavailable,
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);

            // Stop: the stopped server reports no connected-SA evidence.
            Assert.True((await ConnectAsync(supervisor, generation: 2)).Succeeded);
            Assert.Equal(Target, supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Version);
            Assert.True((await supervisor.StopAsync().WaitAsync(HangGuard)).Succeeded);
            Assert.Null(supervisor.Current.Connection);
            Assert.Equal(ServerIdentitySource.Unavailable,
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
        }
        finally
        {
            foreach (var generation in factory.Generations.Values)
            {
                await generation.DisposeAsync().ConfigureAwait(true);
            }
        }
    }

    // The probe is worker-internal: a deny override on the public Make a System String
    // operation, which reads the same SA Version string, never reaches it.
    [Fact]
    public async Task DenyingThePublicMakeSystemStringLeavesTheInternalProbeUnaffected()
    {
        var process = new ScriptedWorkerProcess { ConnectedSpatialAnalyzerVersion = Target };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target));
        var policy = OperationPolicyTests.CreatePolicy(profile: "standard",
            settings: new() { ["Overrides:construction_operations:make_system_string"] = "deny" });
        var executor = new PolicyEnforcingWorkerCommandExecutor(supervisor, supervisor, policy,
            new OperationAuditLogger(NullLogger<OperationAuditLogger>.Instance));

        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.True(supervisor.Current.ReadyForExecution);
        Assert.Single(process.VerificationRequests);

        var denied = await executor.ExecuteAsync(MakeSystemStringOperation.CreateCommand(
            new Api.MakeSystemStringRequest { StringContent = Api.SystemString.SaVersion })).WaitAsync(HangGuard);

        Assert.Equal(WorkerExecutionStatus.PolicyDenied, denied.Status);
        Assert.Equal(WorkerExecutionDisposition.NotStarted, denied.ExecutionDisposition);
        Assert.Empty(process.Commands);
        Assert.True(supervisor.Current.ReadyForExecution);
    }

    // P1 (#492 review): a typed SDK fault ends the attachment, and the worker clears its
    // connected-SA version with it. The reply still proves its disposition.
    [Theory]
    [InlineData("completed")]
    [InlineData("not-started")]
    public async Task ATypedSdkFaultReplyThatEndsTheEvidenceKeepsItsKnownDisposition(string outcome)
    {
        var process = new ScriptedWorkerProcess
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply with
                {
                    ExecutionResponse = outcome == "completed"
                        ? new(WorkerExecutionResponseStatus.Completed, ScriptedWorkerProcess.Completed(2),
                            Ended(response.Connection), DiagnosticCode: null)
                        : new(WorkerExecutionResponseStatus.Unavailable, Execution: null,
                            Ended(response.Connection), "sdk-connection-not-ready")
                })
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target));
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.True(supervisor.Current.ReadyForExecution);

        var result = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        var expected = outcome == "completed"
            ? WorkerExecutionDisposition.Completed
            : WorkerExecutionDisposition.NotStarted;
        Assert.Equal(expected, result.ExecutionDisposition);
        Assert.Equal(outcome == "completed" ? 2 : null, result.Execution?.MpResultCode);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal("sdk-process-exited", supervisor.Current.DiagnosticCode);
        Assert.Equal(WorkerIncidentKind.SdkProcessExited, supervisor.Current.LastIncident?.Kind);
        Assert.Equal(expected, supervisor.Current.LastIncident?.ExecutionDisposition);
        Assert.Equal(ServerIdentitySource.Unavailable,
            supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
        Assert.True(process.HasExited);
    }

    // Only that one transition is admitted: any other change of identity in an
    // execution reply is still invalid data with an unknown outcome.
    [Theory]
    [InlineData("other-connected-version")]
    [InlineData("other-activated-sdk")]
    [InlineData("fault-without-failure")]
    [InlineData("connected-without-evidence")]
    public async Task AnyOtherIdentityChangeInAnExecutionReplyStaysInvalid(string change)
    {
        var process = new ScriptedWorkerProcess
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply with
                {
                    ExecutionResponse = new(WorkerExecutionResponseStatus.Completed, ScriptedWorkerProcess.Completed(2),
                        change switch
                        {
                            "other-connected-version" => Ended(response.Connection) with
                            {
                                RuntimeIdentity = response.Connection.RuntimeIdentity! with
                                {
                                    ConnectedSpatialAnalyzer = new(OtherRelease, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                                }
                            },
                            "other-activated-sdk" => Ended(response.Connection) with
                            {
                                RuntimeIdentity = Ended(response.Connection).RuntimeIdentity! with
                                {
                                    ActivatedSdk = new(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                                }
                            },
                            "fault-without-failure" => Ended(response.Connection) with { Failure = WorkerConnectionFailure.None },
                            _ => response.Connection with
                            {
                                RuntimeIdentity = Ended(response.Connection).RuntimeIdentity
                            }
                        }, DiagnosticCode: null)
                })
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target));
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);

        var result = await supervisor.ExecuteAsync(Command).WaitAsync(HangGuard);

        Assert.Equal(WorkerExecutionDisposition.StartedOutcomeUnknown, result.ExecutionDisposition);
        Assert.Equal("worker-execution-control-failed", supervisor.Current.DiagnosticCode);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
    }

    [Fact]
    public async Task AnInteractionModeReplyThatEndsTheEvidenceRetiresUnderTheSdkFault()
    {
        var process = new ScriptedWorkerProcess
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => reply.ExecutionResponse is { } response
                ? RoundTrip(reply with
                {
                    ExecutionResponse = new(WorkerExecutionResponseStatus.Completed, ScriptedWorkerProcess.Completed(2),
                        Ended(response.Connection), DiagnosticCode: null)
                })
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target),
            interactionMode: SpatialAnalyzerInteractionMode.Silent);

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);

        Assert.False(started.Succeeded);
        Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
        Assert.Equal("sdk-process-exited", supervisor.Current.DiagnosticCode);
        Assert.Equal(WorkerLifecycleFailure.ReadinessFailed, supervisor.Current.LifecycleFailure);
        Assert.Equal(WorkerIncidentKind.SdkProcessExited, supervisor.Current.LastIncident?.Kind);
        Assert.Equal(WorkerExecutionDisposition.Completed, supervisor.Current.LastIncident?.ExecutionDisposition);
        Assert.Equal(WorkerConnectionFailure.ProcessExited, supervisor.Current.Connection!.Failure);
        Assert.DoesNotContain(supervisor.History, snapshot => snapshot.ReadyForExecution);
        Assert.Equal("utility_operations.set_interaction_mode", Assert.Single(process.Commands).OperationId);
        var lifecycle = SpatialAnalyzerSdkLifecycleStateProjection.ToPublicState(supervisor.Current);
        Assert.Equal(SpatialAnalyzerSdkState.Faulted, lifecycle.SdkState);
        Assert.Equal(SpatialAnalyzerSdkRecoveryState.OperatorActionRequired, lifecycle.RecoveryState);
        Assert.Equal(lifecycle.SdkGeneration, lifecycle.LastIncident.SdkGeneration);
        Assert.True(Cli.Engine.BridgeEngine.NeedsOperator(lifecycle, lifecycle.LastIncident));
    }

    // P2 (#492 review): only the readiness probe reads the connected SA version. A claim
    // in Ready or in a Connect reply is refused and never published.
    [Theory]
    [InlineData("ready")]
    [InlineData("connect-succeeded")]
    [InlineData("connect-failed")]
    public async Task AConnectedSaClaimBeforeTheProbeIsRejectedAndNeverPublished(string boundary)
    {
        var premature = new WorkerRuntimeIdentitySnapshot(
            new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable),
            new(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified));
        var process = new ScriptedWorkerProcess(connectedAtReady: boundary == "ready",
            readyIdentity: boundary == "ready" ? premature : null)
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => reply.Kind == WorkerControlMessageKind.ConnectionResult
                ? RoundTrip(reply with
                {
                    Connection = boundary == "connect-failed"
                        ? reply.Connection! with
                        {
                            State = WorkerConnectionState.Faulted,
                            Failure = WorkerConnectionFailure.ConnectFailed,
                            DiagnosticCode = "connect-ex-failed",
                            RuntimeIdentity = premature
                        }
                        : reply.Connection! with { RuntimeIdentity = premature }
                })
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        // No connected-SA attestation: any published version could only be the claim.
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target));

        var started = await supervisor.StartAsync().WaitAsync(HangGuard);
        if (boundary == "ready")
        {
            Assert.False(started.Succeeded);
            Assert.Equal("worker-startup-failed", supervisor.Current.DiagnosticCode);
        }
        else
        {
            Assert.True(started.Succeeded);
            var connected = await ConnectAsync(supervisor);
            Assert.False(connected.Succeeded);
            Assert.Equal("sdk-connection-control-failed", supervisor.Current.DiagnosticCode);
        }

        Assert.Empty(process.VerificationRequests);
        Assert.DoesNotContain(supervisor.History, snapshot =>
            snapshot.RuntimeIdentity?.ConnectedSpatialAnalyzer.Source == ServerIdentitySource.RuntimeVerification);
        var info = Discovery(supervisor).CreateServerInfo();
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.Unavailable, info.ConnectedSpatialAnalyzerVersionState);
        Assert.False(info.HasConnectedSpatialAnalyzerVersion);
    }

    // P2 (#492 review): when the attachment ends with the worker, the published state
    // drops the connected-SA version; earlier snapshots keep what was observed.
    [Theory]
    [InlineData("worker-exited")]
    [InlineData("worker-exited-during-execution")]
    [InlineData("worker-invalid-heartbeat")]
    public async Task ARetiredGenerationNoLongerPublishesTheConnectedVersion(string ending)
    {
        var clock = new HeartbeatTestClock();
        var invalidPong = false;
        var process = new ScriptedWorkerProcess(execute: _ => ending == "worker-exited-during-execution" ? null : Completed(2))
        {
            ConnectedSpatialAnalyzerVersion = Target,
            TransformReply = reply => invalidPong && reply.Kind == WorkerControlMessageKind.Pong
                ? reply with { Connection = reply.Connection! with { ExecutionReadinessState = WorkerExecutionReadinessState.Unverified } }
                : reply
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target), clock);
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch,
            Discovery(supervisor).CreateServerInfo().ConnectedSpatialAnalyzerVersionState);

        switch (ending)
        {
            case "worker-exited":
                // The worker dies without a final snapshot; the heartbeat finds it gone.
                await process.DisposeAsync().ConfigureAwait(true);
                await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
                break;
            case "worker-exited-during-execution":
                var execution = supervisor.ExecuteAsync(Command);
                await process.Held.WaitAsync(HangGuard);
                await process.DisposeAsync().ConfigureAwait(true);
                Assert.Equal(WorkerExecutionDisposition.StartedOutcomeUnknown,
                    (await execution.WaitAsync(HangGuard)).ExecutionDisposition);
                break;
            default:
                invalidPong = true;
                await clock.FireNextAsync(HeartbeatInterval).WaitAsync(HangGuard);
                break;
        }

        Assert.True(SpinWait.SpinUntil(() => supervisor.Current.State == WorkerLifecycleState.Degraded, HangGuard));
        Assert.Equal(ending, supervisor.Current.DiagnosticCode);
        Assert.Equal(ServerIdentitySource.Unavailable, supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
        Assert.Null(supervisor.Current.Connection!.RuntimeIdentity!.ConnectedSpatialAnalyzer.Version);
        var info = Discovery(supervisor).CreateServerInfo();
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.Unavailable, info.ConnectedSpatialAnalyzerVersionState);
        Assert.False(info.HasConnectedSpatialAnalyzerVersion);
        // The history still records what the live attachment reported.
        Assert.Contains(supervisor.History, snapshot =>
            snapshot.RuntimeIdentity?.ConnectedSpatialAnalyzer.Source == ServerIdentitySource.RuntimeVerification);
    }

    // Round 2 (#492 review): the worker disposes its SDK connection before it
    // acknowledges Stop, and the supervisor then waits for the process to exit. In that
    // window discovery must not report the ended attachment's version.
    [Theory]
    [InlineData(Target)]
    [InlineData(OtherRelease)]
    public async Task StoppingDropsTheConnectedVersionWhileTheProcessIsStillExiting(string version)
    {
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var process = new ScriptedWorkerProcess { ConnectedSpatialAnalyzerVersion = version, ExitAfterStop = exit.Task };
        await using var processScope = process.ConfigureAwait(true);
        // No connected-SA attestation: a version in discovery could only be the probe's.
        await using var supervisor = CreateSupervisor(process, ExactTargetIdentityPolicy.CreateForTesting(Target, Target));
        Assert.True((await supervisor.StartAsync().WaitAsync(HangGuard)).Succeeded);
        Assert.Equal(version == Target
                ? Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch
                : Api.ConnectedSpatialAnalyzerVersionState.VerifiedMismatch,
            Discovery(supervisor).CreateServerInfo().ConnectedSpatialAnalyzerVersionState);

        var stop = supervisor.StopAsync();
        try
        {
            // The worker has acknowledged Stop; its process has not exited.
            Assert.True(SpinWait.SpinUntil(() => process.Received.Contains(WorkerControlMessageKind.Stop), HangGuard));
            Assert.False(process.HasExited);
            Assert.False(stop.IsCompleted);

            Assert.Equal(WorkerLifecycleState.Stopping, supervisor.Current.State);
            Assert.Equal(ServerIdentitySource.Unavailable,
                supervisor.Current.RuntimeIdentity!.ConnectedSpatialAnalyzer.Source);
            var info = Discovery(supervisor).CreateServerInfo();
            Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.Unavailable, info.ConnectedSpatialAnalyzerVersionState);
            Assert.False(info.HasConnectedSpatialAnalyzerVersion);
            Assert.False(info.ReadyForMp);
        }
        finally
        {
            exit.TrySetResult();
        }

        Assert.True((await stop.WaitAsync(HangGuard)).Succeeded);
        Assert.Equal(WorkerLifecycleState.Stopped, supervisor.Current.State);
        Assert.Equal(WorkerTerminationKind.Graceful, supervisor.Current.LastTermination);
    }

    // P3 (#492 review): what the CLI's status shows is GetServerInfo, which it passes
    // through unchanged. Over a real gRPC channel from the production discovery service,
    // the probe's text never appears: unrecognized text publishes no version, and a
    // worker that leaks the raw text is refused at the pipe or by the policy. In the
    // armed cases the armed-mismatch check would also refuse the reply; the held cases
    // (round 2) send a Connected + Unverified reply whose decision agrees with the
    // policy, so only the syntax validation, in the pipe codec or the policy, keeps the
    // raw text out of discovery.
    [Theory]
    [InlineData("unrecognized", false)]
    [InlineData("unrecognized", true)]
    [InlineData("leaked-through-pipe", true)]
    [InlineData("leaked-past-pipe", true)]
    [InlineData("held-leaked-through-pipe", false)]
    [InlineData("held-leaked-past-pipe", false)]
    [InlineData("held-leaked-past-pipe", true)]
    public async Task GetServerInfoNeverCarriesTheProbeText(string worker, bool attested)
    {
        ArgumentNullException.ThrowIfNull(worker);
        const string RawText = "SA 2026.1.0529.7 ( x64 )";
        var process = new ScriptedWorkerProcess
        {
            // A held worker reads another release, so its own decision is Unverified.
            ConnectedSpatialAnalyzerVersion = worker == "unrecognized" ? null
                : worker.StartsWith("held", StringComparison.Ordinal) ? OtherRelease : Target,
            TransformReply = reply =>
            {
                if (worker == "unrecognized" || reply.Kind != WorkerControlMessageKind.ExecutionVerificationResult)
                    return reply;
                var leaked = reply with
                {
                    Connection = reply.Connection! with
                    {
                        RuntimeIdentity = reply.Connection.RuntimeIdentity! with
                        {
                            ConnectedSpatialAnalyzer = new(RawText, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                        }
                    }
                };
                // Through the production encoder, which refuses to write it.
                return worker.EndsWith("through-pipe", StringComparison.Ordinal) ? RoundTrip(leaked) : leaked;
            }
        };
        await using var processScope = process.ConfigureAwait(true);
        await using var supervisor = CreateSupervisor(process,
            ExactTargetIdentityPolicy.CreateForTesting(Target, Target, attested ? Target : null));
        await supervisor.StartAsync().WaitAsync(HangGuard);
        var host = await GrpcTestHost.StartDiscoveryAsync(Discovery(supervisor));
        await using var hostScope = host.ConfigureAwait(true);

        var info = await new Api.DiscoveryService.DiscoveryServiceClient(host.Channel)
            .GetServerInfoAsync(new Api.GetServerInfoRequest());

        var json = Google.Protobuf.JsonFormatter.Default.Format(info);
        Assert.DoesNotContain("( x64 )", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SA 2026", json, StringComparison.Ordinal);
        foreach (var version in new[] { info.ConnectedSpatialAnalyzerIdentity.Version, info.ConnectedSpatialAnalyzerVersion })
        {
            Assert.True(version.Length == 0 || WorkerSpatialAnalyzerVersion.IsCanonical(version), version);
        }

        Assert.NotEqual(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, info.ConnectedSpatialAnalyzerIdentity.Source);
        Assert.Equal(attested && worker == "unrecognized", info.ReadyForMp);
        if (worker != "unrecognized")
        {
            Assert.Equal(WorkerLifecycleState.Degraded, supervisor.Current.State);
            Assert.Empty(process.Commands);
        }
    }

    // The worker reports the end of the attachment: SDK process gone, connected-SA
    // version cleared with it, activated SDK unchanged.
    private static WorkerConnectionSnapshot Ended(WorkerConnectionSnapshot connection) =>
        connection with
        {
            State = WorkerConnectionState.Faulted,
            ExecutionReadinessState = WorkerExecutionReadinessState.Unverified,
            Failure = WorkerConnectionFailure.ProcessExited,
            DiagnosticCode = "sdk-process-exited",
            RuntimeIdentity = connection.RuntimeIdentity! with
            {
                ConnectedSpatialAnalyzer = new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable)
            }
        };

    private static WorkerMpExecutionResult Completed(int code) => ScriptedWorkerProcess.Completed(code);

    // Each scripted reply passes the production encoder and decoder.
    private static WorkerControlMessage RoundTrip(WorkerControlMessage reply)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        channel.Send(reply);
        stream.Position = 0;
        return channel.Receive();
    }

    private static void AssertHeldBack(WorkerLifecycleSnapshot snapshot, string lifecycleDiagnostic)
    {
        Assert.Equal(WorkerLifecycleState.Ready, snapshot.State);
        Assert.Equal(WorkerLifecycleFailure.IdentityRejected, snapshot.LifecycleFailure);
        Assert.Equal(lifecycleDiagnostic, snapshot.DiagnosticCode);
        Assert.Equal(WorkerConnectionState.Connected, snapshot.Connection!.State);
        Assert.Equal(WorkerConnectionFailure.None, snapshot.Connection.Failure);
        Assert.Equal(WorkerExecutionReadinessState.Unverified, snapshot.Connection.ExecutionReadinessState);
        Assert.Equal("runtime-identity-not-ready", snapshot.Connection.DiagnosticCode);
        Assert.False(snapshot.ReadyForExecution);
        Assert.False(snapshot.RuntimeIdentity!.AllowsExecution);
    }

    private static WorkerConnectionSnapshot Contradict(WorkerConnectionSnapshot connection, string contradiction) =>
        contradiction switch
        {
            "armed-mismatch" or "armed-unattested" => connection with
            {
                ExecutionReadinessState = WorkerExecutionReadinessState.ExecutionReady
            },
            "held-back-match" => connection with
            {
                ExecutionReadinessState = WorkerExecutionReadinessState.Unverified
            },
            "activated-sdk-changed" => connection with
            {
                RuntimeIdentity = connection.RuntimeIdentity! with
                {
                    ActivatedSdk = new(Target, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
                }
            },
            _ => connection with { ExecutionReadinessState = WorkerExecutionReadinessState.Verifying }
        };

    private static Task<WorkerLifecycleResult> ConnectAsync(WorkerProcessSupervisor supervisor, int generation = 1) =>
        supervisor.ConnectAsync(generation, new LifecycleAcceptance(CancellationToken.None), null).WaitAsync(HangGuard);

    private static ServerDiscoveryService Discovery(WorkerProcessSupervisor supervisor) =>
        new(supervisor, new BuildIdentity(), OperationPolicyTests.CreatePolicy(profile: "standard"));

    private static WorkerLifecyclePolicy LifecyclePolicy() =>
        new(HeartbeatInterval, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3),
            readinessProbeTimeout: TimeSpan.FromSeconds(3));

    private static WorkerProcessSupervisor CreateSupervisor(
        ScriptedWorkerProcess process,
        ExactTargetIdentityPolicy identityPolicy,
        TimeProvider? clock = null,
        SpatialAnalyzerInteractionMode interactionMode = SpatialAnalyzerInteractionMode.Unchanged,
        ILogger<WorkerProcessSupervisor>? logger = null) =>
        new(new ScriptedWorkerProcessFactory(_ => process), LifecyclePolicy(),
            TestDurationClasses.SyntheticQuickPolicy(), clock ?? new HeartbeatTestClock(), logger,
            identityPolicy: identityPolicy, interactionMode: interactionMode);

    private sealed class BuildIdentity : IServerBuildIdentityProvider
    {
        public Api.VersionCoordinates CreateVersionCoordinates() =>
            new()
            {
                BriosaVersion = "0.1.0-test",
                ProtocolPackage = "briosa",
                SpatialAnalyzerTarget = Target,
                InteropFingerprint = "sha256:test"
            };
    }
}
