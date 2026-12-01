using Briosa.Server.Workers;
using Briosa.Worker.Control;
using Microsoft.Extensions.Configuration;
using ServerIdentityEvidence = Briosa.Server.Workers.RuntimeIdentityEvidence;
using ServerIdentityMatchState = Briosa.Server.Workers.RuntimeIdentityMatchState;
using ServerIdentitySource = Briosa.Server.Workers.RuntimeIdentityEvidenceSource;

namespace Briosa.Server.Tests;

public sealed class ExactTargetIdentityPolicyTests
{
    private const string Target = "2024.1.0508.5";

    [Fact]
    public void MissingEvidenceFailsClosedWithoutInventingVersions()
    {
        var policy = CreatePolicy(new Dictionary<string, string?>());

        var identity = policy.Evaluate(runtimeIdentity: null);

        Assert.False(identity.AllowsExecution);
        AssertUnavailable(identity.ActivatedSdk);
        AssertUnavailable(identity.ConnectedSpatialAnalyzer);
    }

    [Fact]
    public void EachUnavailableClaimCanUseItsOwnOperatorAttestation()
    {
        var policy = CreatePolicy(new Dictionary<string, string?>
        {
            [ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerVersionKey] = Target,
            [ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerReferenceKey] =
                "deployment-record:connected-sa"
        });
        var runtime = new WorkerRuntimeIdentitySnapshot(
            RuntimeVerified(Target),
            Unavailable());

        var identity = policy.Evaluate(runtime);

        Assert.True(identity.AllowsExecution);
        Assert.Equal(
            ServerIdentitySource.RuntimeVerification,
            identity.ActivatedSdk.Source);
        Assert.Equal(
            ServerIdentitySource.OperatorAttestation,
            identity.ConnectedSpatialAnalyzer.Source);
        Assert.Equal(Target, identity.ActivatedSdk.Version);
        Assert.Equal(Target, identity.ConnectedSpatialAnalyzer.Version);
    }

    [Fact]
    public void RuntimeMismatchWinsOverMatchingAttestation()
    {
        var policy = CreatePolicy(new Dictionary<string, string?>
        {
            [ExactTargetIdentityPolicy.ActivatedSdkVersionKey] = Target,
            [ExactTargetIdentityPolicy.ActivatedSdkReferenceKey] =
                "deployment-record:sdk",
            [ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerVersionKey] = Target,
            [ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerReferenceKey] =
                "deployment-record:connected-sa"
        });
        var runtime = new WorkerRuntimeIdentitySnapshot(
            RuntimeVerified("2025.0"),
            Unavailable());

        var identity = policy.Evaluate(runtime);

        Assert.False(identity.AllowsExecution);
        Assert.Equal(
            ServerIdentitySource.RuntimeVerification,
            identity.ActivatedSdk.Source);
        Assert.Equal(ServerIdentityMatchState.Mismatch, identity.ActivatedSdk.MatchState);
        Assert.Equal("2025.0", identity.ActivatedSdk.Version);
        Assert.Equal(
            ServerIdentitySource.OperatorAttestation,
            identity.ConnectedSpatialAnalyzer.Source);
    }

