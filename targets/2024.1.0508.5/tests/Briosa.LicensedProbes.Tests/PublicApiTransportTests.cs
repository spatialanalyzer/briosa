using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class PublicApiTransportTests
{
    [Theory]
    [InlineData("2026.1.0529.7", "2026.1.0529.7")]
    [InlineData("private probe text", null)]
    public async Task CapabilitiesFailurePreservesOnlySanitizedDiscoveryIdentity(string reported, string? recorded)
    {
        using var handler = new DiscoveryHandler(reported);
        await using var transport = new PublicApiTransport(new Uri("http://127.0.0.1"),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), new FixtureCensus(), handler);
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest());

        var refusal = await Assert.ThrowsAsync<ProbeRefusedException>(() =>
            transport.StartAsync(plan, ProbeStopSignals.Never, CancellationToken.None));

        Assert.Equal(2, handler.CallCount);
        Assert.Equal("server-discovery-unavailable", refusal.DiagnosticCode);
        var identity = Assert.IsType<SessionIdentity>(refusal.Identity);
        Assert.Equal(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, identity.ConnectedSpatialAnalyzerEvidence);
        Assert.Equal(recorded, identity.ConnectedSpatialAnalyzerRuntimeVersion);
    }

    [Theory]
    [InlineData("runtime")]
    [InlineData("attested")]
    [InlineData("attested-sdk")]
    [InlineData("omitted")]
    [InlineData("different-sdk")]
    [InlineData("different-sa")]
    [InlineData("missing-sdk")]
    [InlineData("unknown-source")]
    [InlineData("mismatch")]
    [InlineData("legacy-mismatch")]
    [InlineData("not-ready")]
    [InlineData("wrong-profile")]
    [InlineData("wrong-mode")]
    [InlineData("old-server")]
    [InlineData("denied")]
    public async Task PartialReadRequiresAMatchingReadyServerBeforeTheFirstGuard(string condition)
    {
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [60]);
        var target = ProbeTarget.SpatialAnalyzerTarget;
        const string other = "2026.1.0529.7";
        var identity = new Api.RuntimeIdentityEvidence
        {
            Source = Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
            Version = target,
            MatchState = Api.RuntimeIdentityMatchState.ExactMatch
        };
        var info = new Api.GetServerInfoResponse
        {
            Version = new Api.VersionCoordinates { SpatialAnalyzerTarget = target, ProtocolPackage = "briosa" },
            Compatibility = new Api.CompatibilityContract { Major = 4 },
            WorkerState = Api.WorkerRuntimeState.Ready,
            SpatialAnalyzerConnectionState = Api.SpatialAnalyzerConnectionState.Connected,
            SpatialAnalyzerExecutionReadinessState = Api.SpatialAnalyzerExecutionReadinessState.ExecutionReady,
            ReadyForMp = true,
            ActivatedSdkIdentity = identity.Clone(),
            ConnectedSpatialAnalyzerIdentity = identity.Clone(),
            ConnectedSpatialAnalyzerVersion = target,
            ConnectedSpatialAnalyzerVersionState = Api.ConnectedSpatialAnalyzerVersionState.VerifiedMatch,
            ConfiguredSpatialAnalyzerInteractionMode = Api.ConfiguredSpatialAnalyzerInteractionMode.Unchanged
        };
        var capabilities = new Api.ListCapabilitiesResponse
        {
            SpatialAnalyzerTarget = target,
            ProtocolPackage = "briosa",
            AdmissionProfile = "standard",
            Operations = { plan.FullyQualifiedMethods.Select(method => new Api.OperationCapability
            {
                FullyQualifiedMethod = method,
                Admission = Api.OperationAdmission.Admitted
            }) }
        };
        switch (condition)
        {
            case "omitted":
                capabilities.Operations.Remove(capabilities.Operations.Single(operation =>
                    operation.FullyQualifiedMethod.EndsWith("/GetRelationshipAssociatedData", StringComparison.Ordinal)));
                break;
            case "attested-sdk":
                info.ActivatedSdkIdentity.Source = Api.RuntimeIdentityEvidenceSource.OperatorAttestation;
                break;
            case "attested":
                info.ConnectedSpatialAnalyzerIdentity.Source = Api.RuntimeIdentityEvidenceSource.OperatorAttestation;
                info.ConnectedSpatialAnalyzerVersionState = Api.ConnectedSpatialAnalyzerVersionState.OperatorAttestedMatch;
                break;
            case "different-sdk": info.ActivatedSdkIdentity.Version = other; break;
            case "different-sa": info.ConnectedSpatialAnalyzerIdentity.Version = other; break;
            case "missing-sdk": info.ActivatedSdkIdentity = null; break;
            case "unknown-source": info.ActivatedSdkIdentity.Source = Api.RuntimeIdentityEvidenceSource.Unavailable; break;
            case "mismatch": info.ConnectedSpatialAnalyzerIdentity.MatchState = Api.RuntimeIdentityMatchState.Mismatch; break;
            case "legacy-mismatch": info.ConnectedSpatialAnalyzerVersion = other; break;
            case "not-ready": info.ReadyForMp = false; break;
            case "wrong-profile": capabilities.AdmissionProfile = "full"; break;
            case "wrong-mode": info.ConfiguredSpatialAnalyzerInteractionMode = Api.ConfiguredSpatialAnalyzerInteractionMode.Silent; break;
            case "old-server": info.Compatibility.Major = 3; break;
            case "denied": capabilities.Operations[0].Admission = Api.OperationAdmission.DeniedProfile; break;
        }

        using var handler = new DiscoveryHandler(target) { Info = info, Capabilities = capabilities };
        await using var transport = new PublicApiTransport(new Uri("http://127.0.0.1"),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), new FixtureCensus(), handler);
        if (condition is "runtime" or "attested" or "attested-sdk")
        {
            var observed = await transport.StartAsync(plan, ProbeStopSignals.Never, CancellationToken.None);
            Assert.Equal(target, observed.ActivatedSdkVersion);
            Assert.Equal(condition == "attested-sdk" ? "operator-attested" : "runtime-verified", observed.ActivatedSdkEvidence);
            Assert.Equal(info.ConnectedSpatialAnalyzerIdentity.Source, observed.ConnectedSpatialAnalyzerEvidence);
            Assert.Equal(condition == "attested" ? null : target, observed.ConnectedSpatialAnalyzerRuntimeVersion);

            var record = ProbeSession.DryRun(plan, new FixedClock()) with { Identity = observed, DryRun = false };
            using var json = System.Text.Json.JsonDocument.Parse(ProbeRecorder.ToJson(record));
            var recorded = json.RootElement.GetProperty("identity");
            Assert.Equal(target, recorded.GetProperty("activated_sdk_version").GetString());
            Assert.Equal(observed.ActivatedSdkEvidence, recorded.GetProperty("activated_sdk_evidence").GetString());
            Assert.Contains($"`{target}` ({observed.ActivatedSdkEvidence} evidence)", ProbeRecorder.ToMarkdown(record), StringComparison.Ordinal);
        }
        else
        {
            var refusal = await Assert.ThrowsAsync<ProbeRefusedException>(() =>
                transport.StartAsync(plan, ProbeStopSignals.Never, CancellationToken.None));
            if (condition is "denied" or "omitted")
                Assert.Equal("probe-operations-not-admitted", refusal.DiagnosticCode);
            if (condition is "different-sdk" or "missing-sdk" or "unknown-source")
            {
                Assert.Null(refusal.Identity?.ActivatedSdkVersion);
                Assert.Null(refusal.Identity?.ActivatedSdkEvidence);
            }
        }

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task LicensePromptEndsPendingDiscoveryWithoutSendingAnOperation()
    {
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [60]);
        var console = new FakeOperator();
        using var handler = new DiscoveryHandler(ProbeTarget.SpatialAnalyzerTarget) { Stall = console.LicenseAbort.Raise };
        await using var transport = new PublicApiTransport(new Uri("http://127.0.0.1"),
            TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), new FixtureCensus(), handler);
        var record = await ProbeSession.RunAsync(plan, transport, new FixedClock(), SessionIdentity.None, console, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ProbeSession.LicensePromptStop, record.StopReason);
        Assert.Null(record.SupersededStopReason);
        Assert.Equal(1, handler.CallCount);
    }

    private sealed class FixtureCensus : IProcessCensus
    {
        public int Count(string processName) => 1;
    }

    private sealed class DiscoveryHandler(string connectedRelease) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public Api.GetServerInfoResponse? Info { get; init; }
        public Api.ListCapabilitiesResponse? Capabilities { get; init; }
        public Action? Stall { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20 };
            if (Stall is { } stall)
            {
                stall();
                return WaitForDisposal(cancellationToken);
            }

            var discovery = request.RequestUri!.AbsolutePath.EndsWith("/GetServerInfo", StringComparison.Ordinal);
            if (!discovery)
                Assert.EndsWith("/ListCapabilities", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
            if (discovery || Capabilities is not null)
            {
                var info = Info ?? new Api.GetServerInfoResponse
                {
                    Version = new Api.VersionCoordinates { SpatialAnalyzerTarget = ProbeTarget.SpatialAnalyzerTarget },
                    ConnectedSpatialAnalyzerIdentity = new Api.RuntimeIdentityEvidence
                    {
                        Source = Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
                        Version = connectedRelease,
                        MatchState = Api.RuntimeIdentityMatchState.Mismatch
                    }
                };
                var message = discovery ? info.ToByteArray() : Capabilities!.ToByteArray();
                var frame = new byte[5 + message.Length];
                BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), message.Length);
                message.CopyTo(frame, 5);
                response.Content = new ByteArrayContent(frame);
                response.TrailingHeaders.Add("grpc-status", "0");
            }
            else
            {
                response.Content = new ByteArrayContent([]);
                response.Headers.Add("grpc-status", "4");
            }
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            return Task.FromResult(response);
        }

        private static async Task<HttpResponseMessage> WaitForDisposal(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }
}
