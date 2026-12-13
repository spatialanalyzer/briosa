using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Briosa.Desktop;
using Google.Protobuf;

namespace Briosa.Server.Tests;

public sealed class DesktopTests
{
    private const string EnvironmentRecovery =
        "choose Exit tray application, then relaunch Control Center from the corrected environment";

    [Fact]
    public void ConnectionSetupRequiresIndependentCompleteEvidenceAndUsesOnlyChildEnvironment()
    {
        Assert.Throws<ArgumentException>(() => new DesktopIdentitySettings(ApplicationVersion: DesktopProtocol.Target).Validate());
        Assert.Throws<ArgumentException>(() => new DesktopIdentitySettings(ApplicationReference: "record").Validate());
        Assert.Throws<ArgumentException>(() => new DesktopIdentitySettings(ApplicationVersion: DesktopProtocol.Target, ApplicationReference: "line\nbreak").Validate());
        var settings = new DesktopIdentitySettings(ApplicationVersion: DesktopProtocol.Target, ApplicationReference: "local-verification-record");
        var start = new System.Diagnostics.ProcessStartInfo();
        var key = "Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version";
        start.Environment.Remove(key);
        settings.ApplyTo(start);
        Assert.Equal(DesktopProtocol.Target, start.Environment[key]);
        new DesktopIdentitySettings().ApplyTo(start);
        Assert.Equal(DesktopProtocol.Target, start.Environment[key]);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("1..2")]
    [InlineData("2024.1.0508.")]
    [InlineData(".1.2.3")]
    [InlineData("2024")]
    [InlineData("2024.1")]
    [InlineData("2024.1.0508")]
    [InlineData("2024.1.0508.5.0")]
    [InlineData("2024.1.0508.５")]
    public void ConnectionSetupRejectsIncompleteOrNonNumericVersions(string version)
    {
        Assert.Throws<ArgumentException>(() => new DesktopIdentitySettings(version, "record").Validate());
        Assert.Throws<ArgumentException>(() => new DesktopIdentitySettings(
            ApplicationVersion: version, ApplicationReference: "record").Validate());
    }

    [Theory]
    [InlineData("2024.1.0508.5")]
    [InlineData("2026.1.0529.7")]
    public void ConnectionSetupPassesBothExactVersionStringsToTheChild(string version)
    {
        var settings = new DesktopIdentitySettings(version, "sdk-record", version, "application-record");
        var start = new System.Diagnostics.ProcessStartInfo();
        settings.ApplyTo(start);
        Assert.Equal(version, start.Environment["Briosa__SpatialAnalyzer__Identity__ActivatedSdk__OperatorAttestation__Version"]);
        Assert.Equal(version, start.Environment["Briosa__SpatialAnalyzer__Identity__ConnectedSpatialAnalyzer__OperatorAttestation__Version"]);
    }

