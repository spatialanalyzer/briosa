using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class PublicApiTransportTests
{
    [Theory]
    [InlineData("2024.1.0508.5", "2024.1.0508.5")]
    [InlineData("private probe text", null)]
    public async Task CapabilitiesFailurePreservesOnlySanitizedDiscoveryIdentity(string reported, string? recorded)
    {
        using var handler = new DiscoveryHandler(reported);
        await using var transport = new PublicApiTransport(new Uri("http://127.0.0.1"),
            TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10), new FixtureCensus(), handler);
        var plan = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest());

        var refusal = await Assert.ThrowsAsync<ProbeRefusedException>(() =>
            transport.StartAsync(plan, LicenseAbortSignal.Never, CancellationToken.None));

        Assert.Equal(2, handler.CallCount);
        Assert.Equal("server-discovery-unavailable", refusal.DiagnosticCode);
        var identity = Assert.IsType<SessionIdentity>(refusal.Identity);
        Assert.Equal(Api.RuntimeIdentityEvidenceSource.RuntimeVerification, identity.ConnectedSpatialAnalyzerEvidence);
        Assert.Equal(recorded, identity.ConnectedSpatialAnalyzerRuntimeVersion);
    }

    private sealed class FixtureCensus : IProcessCensus
    {
        public int Count(string processName) => 1;
    }

    private sealed class DiscoveryHandler(string connectedRelease) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20 };
            if (request.RequestUri!.AbsolutePath.EndsWith("/GetServerInfo", StringComparison.Ordinal))
            {
                var info = new Api.GetServerInfoResponse
                {
                    Version = new Api.VersionCoordinates { SpatialAnalyzerTarget = ProbeTarget.SpatialAnalyzerTarget },
                    ConnectedSpatialAnalyzerIdentity = new Api.RuntimeIdentityEvidence
                    {
                        Source = Api.RuntimeIdentityEvidenceSource.RuntimeVerification,
                        Version = connectedRelease,
                        MatchState = Api.RuntimeIdentityMatchState.Mismatch
                    }
                };
                var message = info.ToByteArray();
                var frame = new byte[5 + message.Length];
                BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), message.Length);
                message.CopyTo(frame, 5);
                response.Content = new ByteArrayContent(frame);
                response.TrailingHeaders.Add("grpc-status", "0");
            }
            else
            {
                Assert.EndsWith("/ListCapabilities", request.RequestUri.AbsolutePath, StringComparison.Ordinal);
                response.Content = new ByteArrayContent([]);
                response.Headers.Add("grpc-status", "4");
            }
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            return Task.FromResult(response);
        }
    }
}
