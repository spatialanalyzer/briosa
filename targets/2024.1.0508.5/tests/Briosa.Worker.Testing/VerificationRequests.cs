using Briosa.Worker.Control;

namespace Briosa.Worker.Testing;

/// <summary>Readiness requests as the host sends them for this exact target.</summary>
internal static class VerificationRequests
{
    public const string TargetVersion = "2024.1.0508.5";

    /// <summary>No connected-SA attestation: only a runtime-verified exact match arms.</summary>
    public static WorkerExecutionVerificationRequest Unattested { get; } = new(TargetVersion, false);

    /// <summary>A matching connected-SA attestation may stand in for unrecognized text.</summary>
    public static WorkerExecutionVerificationRequest Attested { get; } = new(TargetVersion, true);
}