    [Theory]
    [InlineData(RuntimeIdentityEvidenceSource.RuntimeVerification, "register the matching SDK")]
    [InlineData(RuntimeIdentityEvidenceSource.OperatorAttestation, "Clear or correct the activated SDK fallback")]
    public void MismatchedSdkCannotConnectAndShowsRecoveryForItsEvidence(
        RuntimeIdentityEvidenceSource source, string guidance)
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Disconnected, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var info = new GetServerInfoResponse { ActivatedSdkIdentity = new() { Version = "2026.1.0529.7",
            Source = source, MatchState = RuntimeIdentityMatchState.Mismatch } };
        var state = DesktopState.FromReply(Reply(info, sdk));
        Assert.Equal("Version mismatch", state.Heading);
        Assert.False(state.CanConnect);
        Assert.True(state.CanStopSdk);
        Assert.Contains(guidance, state.Guidance, StringComparison.Ordinal);
        // The rejection text names no evidence source: the state that arrives with a rejection
        // can already describe a later generation, so Overview alone says which recovery applies.
        var feedback = DesktopActionFeedback.Rejected("activated-sdk-version-mismatch");
        Assert.Contains("recovery steps in Overview", feedback, StringComparison.Ordinal);
        Assert.DoesNotContain("fallback", feedback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("regist", feedback, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("runtime", feedback, StringComparison.OrdinalIgnoreCase);
        if (source == RuntimeIdentityEvidenceSource.OperatorAttestation)
        {
            Assert.StartsWith("Stop the server.", state.Guidance, StringComparison.Ordinal);
            Assert.DoesNotContain("register", state.Guidance, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Connection setup or the server configuration file", state.Guidance, StringComparison.Ordinal);
            Assert.Contains(EnvironmentRecovery, state.Guidance, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AttestedConnectedSaMismatchDoesNotPreventConnect()
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Disconnected, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var info = new GetServerInfoResponse { ActivatedSdkIdentity = new() { Version = DesktopProtocol.Target,
            Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch },
            ConnectedSpatialAnalyzerIdentity = new() { Version = "2026.1.0529.7",
                Source = RuntimeIdentityEvidenceSource.OperatorAttestation, MatchState = RuntimeIdentityMatchState.Mismatch } };
        var state = DesktopState.FromReply(Reply(info, sdk));
        Assert.True(state.CanConnect);
        Assert.Equal("SDK disconnected", state.Heading);
    }

    [Theory]
    [InlineData(RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable, "", "activated SDK fallback evidence")]
    [InlineData(RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch, "2026.1.0529.7", "register the matching SDK")]
    public void RetryableFaultWithUnmatchedActivatedSdkNeedsIdentityCorrection(
        RuntimeIdentityEvidenceSource source, RuntimeIdentityMatchState match, string version, string guidance)
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Faulted, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var info = new GetServerInfoResponse { ActivatedSdkIdentity = new() { Source = source, MatchState = match, Version = version } };
        var state = DesktopState.FromReply(Reply(info, sdk));

        Assert.False(state.CanReconnect);
        Assert.True(state.NeedsAttention);
        Assert.Contains(guidance, state.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SpatialAnalyzerApplicationState.Unspecified, false)]
    [InlineData(SpatialAnalyzerApplicationState.NotRunning, false)]
    [InlineData(SpatialAnalyzerApplicationState.Starting, false)]
    [InlineData(SpatialAnalyzerApplicationState.Running, true)]
    [InlineData(SpatialAnalyzerApplicationState.Closing, false)]
    [InlineData(SpatialAnalyzerApplicationState.Exited, false)]
    [InlineData(SpatialAnalyzerApplicationState.Ambiguous, true)]
    [InlineData(SpatialAnalyzerApplicationState.Faulted, false)]
    public void ConnectionActionsFollowTheApplicationState(SpatialAnalyzerApplicationState applicationState, bool canAttach)
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Disconnected, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var info = new GetServerInfoResponse { ActivatedSdkIdentity = new() { Version = DesktopProtocol.Target,
            Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch } };
        var disconnected = DesktopState.FromReply(Reply(info, sdk, applicationState));
        sdk.ConnectionState = SpatialAnalyzerConnectionState.Faulted;
        var faulted = DesktopState.FromReply(Reply(info, sdk, applicationState));

        Assert.Equal((canAttach, canAttach), (disconnected.CanConnect, faulted.CanReconnect));
        if (!canAttach)
        {
            Assert.Contains(DesktopProtocol.Target, disconnected.Guidance, StringComparison.Ordinal);
            Assert.Contains("select Connect", disconnected.Guidance, StringComparison.Ordinal);
            Assert.Contains(DesktopProtocol.Target, faulted.Guidance, StringComparison.Ordinal);
            Assert.Contains("select Reconnect", faulted.Guidance, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch,
        "Version mismatch", "Stop the SDK.", "first eligible instance to open")]
    [InlineData(RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable,
        "Version identity unavailable", "stop the server", "supply optional connected SA fallback evidence in Connection setup")]
    [InlineData(RuntimeIdentityEvidenceSource.OperatorAttestation, RuntimeIdentityMatchState.Mismatch,
        "Version mismatch", "Stop the server", "Clear or correct the connected SA fallback in Connection setup")]
    public void AttachedIdentityRejectionExplainsTheRequiredRecovery(RuntimeIdentityEvidenceSource source,
        RuntimeIdentityMatchState match, string heading, string action, string detail)
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            SdkGeneration = 1, ConnectionState = SpatialAnalyzerConnectionState.Connected, RecoveryState = SpatialAnalyzerSdkRecoveryState.NotRequired };
        var info = new GetServerInfoResponse { ActivatedSdkIdentity = new() { Version = DesktopProtocol.Target,
            Source = RuntimeIdentityEvidenceSource.RuntimeVerification, MatchState = RuntimeIdentityMatchState.ExactMatch },
            ConnectedSpatialAnalyzerIdentity = new() { Source = source, MatchState = match,
                Version = match == RuntimeIdentityMatchState.Mismatch ? "2026.1.0529.7" : "" } };
        var state = DesktopState.FromReply(Reply(info, sdk));
        Assert.False(state.CanConnect);
        Assert.False(state.CanReconnect);
        Assert.True(state.CanStopSdk);
        Assert.True(state.NeedsAttention);
        Assert.Equal(heading, state.Heading);
        Assert.Contains(action, state.Guidance, StringComparison.Ordinal);
        Assert.Contains(detail, state.Guidance, StringComparison.Ordinal);
        if (source == RuntimeIdentityEvidenceSource.RuntimeVerification)
        {
            Assert.Contains(DesktopProtocol.Target, state.Guidance, StringComparison.Ordinal);
            Assert.DoesNotContain("Connection setup", state.Guidance, StringComparison.Ordinal);
            Assert.DoesNotContain("stop the server", state.Guidance, StringComparison.OrdinalIgnoreCase);
        }
        if (source == RuntimeIdentityEvidenceSource.OperatorAttestation)
        {
            Assert.Contains(EnvironmentRecovery, state.Guidance, StringComparison.Ordinal);
            Assert.Contains("Connection setup or the server configuration file", state.Guidance, StringComparison.Ordinal);
            Assert.Contains("requires verified matching evidence", state.Guidance, StringComparison.Ordinal);
        }

        sdk.LastIncident = new SpatialAnalyzerSdkIncident
        {
            SdkGeneration = 1,
            ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown
        };
        sdk.SdkGeneration = 2;
        var replacement = DesktopState.FromReply(Reply(info, sdk));
        Assert.True(replacement.OutcomeUnknown);
        Assert.Equal(heading, replacement.Heading);
        Assert.Contains(detail, replacement.Guidance, StringComparison.Ordinal);
        Assert.Contains("An earlier command may have run.", replacement.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedIdentityDiagnosticCoversRuntimeMismatchAndOptionalFallback()
    {
        var feedback = DesktopActionFeedback.Rejected("runtime-identity-not-ready");
        Assert.Contains("Attachment succeeded", feedback, StringComparison.Ordinal);
        Assert.Contains("stop the SDK", feedback, StringComparison.Ordinal);
        Assert.Contains("optional fallback in Connection setup", feedback, StringComparison.Ordinal);
    }

    [Fact]
    public void AttachmentAndPartialReadinessNeverProduceReady()
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Running,
            ConnectionState = SpatialAnalyzerConnectionState.Connected, ReadyForMp = false };
        var info = new GetServerInfoResponse { ReadyForMp = true };
        var state = DesktopState.FromReply(Reply(info, sdk));
        Assert.False(state.Ready);
        Assert.Equal("Version identity unavailable", state.Heading);
        sdk.ReadyForMp = true;
        Assert.True(DesktopState.FromReply(Reply(info, sdk)).Ready);
        Assert.False(DesktopState.FromReply(Reply(info, sdk) with { HostState = "Stopping" }).Ready);
        Assert.False(DesktopState.FromReply(Reply(info, sdk)).Unavailable().Ready);
    }

    [Fact]
    public void MonitorCannotUseLifecycleControlsAndUnknownOutcomePersistsAlongsideReadiness()
    {
        var sdk = new SpatialAnalyzerSdkLifecycleState { SdkState = SpatialAnalyzerSdkState.Ready, ReadyForMp = true,
            SdkGeneration = 7, RecoveryState = SpatialAnalyzerSdkRecoveryState.RecoveryAvailable,
            LastIncident = new SpatialAnalyzerSdkIncident { ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown } };
        var state = DesktopState.FromReply(Reply(new() { ReadyForMp = true }, sdk) with { CanManage = false });
        Assert.True(state.Ready);
        Assert.True(state.OutcomeUnknown);
        Assert.True(state.NeedsAttention);
        Assert.False(state.CanStartSdk);
        Assert.False(state.CanConnect);
        Assert.False(state.CanRecover);
        Assert.False(state.CanStopSdk);
        Assert.Equal("Ready — earlier command outcome unknown", state.Heading);
    }

    [Fact]
    public void CuratedActivityRejectsWrongInstancesAndDiscardsRawText()
    {
        var instance = DesktopProtocol.NewInstance();
        var json = LogRecord(instance);
        var entry = ActivityReader.Parse(json, instance);
        Assert.NotNull(entry);
        Assert.Equal("Execution", entry.Category);
        Assert.Contains("StartedOutcomeUnknown", entry.Details, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(entry), StringComparison.Ordinal);
        Assert.Null(ActivityReader.Parse(json, DesktopProtocol.NewInstance()));
        Assert.Null(ActivityReader.Parse(json.Replace("ExecutionResolved", "SECRET", StringComparison.Ordinal), instance));
        Assert.Null(ActivityReader.Parse("{partial", instance));
        Assert.Null(ActivityReader.Parse(new string('x', 17 * 1024), instance));
    }

    [Fact]
    public void RestartedServersDoNotInheritCachedActivityFromThePreviousInstance()
    {
        var directory = Path.Combine(Path.GetTempPath(), "briosa-activity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var first = DesktopProtocol.NewInstance();
        var second = DesktopProtocol.NewInstance();
        var path = Path.Combine(directory, "briosa-" + first + "-20260915.jsonl");
        try
        {
            File.WriteAllText(path, LogRecord(first) + "\n");
            var reader = new ActivityReader();
            reader.ReadRecent(directory, first);
            Assert.Single(reader.Entries);
            reader.ReadRecent(directory, second);
            Assert.Empty(reader.Entries);
            Assert.Equal("No log file is available yet.", reader.Status);
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Theory]
    [InlineData("SA 2024.1.0508.5 ( x86 ) SENTINEL-c4f1", RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable, "Unavailable")]
    [InlineData("SENTINEL-c4f1", RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable, "Unavailable")]
    [InlineData("SENTINEL-c4f1", RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch, "Unavailable")]
    [InlineData("2026.1.0529", RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch, "Unavailable")]
    [InlineData(DesktopProtocol.Target, RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.ExactMatch, DesktopProtocol.Target)]
    [InlineData("2026.1.0529.7", RuntimeIdentityEvidenceSource.OperatorAttestation, RuntimeIdentityMatchState.Mismatch, "2026.1.0529.7")]
    public void IdentityTextShowsOnlyAvailableEvidenceWithASafeVersion(string version, RuntimeIdentityEvidenceSource source,
        RuntimeIdentityMatchState match, string expectedVersion)
    {
        var identity = new RuntimeIdentityEvidence { Version = version, Source = source, MatchState = match };
        Assert.StartsWith(expectedVersion + " · ", DesktopState.IdentityText(identity), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SA 2024.1.0508.5 ( x86 ) SENTINEL-c4f1", RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable)]
    [InlineData("SENTINEL-c4f1", RuntimeIdentityEvidenceSource.Unavailable, RuntimeIdentityMatchState.Unavailable)]
    [InlineData("SENTINEL-c4f1", RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch)]
    [InlineData("C:\\SECRET", RuntimeIdentityEvidenceSource.RuntimeVerification, RuntimeIdentityMatchState.Mismatch)]
    public void SupportBundleContainsOnlyProjectedFieldsAndCanReplaceAnExport(string version,
        RuntimeIdentityEvidenceSource source, RuntimeIdentityMatchState match)
    {
        var directory = Path.Combine(Path.GetTempPath(), "briosa-desktop-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "support.zip");
        try
        {
            // Include the worker probe's malformed text and a token that passes the generic version filter.
            var evidence = new RuntimeIdentityEvidence { Version = version, Source = source, MatchState = match };
            var state = DesktopState.FromReply(Reply(new()
            {
                Version = new() { BriosaVersion = "1.0.0", SourceRevision = "SECRET", InteropFingerprint = "SECRET" },
                ActivatedSdkIdentity = evidence,
                ConnectedSpatialAnalyzerIdentity = evidence
            }, new() { DiagnosticCode = "C:\\SECRET" }) with { LogDirectory = "C:\\SECRET", Endpoint = "http://127.0.0.1:1234" });
            var entry = ActivityReader.Parse(LogRecord("0123456789abcdef0123456789abcdef"), "0123456789abcdef0123456789abcdef")!;
            SupportBundle.Export(path, state, [entry], true, directory);
            SupportBundle.Export(path, state, [entry], true, directory);
            using var archive = ZipFile.OpenRead(path);
            Assert.Equal(2, archive.Entries.Count);
            foreach (var item in archive.Entries)
            {
                using var reader = new StreamReader(item.Open());
                var text = reader.ReadToEnd();
                Assert.DoesNotContain("SECRET", text, StringComparison.Ordinal);
                Assert.DoesNotContain("SENTINEL-c4f1", text, StringComparison.Ordinal);
                Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Credential", text, StringComparison.Ordinal);
                if (item.Name == "status.json")
                {
                    using var status = JsonDocument.Parse(text);
                    Assert.Equal("Unavailable", status.RootElement.GetProperty("sdkIdentity").GetProperty("version").GetString());
                    Assert.Equal("Unavailable", status.RootElement.GetProperty("saIdentity").GetProperty("version").GetString());
                }
            }
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }

    [Fact]
    public async Task FramingRejectsOversizeAndTruncatedMessages()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, DesktopProtocol.MaximumMessageBytes + 1);
        using var oversized = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(() => DesktopProtocol.ReadAsync<DesktopRequest>(oversized, CancellationToken.None));
        using var truncated = new MemoryStream([1, 0, 0, 0]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => DesktopProtocol.ReadAsync<DesktopRequest>(truncated, CancellationToken.None));
        using var stream = new MemoryStream();
        var request = new DesktopRequest(DesktopProtocol.NewInstance());
        await DesktopProtocol.WriteAsync(stream, request, CancellationToken.None);
        stream.Position = 0;
        Assert.Equal(request, await DesktopProtocol.ReadAsync<DesktopRequest>(stream, CancellationToken.None));
    }

    [Fact]
    public async Task ConnectingToAServerThatExitedEndsWithinTheConnectionBound()
    {
        // No listener exists for this instance, as after its server exited. The caller supplies no cancellation.
        var send = DesktopProtocol.SendAsync(new(DesktopProtocol.NewInstance()), CancellationToken.None);
        var finished = await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.Same(send, finished);
        await Assert.ThrowsAsync<TimeoutException>(() => send);
    }

    [Fact]
    public void OwnershipRequiresACompletePerLaunchCredential()
    {
        var credential = DesktopProtocol.NewCredential();
        Assert.True(DesktopProtocol.CredentialMatches(credential, credential));
        Assert.False(DesktopProtocol.CredentialMatches(null, null));
        Assert.False(DesktopProtocol.CredentialMatches(credential, ""));
        Assert.False(DesktopProtocol.CredentialMatches(credential, DesktopProtocol.NewCredential()));
        Assert.Throws<ArgumentException>(() => DesktopProtocol.PipeName("../../another-server"));
    }

    private static DesktopReply Reply(GetServerInfoResponse info, SpatialAnalyzerSdkLifecycleState sdk,
        SpatialAnalyzerApplicationState application = SpatialAnalyzerApplicationState.Running) => new()
    {
        Instance = DesktopProtocol.NewInstance(), Target = DesktopProtocol.Target, Endpoint = "http://127.0.0.1:50051",
        HostState = "Running", CanManage = true, ServerInfoJson = JsonFormatter.Default.Format(info),
        SdkStateJson = JsonFormatter.Default.Format(sdk),
        ApplicationStateJson = JsonFormatter.Default.Format(new SpatialAnalyzerLifecycleState { ApplicationState = application })
    };

    private static string LogRecord(string instance) => JsonSerializer.Serialize(new
    {
        Timestamp = DateTimeOffset.UtcNow, Level = "Error", MessageTemplate = "ExecutionResolved",
        Exception = "SECRET", RenderedMessage = "C:\\SECRET",
        Properties = new
        {
            SchemaVersion = 1, ServerInstanceId = instance, SpatialAnalyzerTarget = DesktopProtocol.Target,
            ExecutionDisposition = "StartedOutcomeUnknown", DiagnosticCode = "worker-watchdog-timeout", Geometry = "SECRET",
            OperationId = "GetWorkingFrameProperties", CorrelationId = Guid.NewGuid(), MpResultCode = 2
        }
    });
}
