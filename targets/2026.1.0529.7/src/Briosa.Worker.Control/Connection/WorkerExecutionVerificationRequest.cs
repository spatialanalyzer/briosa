using System.Text.Json.Serialization;

namespace Briosa.Worker.Control;

/// <summary>
/// The host's half of the one readiness exchange
/// (<see cref="WorkerControlMessageKind.VerifyExecution"/>). The worker reads the
/// connected SpatialAnalyzer version with its readiness probe and arms execution
/// only when that version, as a canonical version, equals
/// <paramref name="ExpectedSpatialAnalyzerVersion"/>, or when the probe's text was
/// not recognized and <paramref name="MatchingConnectedSpatialAnalyzerAttestation"/>
/// is <see langword="true"/>. A version the probe recognized always takes
/// precedence over the attestation. The attestation's reference never leaves the
/// host; the worker learns only whether a matching attestation is configured.
/// Both properties are required on the wire: a request without the flag would
/// consume the attachment's one verification on a guessed value.
/// </summary>
/// <param name="ExpectedSpatialAnalyzerVersion">
/// The exact SpatialAnalyzer release the host is built for, in canonical form
/// (<see cref="WorkerSpatialAnalyzerVersion.IsCanonical"/>).
/// </param>
/// <param name="MatchingConnectedSpatialAnalyzerAttestation">
/// Whether the host holds an operator attestation of the connected SpatialAnalyzer
/// release that equals <paramref name="ExpectedSpatialAnalyzerVersion"/>.
/// </param>
public sealed record WorkerExecutionVerificationRequest(
    [property: JsonRequired] string ExpectedSpatialAnalyzerVersion,
    [property: JsonRequired] bool MatchingConnectedSpatialAnalyzerAttestation);
