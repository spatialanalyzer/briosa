using System.Buffers.Binary;
using Briosa.Worker.Control;

namespace Briosa.Worker.Tests;

public sealed class WorkerControlExecutionVerificationTests
{
    [Fact]
    public void VerificationResultRoundTripsOnlySafeState()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var correlationId = Guid.NewGuid();
        var connection = new WorkerConnectionSnapshot(
            WorkerConnectionState.Connected,
            WorkerExecutionReadinessState.ExecutionReady,
            StatusCode: 0,
            Attempt: 1,
            MaximumAttempts: 1,
            "execution-readiness-verified",
            DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(
                new WorkerRuntimeIdentityEvidence(
                    "2024.1.0508.5",
                    WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                new WorkerRuntimeIdentityEvidence(
                    Version: null,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable)));

        channel.Send(WorkerControlMessage.ExecutionVerificationResult(
            correlationId,
            connection));
        stream.Position = 0;
        var received = channel.Receive();

        Assert.Equal(
            WorkerControlMessageKind.ExecutionVerificationResult,
            received.Kind);
        Assert.Equal(correlationId, received.CorrelationId);
        Assert.Equal(connection, received.Connection);
        Assert.Equal(
            "2024.1.0508.5",
            received.Connection!.RuntimeIdentity!.ActivatedSdk.Version);
        Assert.Null(
            received.Connection.RuntimeIdentity.ConnectedSpatialAnalyzer.Version);
        Assert.Null(received.Command);
        Assert.Null(received.ExecutionResponse);
        Assert.DoesNotContain(
            typeof(WorkerConnectionSnapshot).GetProperties(),
            property => property.Name.Contains("Host", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void VerificationResultRequiresConnectionSnapshot()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var invalid = new WorkerControlMessage(
            WorkerControlProtocol.CurrentVersion,
            WorkerControlMessageKind.ExecutionVerificationResult,
            Guid.NewGuid());

        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(invalid));
    }

    [Fact]
    public void RuntimeVerifiedIdentityRequiresAnObservedVersion()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var connection = new WorkerConnectionSnapshot(
            WorkerConnectionState.Connected,
            WorkerExecutionReadinessState.Unverified,
            StatusCode: 0,
            Attempt: 1,
            MaximumAttempts: 1,
            "connect-ex-connected",
            DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(
                new WorkerRuntimeIdentityEvidence(
                    Version: null,
                    WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                new WorkerRuntimeIdentityEvidence(
                    Version: null,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable)));

        Assert.Throws<WorkerMessageRejectedException>(() =>
            channel.Send(WorkerControlMessage.Ready(12, connection)));
    }

    public static TheoryData<string> MalformedRuntimeVersions => new()
    {
        "2026.1\nforged",
        new string('x', 129)
    };

    [Theory]
    [MemberData(nameof(MalformedRuntimeVersions))]
    public void RuntimeVerifiedIdentityRejectsUnsafeVersionShape(string version)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var connection = new WorkerConnectionSnapshot(
            WorkerConnectionState.Connected,
            WorkerExecutionReadinessState.Unverified,
            StatusCode: 0,
            Attempt: 1,
            MaximumAttempts: 1,
            "connect-ex-connected",
            DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(
                new WorkerRuntimeIdentityEvidence(
                    version,
                    WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                new WorkerRuntimeIdentityEvidence(
                    Version: null,
                    WorkerRuntimeIdentityEvidenceSource.Unavailable)));

        Assert.Throws<WorkerMessageRejectedException>(() =>
            channel.Send(WorkerControlMessage.Ready(12, connection)));
    }

    [Fact]
    public void ReadyRejectsPeersThatDoNotShareSingleNameGetterSemantics()
    {
        // Version 28 cannot recover an item from the typed getter after a completed step.
        // Refuse a mismatched peer before any command runs.
        foreach (var version in new[] { 26, 27, 28, 30 })
        {
            using var stream = new MemoryStream(Frame(Rewrite(
                WorkerControlMessage.Ready(12, Connection(WorkerExecutionReadinessState.Unverified, Unavailable)),
                version)));
            using var channel = new WorkerControlChannel(stream);
            Assert.Throws<InvalidDataException>(() => channel.Receive());
        }

        Assert.Equal(29, WorkerControlProtocol.CurrentVersion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerificationRequestCarriesTheTargetAndOnlyTheAttestationFlag(bool attested)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var request = new WorkerExecutionVerificationRequest("2024.1.0508.5", attested);

        channel.Send(WorkerControlMessage.VerifyExecution(Guid.NewGuid(), request));
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray(), sizeof(int), (int)stream.Length - sizeof(int));
        stream.Position = 0;
        var received = channel.Receive();

        Assert.Equal(WorkerControlMessageKind.VerifyExecution, received.Kind);
        Assert.Equal(request, received.Verification);
        Assert.DoesNotContain("reference", json, StringComparison.OrdinalIgnoreCase);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(
            ["expectedSpatialAnalyzerVersion", "matchingConnectedSpatialAnalyzerAttestation"],
            document.RootElement.GetProperty("verification").EnumerateObject().Select(property => property.Name));
    }

    public static TheoryData<string> NonCanonicalVersions => new()
    {
        "SA 2024.1.0508.5 ( x64 )",
        "2026.1.0529",
        "2024.1.0508.5.0",
        "2026,1,0529,7",
        " 2024.1.0508.5",
        "2024.1.0508.5 ",
        "123456789.1.0529.7",
        "２０２６.1.0529.7",
        "2025.0"
    };

    [Theory]
    [MemberData(nameof(NonCanonicalVersions))]
    public void VerificationRequestRequiresACanonicalExpectedVersion(string version)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);

        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(
            WorkerControlMessage.VerifyExecution(Guid.NewGuid(), new WorkerExecutionVerificationRequest(version, true))));
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void OnlyAVerificationRequestCarriesTheRequestAndItMustCarryIt()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var request = new WorkerExecutionVerificationRequest("2024.1.0508.5", false);

        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(new WorkerControlMessage(
            WorkerControlProtocol.CurrentVersion, WorkerControlMessageKind.VerifyExecution, Guid.NewGuid())));
        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(
            WorkerControlMessage.Ping(Guid.NewGuid()) with { Verification = request }));
        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(
            WorkerControlMessage.Connect(Guid.NewGuid()) with { Verification = request }));
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(WorkerExecutionReadinessState.ExecutionReady, true)]
    [InlineData(WorkerExecutionReadinessState.Unverified, true)]
    [InlineData(WorkerExecutionReadinessState.OperatorRecoveryRequired, true)]
    [InlineData(WorkerExecutionReadinessState.Verifying, false)]
    [InlineData(WorkerExecutionReadinessState.CompetingClientSuspected, false)]
    public void VerificationResultAcceptsAHeldBackAttachment(WorkerExecutionReadinessState readiness, bool accepted)
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var message = WorkerControlMessage.ExecutionVerificationResult(Guid.NewGuid(),
            Connection(readiness, new("2026.1.0529.7", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)));

        if (accepted)
        {
            channel.Send(message);
            stream.Position = 0;
            Assert.Equal(message.Connection, channel.Receive().Connection);
        }
        else
        {
            Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(message));
        }
    }

    // A runtime-verified connected SA version comes from SpatialAnalyzer output, so
    // every snapshot that carries one must hold the canonical form only.
    [Theory]
    [MemberData(nameof(NonCanonicalVersions))]
    public void RuntimeVerifiedConnectedVersionMustBeCanonicalInEverySnapshot(string version)
    {
        var connected = Connection(WorkerExecutionReadinessState.Unverified,
            new(version, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified));
        WorkerControlMessage[] messages =
        [
            WorkerControlMessage.Ready(12, connected),
            WorkerControlMessage.Pong(Guid.NewGuid(), connected),
            WorkerControlMessage.ConnectionResult(Guid.NewGuid(), connected),
            WorkerControlMessage.ExecutionVerificationResult(Guid.NewGuid(), connected),
            WorkerControlMessage.ExecutionResult(Guid.NewGuid(), new WorkerExecutionResponse(
                WorkerExecutionResponseStatus.Unavailable, null, connected, "sdk-connection-not-ready"))
        ];

        foreach (var message in messages)
        {
            using var stream = new MemoryStream();
            using var channel = new WorkerControlChannel(stream, leaveOpen: true);
            Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(message));

            // A peer that writes the frame anyway is rejected on receipt.
            using var incoming = new MemoryStream(Frame(ReplaceConnectedVersion(message, version)));
            using var receiver = new WorkerControlChannel(incoming);
            Assert.Throws<InvalidDataException>(() => receiver.Receive());
        }
    }

    // P2 (#492 review): a payload belongs to one kind. A stray execution response on any
    // other kind would carry a nested connection snapshot past validation.
    public static TheoryData<WorkerControlMessageKind> KindsWithoutAnExecutionResponse => new()
    {
        WorkerControlMessageKind.Ready,
        WorkerControlMessageKind.Ping,
        WorkerControlMessageKind.Pong,
        WorkerControlMessageKind.Stop,
        WorkerControlMessageKind.Stopped,
        WorkerControlMessageKind.Connect,
        WorkerControlMessageKind.ConnectionResult,
        WorkerControlMessageKind.VerifyExecution,
        WorkerControlMessageKind.ExecutionVerificationResult,
        WorkerControlMessageKind.Execute
    };

    [Theory]
    [MemberData(nameof(KindsWithoutAnExecutionResponse))]
    public void AStrayExecutionResponseIsRejectedOnSendAndReceipt(WorkerControlMessageKind kind)
    {
        var connection = Connection(WorkerExecutionReadinessState.Unverified, Unavailable);
        var valid = Message(kind, connection);
        var stray = valid with
        {
            ExecutionResponse = new WorkerExecutionResponse(WorkerExecutionResponseStatus.Unavailable, null,
                Connection(WorkerExecutionReadinessState.Unverified,
                    new("9999.9999.9999.9999", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)),
                "sdk-connection-not-ready")
        };
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);

        // The valid message is accepted; only the stray payload is refused.
        channel.Send(valid);
        stream.SetLength(0);
        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(stray));
        Assert.Equal(0, stream.Length);

        // A peer that writes it anyway: refused on receipt, whether the nested snapshot
        // is otherwise valid (only the payload rule catches it) or carries the probe's text.
        var json = Json(stray with { ExecutionResponse = null });
        var response = Json(WorkerControlMessage.ExecutionResult(Guid.NewGuid(), stray.ExecutionResponse!));
        var nested = response[response.IndexOf("\"executionResponse\"", StringComparison.Ordinal)..^1];
        foreach (var version in new[] { "9999.9999.9999.9999", "SA 2024.1.0508.5 ( x64 )" })
        {
            var forged = json[..^1] + "," + nested.Replace("9999.9999.9999.9999", version, StringComparison.Ordinal) + "}";
            using var incoming = new MemoryStream(Frame(forged));
            using var receiver = new WorkerControlChannel(incoming);
            Assert.Throws<InvalidDataException>(() => receiver.Receive());
        }
    }

    [Fact]
    public void AStrayCommandIsRejectedOnSend()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var command = new WorkerMpCommand("stray", "Stray", [], []);

        Assert.Throws<WorkerMessageRejectedException>(() =>
            channel.Send(WorkerControlMessage.Ping(Guid.NewGuid()) with { Command = command }));
        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(
            WorkerControlMessage.VerifyExecution(Guid.NewGuid(), new("2024.1.0508.5", false)) with { Command = command }));
        Assert.Equal(0, stream.Length);
    }

    // P3 (#492 review): a request without its attestation flag would consume the
    // attachment's one verification on a guessed value, so both fields are required.
    [Theory]
    [InlineData("matchingConnectedSpatialAnalyzerAttestation")]
    [InlineData("expectedSpatialAnalyzerVersion")]
    public void AVerificationRequestMissingAFieldIsRejectedOnReceipt(string missing)
    {
        var json = Json(WorkerControlMessage.VerifyExecution(Guid.NewGuid(), new("2024.1.0508.5", false)));
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var verification = document.RootElement.GetProperty("verification");
        var kept = string.Join(",", verification.EnumerateObject()
            .Where(property => property.Name != missing)
            .Select(property => property.ToString()));
        var forged = json.Replace(verification.GetRawText(), "{" + kept + "}", StringComparison.Ordinal);
        Assert.DoesNotContain(missing, forged, StringComparison.Ordinal);

        using var incoming = new MemoryStream(Frame(forged));
        using var receiver = new WorkerControlChannel(incoming);
        Assert.Throws<InvalidDataException>(() => receiver.Receive());
    }

    private static WorkerControlMessage Message(WorkerControlMessageKind kind, WorkerConnectionSnapshot connection) =>
        kind switch
        {
            WorkerControlMessageKind.Ready => WorkerControlMessage.Ready(12, connection),
            WorkerControlMessageKind.Ping => WorkerControlMessage.Ping(Guid.NewGuid()),
            WorkerControlMessageKind.Pong => WorkerControlMessage.Pong(Guid.NewGuid(), connection),
            WorkerControlMessageKind.Stop => WorkerControlMessage.Stop(Guid.NewGuid()),
            WorkerControlMessageKind.Stopped => WorkerControlMessage.Stopped(Guid.NewGuid()),
            WorkerControlMessageKind.Connect => WorkerControlMessage.Connect(Guid.NewGuid()),
            WorkerControlMessageKind.ConnectionResult => WorkerControlMessage.ConnectionResult(Guid.NewGuid(), connection),
            WorkerControlMessageKind.VerifyExecution =>
                WorkerControlMessage.VerifyExecution(Guid.NewGuid(), new("2024.1.0508.5", false)),
            WorkerControlMessageKind.ExecutionVerificationResult =>
                WorkerControlMessage.ExecutionVerificationResult(Guid.NewGuid(), connection),
            _ => WorkerControlMessage.Execute(Guid.NewGuid(), new WorkerMpCommand("normal", "Normal", [], []))
        };

    [Fact]
    public void TheActivatedSdkVersionKeepsItsOwnBoundedShape()
    {
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        var connection = Connection(WorkerExecutionReadinessState.Unverified, Unavailable) with
        {
            RuntimeIdentity = new WorkerRuntimeIdentitySnapshot(
                new("2025.0", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified), Unavailable)
        };

        channel.Send(WorkerControlMessage.Ready(12, connection));
        stream.Position = 0;
        Assert.Equal("2025.0", channel.Receive().Connection!.RuntimeIdentity!.ActivatedSdk.Version);
    }

    private static readonly WorkerRuntimeIdentityEvidence Unavailable =
        new(Version: null, WorkerRuntimeIdentityEvidenceSource.Unavailable);

    private static WorkerConnectionSnapshot Connection(
        WorkerExecutionReadinessState readiness, WorkerRuntimeIdentityEvidence connectedSpatialAnalyzer) =>
        new(WorkerConnectionState.Connected, readiness, StatusCode: 0, Attempt: 1, MaximumAttempts: 1,
            "connect-ex-connected", DateTimeOffset.UnixEpoch,
            new WorkerRuntimeIdentitySnapshot(
                new("2024.1.0508.5", WorkerRuntimeIdentityEvidenceSource.RuntimeVerified),
                connectedSpatialAnalyzer));

    // Encodes the message with a canonical connected version, then writes the given
    // text in its place, which the channel itself refuses to send.
    private static string ReplaceConnectedVersion(WorkerControlMessage message, string version)
    {
        const string Placeholder = "9999.9999.9999.9999";
        var canonical = message.Kind == WorkerControlMessageKind.ExecutionResult
            ? message with
            {
                ExecutionResponse = new WorkerExecutionResponse(
                    message.ExecutionResponse!.Status,
                    message.ExecutionResponse.Execution,
                    WithConnectedVersion(message.ExecutionResponse.Connection, Placeholder),
                    message.ExecutionResponse.DiagnosticCode)
            }
            : message with { Connection = WithConnectedVersion(message.Connection!, Placeholder) };
        var json = Json(canonical);
        Assert.Contains(Placeholder, json, StringComparison.Ordinal);
        return json.Replace(Placeholder,
            System.Text.Json.JsonEncodedText.Encode(version).ToString(), StringComparison.Ordinal);
    }

    private static WorkerConnectionSnapshot WithConnectedVersion(WorkerConnectionSnapshot connection, string version) =>
        connection with
        {
            RuntimeIdentity = connection.RuntimeIdentity! with
            {
                ConnectedSpatialAnalyzer = new(version, WorkerRuntimeIdentityEvidenceSource.RuntimeVerified)
            }
        };

    private static string Rewrite(WorkerControlMessage message, int version) =>
        Json(message).Replace(
            $"\"protocolVersion\":{WorkerControlProtocol.CurrentVersion}",
            $"\"protocolVersion\":{version.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            StringComparison.Ordinal);

    private static string Json(WorkerControlMessage message)
    {
        using var frame = new MemoryStream();
        using (var encoder = new WorkerControlChannel(frame, leaveOpen: true))
        {
            encoder.Send(message);
        }

        return System.Text.Encoding.UTF8.GetString(frame.ToArray(), sizeof(int), (int)frame.Length - sizeof(int));
    }

    private static byte[] Frame(string json)
    {
        var payload = System.Text.Encoding.UTF8.GetBytes(json);
        var frame = new byte[sizeof(int) + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame, sizeof(int));
        return frame;
    }
}