    [Theory]
    [InlineData(
        ExactTargetIdentityPolicy.ActivatedSdkVersionKey,
        ExactTargetIdentityPolicy.ActivatedSdkReferenceKey)]
    [InlineData(
        ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerVersionKey,
        ExactTargetIdentityPolicy.ConnectedSpatialAnalyzerReferenceKey)]
    public void PartialOperatorAttestationFailsConfiguration(
        string versionKey,
        string referenceKey)
    {
        var versionOnly = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [versionKey] = Target
            })
            .Build();
        var referenceOnly = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [referenceKey] = "deployment-record:test"
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() =>
            SpatialAnalyzerIdentityOptions.BindAndValidate(versionOnly));
        Assert.Throws<InvalidOperationException>(() =>
            SpatialAnalyzerIdentityOptions.BindAndValidate(referenceOnly));
    }

    [Fact]
    public void WorkerEvidenceShapeMustBeExplicitAndConsistent()
    {
        Assert.True(ExactTargetIdentityPolicy.IsWellFormed(runtimeIdentity: null));
        Assert.True(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(
                RuntimeVerified(Target),
                Unavailable())));
        Assert.False(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(
                new WorkerRuntimeIdentityEvidence(
                    Version: null,
                    WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                Unavailable())));
        Assert.False(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(
                RuntimeVerified("2026.1\rforged"),
                Unavailable())));
        Assert.False(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(
                RuntimeVerified(new string('x', 129)),
                Unavailable())));
        Assert.False(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(
                new WorkerRuntimeIdentityEvidence(
                    Target,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable),
                Unavailable())));
    }

    // The version the readiness probe reads takes precedence over the connected-SA
    // attestation in both directions, as the activated SDK's runtime evidence does.
    [Theory]
    [InlineData(Target, Target, true)]
    [InlineData(Target, "2026.1.0529.7", true)]
    [InlineData(Target, null, true)]
    [InlineData("2026.1.0529.7", Target, false)]
    [InlineData("2026.1.0529.7", null, false)]
    public void RuntimeConnectedVersionTakesPrecedenceOverAttestationInBothDirections(
        string runtimeVersion, string? attestedVersion, bool allowed)
    {
        var matchState = allowed ? ServerIdentityMatchState.ExactMatch : ServerIdentityMatchState.Mismatch;
        var policy = ExactTargetIdentityPolicy.CreateForTesting(Target, Target, attestedVersion);

        var identity = policy.Evaluate(new WorkerRuntimeIdentitySnapshot(Unavailable(), RuntimeVerified(runtimeVersion)));

        Assert.Equal(allowed, identity.AllowsExecution);
        Assert.Equal(new ServerIdentityEvidence(runtimeVersion, ServerIdentitySource.RuntimeVerification, matchState),
            identity.ConnectedSpatialAnalyzer);
    }

    [Theory]
    [InlineData(Target, true)]
    [InlineData("2026.1.0529.7", false)]
    [InlineData(null, false)]
    public void TheWorkerLearnsOnlyWhetherAMatchingAttestationExists(string? attestedVersion, bool matching)
    {
        var policy = ExactTargetIdentityPolicy.CreateForTesting(Target, connectedSpatialAnalyzerVersion: attestedVersion);

        Assert.Equal(matching, policy.HasMatchingConnectedSpatialAnalyzerAttestation);
        Assert.Equal(new WorkerExecutionVerificationRequest(Target, matching), policy.CreateVerificationRequest());
        Assert.Equal(["ExpectedSpatialAnalyzerVersion", "MatchingConnectedSpatialAnalyzerAttestation"],
            typeof(WorkerExecutionVerificationRequest).GetProperties().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    // Only the activated SDK claim gates the probe, whatever the connected-SA claim says.
    [Theory]
    [InlineData(Target, true)]
    [InlineData("2025.1.0101.1", false)]
    [InlineData(null, false)]
    public void OnlyTheActivatedSdkClaimGatesTheReadinessProbe(string? attestedSdk, bool permitted)
    {
        foreach (var attestedConnected in new[] { Target, "2026.1.0529.7", null })
        {
            var identity = ExactTargetIdentityPolicy.CreateForTesting(Target, attestedSdk, attestedConnected)
                .Evaluate(new WorkerRuntimeIdentitySnapshot(Unavailable(), Unavailable()));

            Assert.Equal(permitted, identity.PermitsReadinessProbe);
        }

        // Runtime SDK evidence decides when present, as for execution.
        Assert.True(ExactTargetIdentityPolicy.CreateRuntimeOnly(Target)
            .Evaluate(new WorkerRuntimeIdentitySnapshot(RuntimeVerified(Target), Unavailable())).PermitsReadinessProbe);
        Assert.False(ExactTargetIdentityPolicy.CreateForTesting(Target, Target)
            .Evaluate(new WorkerRuntimeIdentitySnapshot(RuntimeVerified("2025.0"), Unavailable())).PermitsReadinessProbe);
    }

    [Theory]
    [InlineData("SA 2024.1.0508.5 ( x64 )")]
    [InlineData("2026.1.0529")]
    [InlineData("2026,1,0529,7")]
    [InlineData("2024.1.0508.5 ")]
    [InlineData("123456789.1.0529.7")]
    [InlineData("２０２６.1.0529.7")]
    [InlineData("2025.0")]
    public void ARuntimeVerifiedConnectedVersionMustBeCanonical(string version)
    {
        Assert.False(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(RuntimeVerified(Target), RuntimeVerified(version))));
        // The activated SDK version keeps its own bounded shape.
        Assert.True(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(RuntimeVerified(version), Unavailable())));
    }

    [Fact]
    public void ACanonicalConnectedVersionWithVendorPaddingIsWellFormed()
    {
        Assert.True(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(RuntimeVerified(Target), RuntimeVerified("2026.1.0529.7"))));
        Assert.True(ExactTargetIdentityPolicy.IsWellFormed(
            new WorkerRuntimeIdentitySnapshot(Unavailable(), RuntimeVerified("0002026.01.0529.07"))));
    }

    private static ExactTargetIdentityPolicy CreatePolicy(
        IReadOnlyDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
        return ExactTargetIdentityPolicy.Create(
            SpatialAnalyzerIdentityOptions.BindAndValidate(configuration),
            Target);
    }

    private static WorkerRuntimeIdentityEvidence RuntimeVerified(string version) =>
        new(version, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified);

    private static WorkerRuntimeIdentityEvidence Unavailable() =>
        new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable);

    private static void AssertUnavailable(ServerIdentityEvidence evidence)
    {
        Assert.Null(evidence.Version);
        Assert.Equal(ServerIdentitySource.Unavailable, evidence.Source);
        Assert.Equal(ServerIdentityMatchState.Unavailable, evidence.MatchState);
    }
}
