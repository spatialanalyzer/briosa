using Google.Protobuf;
using Grpc.Core;
using Api = global::Briosa;
using Peer = Briosa.LicensedProbes.Tests.SilentReleaseSessionPeer;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// The release session around the Silent regression sweep (#619) against an in-memory server: the two
/// identity checks, the conditions for the one restore, and how every other ending withholds it.
/// Nothing here connects to a server, the SDK or SpatialAnalyzer.
/// </summary>
public sealed class SilentReleaseSessionTests
{
    private const string OtherRelease = "2025.2.0101.1";
    private const string ErrorTrailer = "briosa-operation-error-bin";

    // The reads of one identity check.
    private const int Reads = 4;

    private static readonly string[] Phases = ["preflight", "sweep", "before-restore", "restore", "complete"];
    private static readonly SilentReleasePackage Package = new(SilentReleaseShipped.ReleaseRevision, new string('A', 64));

    [Theory]
    [InlineData(Api.SaInteractionMode.Manual)]
    [InlineData(Api.SaInteractionMode.Automatic)]
    public async Task RestoresTheSuppliedModeOnceAfterTheSweepAndASecondIdentityCheck(Api.SaInteractionMode mode)
    {
        var peer = new Peer();

        var result = await RunAsync(peer, mode);

        Assert.True(result.Passed);
        Assert.Null(result.Reason);
        Assert.Equal(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, result.SdkEvidence);
        Assert.Equal(SilentRegressionDecision.Accepted, result.Restore);
        Assert.Equal(SilentRegressionSweep.Steps, result.Sweep!.Records.Select(static record => record.Step));
        Assert.All(result.Sweep.Records, static record => Assert.Equal(SilentRegressionDecision.Accepted, record.Decision));
        Assert.Equal(
            [.. Peer.IdentityReads, .. peer.Job.Calls.Select(static call => call.Method), .. Peer.IdentityReads, Peer.Restore],
            peer.Calls.Select(static call => call.Method));
        Assert.Equal(SilentRegressionSweep.RequiredMethods.Order(StringComparer.Ordinal),
            peer.Job.Calls.Select(static call => call.Method).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(new Api.SetInteractionModeRequest
        {
            SaInteractionMode = mode,
            MeasurementPlanInteractionMode = Api.MpInteractionMode.HaltOnFailureOrPartialSuccess,
            MeasurementPlanDialogInteractionMode = Api.MpDialogInteractionMode.AllowApplicationInteraction
        }, peer.Calls[^1].Request);
        Assert.All(peer.Calls.Where(static call => call.Method == Peer.Capabilities),
            static call => Assert.Equal(new Api.ListCapabilitiesRequest(), call.Request));
    }

    /// <summary>
    /// The unmodified standard profile admits the operation but refuses the option on the restore request.
    /// </summary>
    [Theory]
    [InlineData(Api.SaInteractionMode.Manual)]
    [InlineData(Api.SaInteractionMode.Automatic)]
    public async Task DoesNotStartASweepWhoseRestoreTheAcceptedPolicyDenies(Api.SaInteractionMode mode)
    {
        var standard = SilentReleaseShipped.Capabilities(("Profile", "standard"));
        var restore = Assert.Single(standard.Operations, static op => op.FullyQualifiedMethod == Peer.Restore);
        Assert.Equal(Api.OperationAdmission.Admitted, restore.Admission);
        Assert.Equal(Api.OperationAdmission.DeniedProfile, Assert.Single(restore.RequestOptions.Options).Admission);
        var peer = new Peer
        {
            Alter = (_, reply) =>
            {
                if (reply is Api.ListCapabilitiesResponse capabilities)
                {
                    capabilities.PolicyFingerprint = standard.PolicyFingerprint;
                    SilentRegressionFaults.Replace(capabilities.Operations, standard.Operations);
                }
            }
        };
        AssertRefused(peer, await RunAsync(peer, mode), reads: 2);
    }

    /// <summary>The fake is only evidence if its healthy answers are those of the shipped server.</summary>
    [Fact]
    public void TheHealthyAnswersAreWhatTheShippedServerSends()
    {
        var healthy = new SilentReleaseObservation();
        Assert.Equal(new Api.SpatialAnalyzerSdkLifecycleState
        {
            StateRevision = 9,
            SdkState = Api.SpatialAnalyzerSdkState.Ready,
            SdkGeneration = 3,
            ApplicationGeneration = 2,
            ConnectionState = Api.SpatialAnalyzerConnectionState.Connected,
            ExecutionReadinessState = Api.SpatialAnalyzerExecutionReadinessState.ExecutionReady,
            ReadyForMp = true,
            RecoveryState = Api.SpatialAnalyzerSdkRecoveryState.NotRequired,
            DiagnosticCode = "worker-execution-ready"
        }, SilentReleaseShipped.SdkState(healthy).State);

        var info = SilentReleaseShipped.ServerInfo(healthy);
        Assert.Equal(new Api.CompatibilityContract { Major = 4, Revision = 0 }, info.Compatibility);
        Assert.Equal(ProbeTarget.SpatialAnalyzerTarget, info.Version.SpatialAnalyzerTarget);
        Assert.Equal(Api.ConfiguredSpatialAnalyzerInteractionMode.Silent, info.ConfiguredSpatialAnalyzerInteractionMode);
        Assert.Equal(Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch, info.ConnectedSpatialAnalyzerVersionState);
        Assert.Equal(new Api.RuntimeIdentityEvidence
        {
            Version = ProbeTarget.SpatialAnalyzerTarget,
            Source = Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
            MatchState = Api.RuntimeIdentityMatchState.ExactMatch
        }, info.ActivatedSdkIdentity);
        Assert.Equal(info.ActivatedSdkIdentity, info.ConnectedSpatialAnalyzerIdentity);

        var capabilities = SilentReleaseShipped.Capabilities();
        Assert.Equal("standard", capabilities.AdmissionProfile);
        Assert.Equal(SilentReleaseShipped.ReleaseFingerprint, capabilities.PolicyFingerprint);
        Assert.Equal(SilentReleaseShipped.ReleaseFingerprint, SilentReleaseSession.ReleasePolicy);
        Assert.All(SilentRegressionSweep.RequiredMethods.Append(Peer.Restore), method =>
        {
            var operation = Assert.Single(capabilities.Operations, item => item.FullyQualifiedMethod == method);
            Assert.Equal(SilentRegressionShipped.OperationId(method), operation.OperationId);
            Assert.Equal(Api.OperationAdmission.Admitted, operation.Admission);
        });

        Assert.Equal((Api.MpInteractionMode.HaltOnFailureOrPartialSuccess, Api.MpDialogInteractionMode.AllowApplicationInteraction),
            SilentReleaseShipped.InteractionModePair);

        // The method names the peer answers are written out; these are the ones in the protocol.
        var published = new[] { Api.DiscoveryService.Descriptor, Api.SpatialAnalyzerLifecycle.Descriptor, Api.SpatialAnalyzerSdkLifecycle.Descriptor }
            .SelectMany(static service => service.Methods.Select(method => $"/{service.FullName}/{method.Name}")).ToArray();
        Assert.All(Peer.IdentityReads, method => Assert.Contains(method, published));
    }

    [Theory]
    [InlineData(0, 3, Api.SaInteractionMode.Manual)]
    [InlineData(-1, 3, Api.SaInteractionMode.Manual)]
    [InlineData(2, 0, Api.SaInteractionMode.Manual)]
    [InlineData(2, -1, Api.SaInteractionMode.Manual)]
    [InlineData(2, 3, Api.SaInteractionMode.Silent)]
    [InlineData(2, 3, Api.SaInteractionMode.Unspecified)]
    [InlineData(2, 3, (Api.SaInteractionMode)99)]
    public async Task SendsNothingForAnExpectationItCannotCheck(int application, int sdk, Api.SaInteractionMode mode)
    {
        var peer = new Peer();

        AssertRefused(peer, await RunAsync(peer, mode, application: application, sdk: sdk), reads: 0);
    }

    // Evidence as the shipped identity policy decides it, whether an attested SDK is allowed, and the accepted source.
    private static readonly Dictionary<string, (SilentReleaseObservation Seen, bool AllowAttestedSdk, Api.RuntimeIdentityEvidenceSource? Accepted)> Evidence =
        new(StringComparer.Ordinal)
        {
            ["runtime SDK"] = (new(), false, Api.RuntimeIdentityEvidenceSource.RuntimeVerification),
            ["runtime SDK where an attested one is allowed"] = (new(), true, Api.RuntimeIdentityEvidenceSource.RuntimeVerification),
            ["runtime versions beside attestations of another release"] =
                (new() { SdkAttestedVersion = OtherRelease, SaAttestedVersion = OtherRelease }, false, Api.RuntimeIdentityEvidenceSource.RuntimeVerification),
            ["attested SDK, allowed"] =
                (new() { SdkRuntimeVersion = null, SdkAttestedVersion = SilentReleaseShipped.Target }, true, Api.RuntimeIdentityEvidenceSource.OperatorAttestation),
            ["attested SDK, not allowed"] = (new() { SdkRuntimeVersion = null, SdkAttestedVersion = SilentReleaseShipped.Target }, false, null),
            ["attested SDK of another release"] = (new() { SdkRuntimeVersion = null, SdkAttestedVersion = OtherRelease }, true, null),
            ["runtime SDK of another release beside a matching attestation"] =
                (new() { SdkRuntimeVersion = OtherRelease, SdkAttestedVersion = SilentReleaseShipped.Target }, true, null),
            ["no SDK evidence"] = (new() { SdkRuntimeVersion = null }, true, null),
            ["attested SA"] = (new() { SaRuntimeVersion = null, SaAttestedVersion = SilentReleaseShipped.Target }, true, null),
            ["attested SDK and SA"] = (new()
            {
                SdkRuntimeVersion = null,
                SdkAttestedVersion = SilentReleaseShipped.Target,
                SaRuntimeVersion = null,
                SaAttestedVersion = SilentReleaseShipped.Target
            }, true, null),
            ["runtime SA of another release beside a matching attestation"] =
                (new() { SaRuntimeVersion = OtherRelease, SaAttestedVersion = SilentReleaseShipped.Target }, true, null),
            ["no SA evidence"] = (new() { SaRuntimeVersion = null }, true, null)
        };

    public static TheoryData<string> EvidenceNames => [.. Evidence.Keys];

    [Theory]
    [MemberData(nameof(EvidenceNames))]
    public async Task AcceptsOnlyARuntimeSaAndARuntimeOrAnAllowedAttestedSdk(string name)
    {
        var (seen, allowed, accepted) = Evidence[name];
        var peer = new Peer { Observe = _ => seen };

        var result = await RunAsync(peer, allowAttestedSdk: allowed);

        if (accepted is null)
        {
            AssertRefused(peer, result, reads: 1);
            return;
        }

        Assert.True(result.Passed);
        Assert.Equal(accepted, result.SdkEvidence);
    }

    // One contradiction in an otherwise healthy answer, and the read that has to see it.
    private static readonly Dictionary<string, (string Method, Action<IMessage> Change)> Contradictions = new(StringComparer.Ordinal)
    {
        ["no version"] = Info(static r => r.Version = null),
        ["another protocol package"] = Info(static r => r.Version.ProtocolPackage = "briosa.v2"),
        ["another target"] = Info(static r => r.Version.SpatialAnalyzerTarget = OtherRelease),
        ["another server version"] = Info(static r => r.Version.BriosaVersion = "0.14.1"),
        ["a development build of the version"] = Info(static r => r.Version.BriosaVersion += "+" + SilentReleaseShipped.ReleaseRevision),
        ["another interop fingerprint"] = Info(static r => r.Version.InteropFingerprint = "sha256:" + new string('0', 64)),
        ["another source revision"] = Info(static r => r.Version.SourceRevision = new string('0', 40)),
        ["no source revision"] = Info(static r => r.Version.SourceRevision = string.Empty),
        ["no contract"] = Info(static r => r.Compatibility = null),
        ["another contract major"] = Info(static r => r.Compatibility.Major = 3),
        ["another contract revision"] = Info(static r => r.Compatibility.Revision = 1),
        ["configured mode unspecified"] = Info(static r => r.ConfiguredSpatialAnalyzerInteractionMode = 0),
        ["configured mode Unchanged"] = Info(static r => r.ConfiguredSpatialAnalyzerInteractionMode = Api.ConfiguredSpatialAnalyzerInteractionMode.Unchanged),
        ["configured mode Automatic"] = Info(static r => r.ConfiguredSpatialAnalyzerInteractionMode = Api.ConfiguredSpatialAnalyzerInteractionMode.Automatic),
        ["configured mode Manual"] = Info(static r => r.ConfiguredSpatialAnalyzerInteractionMode = Api.ConfiguredSpatialAnalyzerInteractionMode.Manual),
        ["isolation unspecified"] = Info(static r => r.TargetIsolationMode = 0),
        ["lease isolation"] = Info(static r => r.TargetIsolationMode = Api.TargetIsolationMode.LeaseIsolated),
        ["worker degraded"] = Info(static r => r.WorkerState = Api.WorkerRuntimeState.Degraded),
        ["worker stopping"] = Info(static r => r.WorkerState = Api.WorkerRuntimeState.Stopping),
        ["server not ready"] = Info(static r => r.ReadyForMp = false),
        ["server connection faulted"] = Info(static r => r.SpatialAnalyzerConnectionState = Api.SpatialAnalyzerConnectionState.Faulted),
        ["server readiness verifying"] = Info(static r =>
            r.SpatialAnalyzerExecutionReadinessState = Api.SpatialAnalyzerExecutionReadinessState.Verifying),
        ["another client suspected"] = Info(static r =>
            r.SpatialAnalyzerExecutionReadinessState = Api.SpatialAnalyzerExecutionReadinessState.CompetingClientSuspected),
        ["no SA version"] = Info(static r => r.ClearConnectedSpatialAnalyzerVersion()),
        ["another SA version"] = Info(static r => r.ConnectedSpatialAnalyzerVersion = OtherRelease),
        ["SA version state attested"] = Info(static r =>
            r.ConnectedSpatialAnalyzerVersionState = Api.ConnectedSpatialAnalyzerVersionState.OperatorAttestedMatch),
        ["SA version state mismatch"] = Info(static r =>
            r.ConnectedSpatialAnalyzerVersionState = Api.ConnectedSpatialAnalyzerVersionState.VerifiedMismatch),
        ["no SA identity"] = Info(static r => r.ConnectedSpatialAnalyzerIdentity = null),
        ["SA identity attested"] = Info(static r =>
            r.ConnectedSpatialAnalyzerIdentity.Source = Api.RuntimeIdentityEvidenceSource.OperatorAttestation),
        ["SA identity without a version"] = Info(static r => r.ConnectedSpatialAnalyzerIdentity.ClearVersion()),
        ["SA identity of another release"] = Info(static r => r.ConnectedSpatialAnalyzerIdentity.Version = OtherRelease),
        ["SA identity mismatch"] = Info(static r => r.ConnectedSpatialAnalyzerIdentity.MatchState = Api.RuntimeIdentityMatchState.Mismatch),
        ["no SDK identity"] = Info(static r => r.ActivatedSdkIdentity = null),
        ["SDK identity source unspecified"] = Info(static r => r.ActivatedSdkIdentity.Source = 0),
        ["SDK identity source unavailable"] = Info(static r => r.ActivatedSdkIdentity.Source = Api.RuntimeIdentityEvidenceSource.Unavailable),
        ["SDK identity without a version"] = Info(static r => r.ActivatedSdkIdentity.ClearVersion()),
        ["SDK identity of another release"] = Info(static r => r.ActivatedSdkIdentity.Version = OtherRelease),
        ["SDK identity mismatch"] = Info(static r => r.ActivatedSdkIdentity.MatchState = Api.RuntimeIdentityMatchState.Mismatch),

        ["unmodified standard profile"] = Settings(("Profile", "standard")),
        ["restore without option"] = Capability(static r => Restore(r).RequestOptions = null),
        ["denied mode option"] = Capability(static r => Restore(r).RequestOptions.Options[0].Admission = Api.OperationAdmission.DeniedProfile),
        ["other mode name"] = Capability(static r => Restore(r).RequestOptions.Options[0].FieldName = "mode"),
        ["incomplete mode list"] = Capability(static r => Restore(r).RequestOptions.Options[0].EnablingEnumValues.RemoveAt(1)),
        ["unconfirmed application"] = Application(static r => r.State.DiagnosticCode = "external-spatial-analyzer-unconfirmed"),
        ["SDK not tied to the application"] = Sdk(static r => r.State.DiagnosticCode = "worker-execution-ready-application-unconfirmed"),
        ["read-only profile"] = Settings(("Profile", "read-only")),
        ["device profile"] = Settings(("Profile", "device")),
        ["full profile"] = Settings(("Profile", "full")),
        ["standard profile with a denied flag"] = Settings(("Profile", "standard"), ("Flags:destructive", "deny")),
        ["standard profile with a denied operation"] =
            Settings(("Profile", "standard"), ("Overrides:variables:set_boolean_variable", "deny")),
        ["standard profile with another allowed flag"] = Settings(("Profile", "standard"), ("Flags:code_execution", "allow")),
        ["profile name alone changed"] = Capability(static r => r.AdmissionProfile = "device"),
        ["profile name in another case"] = Capability(static r => r.AdmissionProfile = "Standard"),
        ["another policy fingerprint"] = Capability(static r => r.PolicyFingerprint = new string('0', r.PolicyFingerprint.Length)),
        ["capabilities of another target"] = Capability(static r => r.SpatialAnalyzerTarget = OtherRelease),
        ["capabilities of another package"] = Capability(static r => r.ProtocolPackage = string.Empty),
        ["no capabilities"] = Capability(static r => r.Operations.Clear()),
        ["one operation twice"] = Capability(static r => r.Operations.Add(r.Operations[0].Clone())),
        ["an unrelated operation denied"] = Capability(static r =>
            r.Operations.First(static operation => !Needed(operation)).Admission = Api.OperationAdmission.DeniedFlag),
        ["an unrelated operation without admission"] = Capability(static r =>
            r.Operations.First(static operation => !Needed(operation)).Admission = 0),

        ["no application state"] = Application(static r => r.State = null),
        ["application unspecified"] = Application(static r => r.State.ApplicationState = 0),
        ["application not running"] = Application(static r => r.State.ApplicationState = Api.SpatialAnalyzerApplicationState.NotRunning),
        ["application closing"] = Application(static r => r.State.ApplicationState = Api.SpatialAnalyzerApplicationState.Closing),
        ["application exited"] = Application(static r => r.State.ApplicationState = Api.SpatialAnalyzerApplicationState.Exited),
        ["two applications"] = Application(static r => r.State.ApplicationState = Api.SpatialAnalyzerApplicationState.Ambiguous),
        ["application without an owner"] = Application(static r => r.State.Ownership = Api.SpatialAnalyzerOwnership.None),
        ["application launched by the server"] = Application(static r => r.State.Ownership = Api.SpatialAnalyzerOwnership.ServerLaunched),
        ["application without a generation"] = Application(static r => r.State.ClearApplicationGeneration()),
        ["an earlier application"] = Application(static r => r.State.ApplicationGeneration--),
        ["a later application"] = Application(static r => r.State.ApplicationGeneration++),

        ["no SDK state"] = Sdk(static r => r.State = null),
        ["SDK unspecified"] = Sdk(static r => r.State.SdkState = 0),
        ["SDK running but not ready"] = Sdk(static r => r.State.SdkState = Api.SpatialAnalyzerSdkState.Running),
        ["SDK faulted"] = Sdk(static r => r.State.SdkState = Api.SpatialAnalyzerSdkState.Faulted),
        ["SDK disconnected"] = Sdk(static r => r.State.ConnectionState = Api.SpatialAnalyzerConnectionState.Disconnected),
        ["SDK readiness unverified"] = Sdk(static r =>
            r.State.ExecutionReadinessState = Api.SpatialAnalyzerExecutionReadinessState.Unverified),
        ["SDK not ready for MP"] = Sdk(static r => r.State.ReadyForMp = false),
        ["SDK without a generation"] = Sdk(static r => r.State.ClearSdkGeneration()),
        ["an earlier SDK"] = Sdk(static r => r.State.SdkGeneration--),
        ["a later SDK"] = Sdk(static r => r.State.SdkGeneration++),
        ["SDK without an application"] = Sdk(static r => r.State.ClearApplicationGeneration()),
        ["SDK on an earlier application"] = Sdk(static r => r.State.ApplicationGeneration--),
        ["SDK on a later application"] = Sdk(static r => r.State.ApplicationGeneration++),
        ["SDK recovery unspecified"] = Sdk(static r => r.State.RecoveryState = 0),
        ["SDK recovery available"] = Sdk(static r => r.State.RecoveryState = Api.SpatialAnalyzerSdkRecoveryState.RecoveryAvailable),
        ["SDK recovery needs the operator"] = Sdk(static r =>
            r.State.RecoveryState = Api.SpatialAnalyzerSdkRecoveryState.OperatorActionRequired),
        ["an earlier incident"] = Sdk(static r => r.State.LastIncident = new())
    };

    public static TheoryData<string> ContradictionNames => [.. Contradictions.Keys];

    [Theory]
    [MemberData(nameof(ContradictionNames))]
    public async Task RefusesEachContradictionAtEitherIdentityCheck(string name)
    {
        var (method, change) = Contradictions[name];
        var reads = Peer.IdentityReads.ToList().IndexOf(method) + 1;
        foreach (var round in new[] { 1, 2 })
        {
            var peer = new Peer
            {
                Alter = (call, reply) =>
                {
                    if (call.Method == method && call.Round == round)
                    {
                        change(reply);
                    }
                }
            };

            AssertRefusedAt(round, peer, await RunAsync(peer), reads);
        }
    }

    [Fact]
    public async Task NeedsEveryMethodAdmittedUnderItsOwnOperation()
    {
        Action<Api.ListCapabilitiesResponse, Api.OperationCapability>[] gaps =
        [
            static (reply, operation) => reply.Operations.Remove(operation),
            static (_, operation) => operation.Admission = Api.OperationAdmission.DeniedProfile,
            static (_, operation) => operation.OperationId += "_2",
            static (_, operation) => operation.FullyQualifiedMethod = operation.FullyQualifiedMethod.ToUpperInvariant()
        ];
        foreach (var method in SilentRegressionSweep.RequiredMethods.Append(Peer.Restore))
        {
            foreach (var gap in gaps)
            {
                var peer = new Peer
                {
                    Alter = (_, reply) =>
                    {
                        if (reply is Api.ListCapabilitiesResponse capabilities)
                        {
                            gap(capabilities, capabilities.Operations.Single(operation => operation.FullyQualifiedMethod == method));
                        }
                    }
                };

                AssertRefused(peer, await RunAsync(peer), reads: 2);
            }
        }
    }

    /// <summary>The control for the contradictions: what may differ between two healthy answers.</summary>
    [Fact]
    public async Task AcceptsDifferencesThatAreNotEvidence()
    {
        var peer = new Peer
        {
            Ending = static _ => (Status.DefaultSuccess, new Metadata { { "x-other", SilentRegressionFailures.PrivateText } }),
            Alter = static (call, reply) =>
            {
                switch (reply)
                {
                    case Api.GetServerInfoResponse info:
                        info.LifecycleBounds = new() { StartSdkMilliseconds = (uint)call.Round };
                        break;
                    case Api.ListCapabilitiesResponse capabilities:
                        SilentRegressionFaults.Replace(capabilities.Operations, capabilities.Operations.Reverse());
                        break;
                    case Api.GetSpatialAnalyzerStateResponse application:
                        application.State.StateRevision += (uint)call.Round;
                        break;
                    case Api.GetSpatialAnalyzerSdkStateResponse sdk:
                        sdk.State.StateRevision += (uint)call.Round;
                        break;
                }
            }
        };

        Assert.True((await RunAsync(peer)).Passed);
    }

    /// <summary>
    /// An application the server can neither see nor confirm as exited is still reported as running, with
    /// this diagnostic, and the server does not let it confirm a Connect. Before the sweep a refusal costs nothing.
    /// </summary>
    [Fact]
    public async Task DoesNotStartOnAnApplicationTheServerCannotConfirm()
    {
        var peer = new Peer
        {
            Alter = static (call, reply) =>
            {
                if (reply is Api.GetSpatialAnalyzerStateResponse application && call.Round == 1)
                {
                    application.State.DiagnosticCode = SilentReleaseShipped.UnconfirmedApplication;
                }
            }
        };

        var result = await RunAsync(peer);

        Assert.True(peer.Job.Calls.Count == 0,
            $"The sweep sent {peer.Job.Calls.Count} calls although the server reported {SilentReleaseShipped.UnconfirmedApplication}: {result.Phase}.");
    }

    // A consistent other session: its answers agree with each other, but not with the expectation.
    private static readonly Dictionary<string, (SilentReleaseObservation Seen, int Reads)> Replacements = new(StringComparer.Ordinal)
    {
        ["worker replaced"] = (new() { SdkGeneration = SilentReleaseObservation.ExpectedSdk + 1 }, 4),
        ["application replaced"] = (new() { ApplicationGeneration = SilentReleaseObservation.ExpectedApplication + 1 }, 3),
        ["an earlier worker and application"] = (new() { SdkGeneration = 1, ApplicationGeneration = 1 }, 3),
        ["association not confirmed"] = (new() { Associated = false }, 4),
        ["SA no longer read at runtime"] = (new() { SaRuntimeVersion = null, SaAttestedVersion = SilentReleaseShipped.Target }, 1)
    };

    public static TheoryData<string> ReplacementNames => [.. Replacements.Keys];

    [Theory]
    [MemberData(nameof(ReplacementNames))]
    public async Task RefusesAnotherSessionAtEitherIdentityCheck(string name)
    {
        var (seen, reads) = Replacements[name];
        foreach (var changed in new[] { 1, 2 })
        {
            var peer = new Peer { Observe = round => round == changed ? seen : new() };

            AssertRefusedAt(changed, peer, await RunAsync(peer), reads);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task WithholdsTheRestoreWhenTheSdkEvidenceChangesItsSource(int attestedRound)
    {
        var attested = new SilentReleaseObservation { SdkRuntimeVersion = null, SdkAttestedVersion = SilentReleaseShipped.Target };
        var peer = new Peer { Observe = round => round == attestedRound ? attested : new() };

        // Each source alone is acceptable here, so only the comparison can see the change.
        AssertRefusedAt(2, peer, await RunAsync(peer, allowAttestedSdk: true), Reads);
    }

    // The ending of an identity read whose reply is healthy.
    private static readonly Dictionary<string, (Status Status, byte[][] Trailers)> Endings = new(StringComparer.Ordinal)
    {
        ["status is not OK"] = (new(StatusCode.Internal, SilentRegressionFailures.PrivateText), []),
        ["an error trailer"] = (Status.DefaultSuccess, [new OperationError { Kind = OperationFailureKind.PolicyDenied }.ToByteArray()]),
        ["an empty error trailer"] = (Status.DefaultSuccess, [[]]),
        ["an unreadable error trailer"] = (Status.DefaultSuccess, [[0x0A, 0xFF]]),
        ["two error trailers"] = (Status.DefaultSuccess, [[], []])
    };

    public static TheoryData<string> EndingNames => [.. Endings.Keys];

    [Theory]
    [MemberData(nameof(EndingNames))]
    public async Task DoesNotClaimRestorationWithAConflictingEnding(string name)
    {
        var (status, values) = Endings[name];
        var trailers = new Metadata();
        foreach (var value in values)
            trailers.Add(ErrorTrailer, value);
        var peer = new Peer { Ending = call => call.Method == Peer.Restore ? (status, trailers) : null };

        var result = await RunAsync(peer);

        Assert.False(result.Passed);
        Assert.Equal(SilentRegressionDecision.ExecutionContradictory, result.Restore);
        Assert.Equal(1, peer.RestoreCalls);
        Assert.Equal(Peer.Restore, peer.Calls[^1].Method);
    }

    [Theory]
    [MemberData(nameof(EndingNames))]
    public async Task RefusesAnIdentityReadWithAConflictingEnding(string name)
    {
        var (status, values) = Endings[name];
        foreach (var round in new[] { 1, 2 })
        {
            for (var read = 0; read < Reads; read++)
            {
                var method = Peer.IdentityReads[read];
                var peer = new Peer
                {
                    Ending = call =>
                    {
                        if (call.Method != method || call.Round != round)
                        {
                            return null;
                        }

                        var trailers = new Metadata();
                        foreach (var value in values)
                        {
                            trailers.Add(ErrorTrailer, value);
                        }

                        return (status, trailers);
                    }
                };

                var refused = await RunAsync(peer);
                AssertRefusedAt(round, peer, refused, read + 1);
                Assert.Equal(read switch
                {
                    0 => SilentReleaseStop.Discovery,
                    1 => SilentReleaseStop.Admission,
                    2 => SilentReleaseStop.ApplicationState,
                    _ => SilentReleaseStop.WorkerState
                }, refused.Reason);
            }
        }
    }

    [Theory]
    [InlineData(StatusCode.DeadlineExceeded)]
    [InlineData(StatusCode.Unavailable)]
    [InlineData(null)]
    public async Task SendsNoCallTwiceAndNothingAfterALostReply(StatusCode? status)
    {
        var total = await CountCallsAsync();
        for (var index = 0; index < total; index++)
        {
            var lost = index;
            var peer = new Peer
            {
                Fail = call => call.Index != lost ? null : status is { } code
                    ? SilentRegressionFailures.Untyped(code)
                    : new InvalidOperationException(SilentRegressionFailures.PrivateText)
            };

            var result = await RunAsync(peer);

            Assert.Equal(lost + 1, peer.Calls.Count);
            Assert.Equal(PhaseOf(lost, total), result.Phase);
            Assert.Equal(lost == total - 1 ? SilentRegressionDecision.OutcomeUnknown : SilentRegressionDecision.NotReached, result.Restore);
            Assert.Equal(result.Phase switch
            {
                "preflight" => null,
                "sweep" => SilentRegressionStatus.Uncertain,
                _ => SilentRegressionStatus.Passed
            }, result.Sweep?.Status);
        }
    }

    // How one call of the sweep can end with a typed answer and still not pass.
    private static readonly Dictionary<string, (Func<SilentReleaseCall, Exception>? Fail, MpExecutionDetails? Reported, SilentRegressionStatus Status)> SweepFailures =
        new(StringComparer.Ordinal)
        {
            ["denied"] = (static call => SilentRegressionFailures.Typed(SilentRegressionShipped.OperationId(call.Method),
                OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted), null, SilentRegressionStatus.Failed),
            ["MP failed"] = (static call => SilentRegressionFailures.Typed(SilentRegressionShipped.OperationId(call.Method),
                OperationFailureKind.MpFailure, ExecutionDisposition.Completed, Details(MpExecutionState.Failed, 3)), null, SilentRegressionStatus.Failed),
            ["partial success"] = (null, Details(MpExecutionState.PartialSuccess, 4), SilentRegressionStatus.Failed),
            ["an output it does not have"] = (null, WithAnotherOutput(Details(MpExecutionState.Succeeded, 2)), SilentRegressionStatus.Failed),
            ["success with another code"] = (null, Details(MpExecutionState.Succeeded, 3), SilentRegressionStatus.Uncertain)
        };

    public static TheoryData<string> SweepFailureNames => [.. SweepFailures.Keys];

    [Theory]
    [MemberData(nameof(SweepFailureNames))]
    public async Task NeverRestoresAfterASweepThatDidNotPass(string name)
    {
        var (fail, reported, status) = SweepFailures[name];
        var sweep = await CountCallsAsync() - 2 * Reads - 1;
        foreach (var position in new[] { 0, sweep / 2, sweep - 1 })
        {
            var index = Reads + position;
            var peer = new Peer
            {
                Fail = call => call.Index == index ? fail?.Invoke(call) : null,
                Alter = (call, reply) =>
                {
                    if (call.Index == index && reported is not null)
                    {
                        reply.Descriptor.FindFieldByName("execution").Accessor.SetValue(reply, reported.Clone());
                    }
                }
            };

            AssertEndedInTheSweep(peer, await RunAsync(peer), index + 1, status);
        }
    }

    [Fact]
    public async Task NeverRestoresAfterAWrongObservation()
    {
        var peer = new Peer
        {
            Alter = static (_, reply) =>
            {
                if (reply is Api.GetNumberOfCollectionsResult count)
                {
                    count.TotalCount = 0;
                }
            }
        };

        var result = await RunAsync(peer);

        AssertEndedInTheSweep(peer, result, peer.Calls.Count, SilentRegressionStatus.Failed);
        Assert.Equal(SilentRegressionDecision.ObservationContradictory, result.Sweep!.Decision);
    }

    /// <summary>Every step was accepted, but the sweep as a whole did not pass: that must not be enough.</summary>
    [Fact]
    public async Task NeverRestoresWhenOnlyTheLastProgressRecordFails()
    {
        var peer = new Peer();

        var result = await RunAsync(peer, progress: static record =>
        {
            if (record.Step == SilentRegressionSweep.Steps[^1] && record.Decision == SilentRegressionDecision.Accepted)
            {
                throw new InvalidOperationException(SilentRegressionFailures.PrivateText);
            }
        });

        AssertEndedInTheSweep(peer, result, await CountCallsAsync() - Reads - 1, SilentRegressionStatus.Stopped);
        Assert.All(result.Sweep!.Records, static record => Assert.Equal(SilentRegressionDecision.Accepted, record.Decision));
    }

    // The ways in which the restore can end without proof that the mode was set.
    private static readonly Dictionary<string, (Func<Exception>? Fail, Action<Api.SetInteractionModeResult>? Alter, SilentRegressionDecision Decision)> RestoreFailures =
        new(StringComparer.Ordinal)
        {
            ["denied"] = (static () => RestoreError(OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted), null, SilentRegressionDecision.NotStarted),
            ["queue full"] = (static () => RestoreError(OperationFailureKind.Overloaded, ExecutionDisposition.NotStarted), null, SilentRegressionDecision.NotStarted),
            ["argument rejected"] = (static () => RestoreError(OperationFailureKind.SdkArgumentRejected, ExecutionDisposition.NotStarted,
                new() { State = MpExecutionState.ArgumentRejected }), null, SilentRegressionDecision.ArgumentRejected),
            ["MP failed"] = (static () => RestoreError(OperationFailureKind.MpFailure, ExecutionDisposition.Completed,
                Details(MpExecutionState.Failed, 3)), null, SilentRegressionDecision.MpFailed),
            ["ExecuteStep rejected"] = (static () => RestoreError(OperationFailureKind.ExecuteStepRejected, ExecutionDisposition.StartedOutcomeUnknown,
                new() { State = MpExecutionState.ExecuteStepRejected }), null, SilentRegressionDecision.OutcomeUnknown),
            ["watchdog"] = (static () => RestoreError(OperationFailureKind.WorkerWatchdogTimeout, ExecutionDisposition.StartedOutcomeUnknown),
                null, SilentRegressionDecision.OutcomeUnknown),
            ["error of another operation"] = (static () => SilentRegressionFailures.Typed("variables.set_boolean_variable",
                OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted), null, SilentRegressionDecision.OutcomeUnknown),
            ["deadline"] = (static () => SilentRegressionFailures.Untyped(StatusCode.DeadlineExceeded), null, SilentRegressionDecision.OutcomeUnknown),
            ["not a gRPC error"] = (static () => new InvalidOperationException(SilentRegressionFailures.PrivateText), null, SilentRegressionDecision.OutcomeUnknown),
            ["partial success"] = (null, static r => r.Execution = Details(MpExecutionState.PartialSuccess, 4), SilentRegressionDecision.PartialSuccess),
            ["success with another code"] = (null, static r => r.Execution = Details(MpExecutionState.Succeeded, 3), SilentRegressionDecision.ExecutionContradictory),
            ["success without a code"] = (null, static r => r.Execution.ClearMpResultCode(), SilentRegressionDecision.ExecutionContradictory),
            ["no execution details"] = (null, static r => r.Execution = null, SilentRegressionDecision.ExecutionContradictory),
            ["an output it does not have"] = (null, static r => WithAnotherOutput(r.Execution), SilentRegressionDecision.OutputContradictory)
        };

    public static TheoryData<string> RestoreFailureNames => [.. RestoreFailures.Keys];

    [Theory]
    [MemberData(nameof(RestoreFailureNames))]
    public async Task ReportsAFailedRestoreAsItEndedAndNeverRepeatsIt(string name)
    {
        var (fail, alter, decision) = RestoreFailures[name];
        foreach (var stopDuringTheCall in new[] { false, true })
        {
            var peer = new Peer
            {
                Fail = call => call.Method == Peer.Restore ? fail?.Invoke() : null,
                Alter = (_, reply) =>
                {
                    if (reply is Api.SetInteractionModeResult restored)
                    {
                        alter?.Invoke(restored);
                    }
                }
            };

            // A stop that arrives with the failure must not hide how the restore ended.
            var result = await RunAsync(peer, stop: () => stopDuringTheCall && peer.RestoreCalls > 0);

            Assert.Equal(1, peer.RestoreCalls);
            Assert.Equal("restore", result.Phase);
            Assert.Equal(decision, result.Restore);
            Assert.Equal(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, result.SdkEvidence);
        }
    }

    /// <summary>Every single check of the stop condition counts, even if the next one would be clear again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendsNothingAfterAStopAtAnyCheck(bool throws)
    {
        var checks = 0;
        Assert.True((await RunAsync(new(), stop: () => ++checks < 0)).Passed);
        var phases = new HashSet<string>(StringComparer.Ordinal);
        var (withheld, late) = (0, 0);
        for (var index = 1; index <= checks; index++)
        {
            var (raised, asked, sent) = (index, 0, -1);
            var peer = new Peer();

            var result = await RunAsync(peer, stop: () =>
            {
                if (++asked != raised)
                {
                    return false;
                }

                sent = peer.Calls.Count;
                return throws ? throw new InvalidOperationException(SilentRegressionFailures.PrivateText) : true;
            });

            Assert.Equal(sent, peer.Calls.Count);
            Assert.False(result.Passed);
            phases.Add(result.Phase);
            if (peer.RestoreCalls > 0)
            {
                // The mode was set before the stop was seen, and the result still says so.
                late++;
                Assert.Equal(("restore", SilentRegressionDecision.Accepted), (result.Phase, result.Restore));
            }
            else if (result.Phase == "restore")
            {
                withheld++;
                Assert.Equal(throws ? SilentRegressionDecision.StopCheckFailed : SilentRegressionDecision.StopRequested, result.Restore);
            }
            else
            {
                Assert.Equal(SilentRegressionDecision.NotReached, result.Restore);
            }
        }

        Assert.Equal(["before-restore", "preflight", "restore", "sweep"], phases.Order(StringComparer.Ordinal));
        Assert.Equal((1, 1), (withheld, late));
    }

    [Fact]
    public async Task SendsNothingWithACancelledToken()
    {
        var peer = new Peer();

        AssertRefused(peer, await RunAsync(peer, token: new CancellationToken(canceled: true)), reads: 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendsNothingAfterACancellationDuringAnyCall(bool answered)
    {
        var total = await CountCallsAsync();
        for (var index = 0; index < total; index++)
        {
            var last = index;
            using var cancellation = new CancellationTokenSource();
            var peer = new Peer
            {
                Fail = call =>
                {
                    if (call.Index != last)
                    {
                        return null;
                    }

                    cancellation.Cancel();
                    return answered ? null : SilentRegressionFailures.Untyped(StatusCode.Cancelled);
                }
            };

            var result = await RunAsync(peer, token: cancellation.Token);

            Assert.Equal(last + 1, peer.Calls.Count);
            Assert.False(result.Passed);
            Assert.Equal((last == total - 1, answered) switch
            {
                (false, _) => SilentRegressionDecision.NotReached,
                (true, true) => SilentRegressionDecision.Accepted,
                (true, false) => SilentRegressionDecision.OutcomeUnknown
            }, result.Restore);
        }
    }

    // Runs one session and checks what must hold for every ending, whatever the test is about.
    private static async Task<SilentReleaseResult> RunAsync(
        Peer peer,
        Api.SaInteractionMode mode = Api.SaInteractionMode.Manual,
        bool allowAttestedSdk = false,
        Func<bool>? stop = null,
        Action<SilentRegressionRecord>? progress = null,
        int application = SilentReleaseObservation.ExpectedApplication,
        int sdk = SilentReleaseObservation.ExpectedSdk,
        CancellationToken token = default)
    {
        var told = new List<SilentRegressionRecord>();
        var started = DateTime.UtcNow;

        var result = await new SilentReleaseSession(peer, new(Package, application, sdk, allowAttestedSdk, mode), stop ?? (static () => false), record =>
        {
            told.Add(record);
            progress?.Invoke(record);
        }, token).RunAsync();

        var ended = DateTime.UtcNow;
        Assert.Contains(result.Phase, Phases);
        Assert.Equal(result.Phase == "complete", result.Passed);
        Assert.Equal(!result.Passed, result.Stopped);
        Assert.All(peer.Calls, call =>
        {
            var read = Peer.IdentityReads.Contains(call.Method);
            Assert.True(read || call.Method == Peer.Restore || SilentRegressionSweep.RequiredMethods.Contains(call.Method), call.Method);
            var limit = TimeSpan.FromSeconds(read ? 15 : 60);
            Assert.InRange(call.Options.Deadline!.Value, started + limit, ended + limit);
            Assert.Equal(token, call.Options.CancellationToken);
            Assert.Null(call.Options.Headers);
            Assert.Null(call.Host);
        });

        if (peer.RestoreCalls > 0)
        {
            Assert.Equal(1, peer.RestoreCalls);
            Assert.Equal([.. Peer.IdentityReads, Peer.Restore], peer.Calls.TakeLast(Reads + 1).Select(static call => call.Method));
            Assert.Equal(SilentRegressionStatus.Passed, result.Sweep!.Status);
        }

        // Only fixed words and the plan's own identities may remain, whatever the server sent.
        var text = string.Concat(result, string.Concat(result.Sweep?.Records ?? []), string.Concat(told));
        Assert.All([.. peer.Job.Collections, "Private", "1234567", Package.Revision, Package.Sha256],
            secret => Assert.DoesNotContain(secret, text, StringComparison.Ordinal));
        Assert.Equal(told.Count > 0, text.Contains(SilentRegressionSweep.Steps[0].OperationId, StringComparison.Ordinal));
        return result;
    }

    private static async Task<int> CountCallsAsync()
    {
        var peer = new Peer();
        Assert.True((await RunAsync(peer)).Passed);
        return peer.Calls.Count;
    }

    private static string PhaseOf(int index, int total) =>
        index < Reads ? "preflight" : index < total - Reads - 1 ? "sweep" : index < total - 1 ? "before-restore" : "restore";

    private static void AssertRefusedAt(int round, Peer peer, SilentReleaseResult result, int reads)
    {
        if (round == 1)
        {
            AssertRefused(peer, result, reads);
            return;
        }

        Assert.Equal("before-restore", result.Phase);
        Assert.Equal(SilentRegressionStatus.Passed, result.Sweep!.Status);
        Assert.Equal(SilentRegressionDecision.NotReached, result.Restore);
        Assert.Equal(Reads + peer.Job.Calls.Count + reads, peer.Calls.Count);
        Assert.Equal(0, peer.RestoreCalls);
    }

    private static void AssertRefused(Peer peer, SilentReleaseResult result, int reads)
    {
        Assert.NotNull(result.Reason);
        Assert.Equal(new SilentReleaseResult("preflight", null, null, SilentRegressionDecision.NotReached, true, result.Reason), result);
        Assert.Equal(Peer.IdentityReads.Take(reads), peer.Calls.Select(static call => call.Method));
    }

    private static void AssertEndedInTheSweep(Peer peer, SilentReleaseResult result, int calls, SilentRegressionStatus status)
    {
        Assert.Equal("sweep", result.Phase);
        Assert.Equal(status, result.Sweep!.Status);
        Assert.Equal(SilentRegressionDecision.NotReached, result.Restore);
        Assert.Equal(calls, peer.Calls.Count);
        Assert.Equal(Reads + peer.Job.Calls.Count, peer.Calls.Count);
    }

    private static bool Needed(Api.OperationCapability operation) =>
        SilentRegressionSweep.RequiredMethods.Contains(operation.FullyQualifiedMethod) || operation.FullyQualifiedMethod == Peer.Restore;

    private static (string, Action<IMessage>) Info(Action<Api.GetServerInfoResponse> change) =>
        (Peer.ServerInfo, reply => change((Api.GetServerInfoResponse)reply));

    private static Api.OperationCapability Restore(Api.ListCapabilitiesResponse reply) =>
        reply.Operations.Single(static op => op.FullyQualifiedMethod == Peer.Restore);

    private static (string, Action<IMessage>) Capability(Action<Api.ListCapabilitiesResponse> change) =>
        (Peer.Capabilities, reply => change((Api.ListCapabilitiesResponse)reply));

    private static (string, Action<IMessage>) Application(Action<Api.GetSpatialAnalyzerStateResponse> change) =>
        (Peer.Application, reply => change((Api.GetSpatialAnalyzerStateResponse)reply));

    private static (string, Action<IMessage>) Sdk(Action<Api.GetSpatialAnalyzerSdkStateResponse> change) =>
        (Peer.Sdk, reply => change((Api.GetSpatialAnalyzerSdkStateResponse)reply));

    // The whole answer of a server with these settings, as the shipped policy builds it.
    private static (string, Action<IMessage>) Settings(params (string Key, string Value)[] settings) => Capability(reply =>
    {
        var other = SilentReleaseShipped.Capabilities(settings);
        (reply.AdmissionProfile, reply.PolicyFingerprint) = (other.AdmissionProfile, other.PolicyFingerprint);
        SilentRegressionFaults.Replace(reply.Operations, other.Operations);
    });

    private static MpExecutionDetails Details(MpExecutionState state, int code) => new() { State = state, MpResultCode = code };

    private static MpExecutionDetails WithAnotherOutput(MpExecutionDetails execution)
    {
        execution.OutputRetrievals.Add(new OutputRetrievalDetails { FieldName = SilentRegressionFailures.PrivateText, State = OutputRetrievalState.Retrieved });
        return execution;
    }

    private static RpcException RestoreError(OperationFailureKind kind, ExecutionDisposition disposition, MpExecutionDetails? execution = null) =>
        SilentRegressionFailures.Typed("utility_operations.set_interaction_mode", kind, disposition, execution);
}
