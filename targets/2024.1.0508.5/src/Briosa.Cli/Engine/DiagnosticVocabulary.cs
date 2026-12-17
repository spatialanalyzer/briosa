using System.Collections.Frozen;

namespace Briosa.Cli.Engine;

/// <summary>
/// The diagnostic codes standard error may name. A code the CLI itself produced
/// (failure source <c>cli</c> or <c>transport</c>) is one of its own fixed literals.
/// A code the server sent is printed only when it is one of the server's documented
/// codes on this target; any other server text, however it is spelled, is replaced by
/// <see cref="ServerFallback"/>. The envelope on standard output still carries the
/// server's code as data.
/// </summary>
internal static class DiagnosticVocabulary
{
    public const string ServerFallback = "server-diagnostic";

    private static readonly FrozenSet<string> ServerCodes = new[]
    {
        "request-validation-failed", "caller-restriction-invalid", "request-encoding-rejected",
        "operation-policy-denied", "operation-option-denied", "caller-restriction-denied",
        "caller-restriction-option-denied", "operation-unsupported", "operation-binding-mismatch",
        "operation-risk-unreviewed", "operation-isolation-unreviewed", "operation-request-unclassified",
        "operation-isolation-unsupported", "operation-option-isolation-unsupported", "operation-duration-unreviewed",
        "worker-admission-full", "queued-request-abandoned", "client-wait-cancelled", "mp-command-failed",
        "execute-step-rejected", "sdk-argument-rejected", "sdk-mp-result-retrieval-failed",
        "sdk-output-collection-item-collection-missing", "sdk-output-collection-item-name-missing",
        "sdk-output-collection-item-type-omitted", "sdk-output-collection-item-type-unrecognized",
        "sdk-output-collection-object-collection-missing", "sdk-output-collection-object-name-missing",
        "sdk-output-collection-object-type-omitted", "sdk-output-collection-object-type-unrecognized",
        "sdk-output-getter-rejected", "sdk-output-retrieval-failed",
        "sdk-call-faulted-before-execute", "sdk-execute-step-faulted",
        "sdk-mp-result-retrieval-faulted", "sdk-output-getter-faulted", "sdk-output-getter-refused",
        "worker-output-encoding-rejected",
        "worker-output-shape-invalid", "worker-result-missing", "result-mapping-failed",
        "request-violation-after-mapping", "internal-operation-failure", "worker-execution-failed",
        "worker-execution-watchdog-timeout", "sa-modal-dialog-open",
        "sdk-connection-not-ready", "runtime-identity-not-ready", "sdk-recovery-required", "sdk-operator-action-required"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> LifecycleCodes = new[]
    {
        "activated-sdk-version-mismatch", SdkLifecycleResult.IdentityNotReadyCode,
        "sdk-already-active", "sdk-already-connected", "sdk-generation-required", "sdk-generation-stale",
        SdkLifecycleResult.RequestWithdrawnCode, "sdk-lifecycle-caller-stopped-waiting",
        "sdk-lifecycle-state-changed", "sdk-lifecycle-transition-in-progress", "sdk-not-running",
        "sdk-reconnect-not-required", "sdk-recovery-mode-invalid", "sdk-recovery-not-required",
        "sdk-recovery-required", "spatial-analyzer-application-not-found", "worker-supervisor-stopping",
        "sdk-client-activation-failed", "sdk-connection-control-failed", "sdk-connection-failed",
        "sdk-connection-not-ready", "sdk-operator-action-required", "sdk-process-exited",
        "sdk-process-liveness-unavailable", "connect-ex-failed", "connect-ex-timeout", "connect-ex-unavailable",
        "execution-readiness-control-failed", "execution-readiness-probe-failed",
        "execution-readiness-probe-mp-failed", "execution-readiness-probe-output-invalid",
        "execution-readiness-probe-rejected", "execution-readiness-probe-timeout",
        "execution-readiness-worker-exited", "interaction-mode-apply-timeout", "interaction-mode-not-applied",
        "worker-already-exited", "worker-control-failed", "worker-execution-consumer-failed",
        "worker-execution-control-failed", "worker-exited", "worker-exited-during-connect",
        "worker-heartbeat-monitor-failed", "worker-heartbeat-timeout", "worker-invalid-heartbeat",
        "worker-ready-identity-not-ready", "worker-resources-unreleased", "worker-startup-failed",
        "worker-startup-timeout", "worker-stop-ack-failed", "worker-stop-ack-timeout",
        "worker-stop-exit-failed", "worker-stop-exit-timeout", "worker-stop-send-failed",
        "worker-stop-send-timeout", "worker-termination-unconfirmed",
        "application-generation-required", "application-generation-stale",
        "application-lifecycle-caller-stopped-waiting", "application-lifecycle-request-withdrawn",
        "application-lifecycle-transition-in-progress", "sdk-must-be-stopped-first",
        "sdk-state-prevents-spatial-analyzer-launch", "spatial-analyzer-already-running",
        "spatial-analyzer-close-not-accepted", "spatial-analyzer-executable-invalid",
        "spatial-analyzer-exited-during-startup", "spatial-analyzer-file-version-mismatch",
        "spatial-analyzer-installation-ambiguous", "spatial-analyzer-installation-not-found",
        "spatial-analyzer-instrument-name-invalid", "spatial-analyzer-job-file-invalid",
        "spatial-analyzer-job-file-not-found", "spatial-analyzer-launch-failed", "spatial-analyzer-not-owned",
        "spatial-analyzer-shutdown-timeout", "spatial-analyzer-startup-timeout"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The code to show on standard error for a failure, or null for none.</summary>
    public static string? Printable(string? source, string? code, bool lifecycle = false)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        var local = source is "cli" or "transport";
        var reviewed = local ? IsWellFormed(code) : ServerCodes.Contains(code) ||
            (lifecycle && LifecycleCodes.Contains(code));
        return reviewed ? code : ServerFallback;
    }

    private static bool IsWellFormed(string code) =>
        code.Length is > 0 and <= 80 && code.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');
}
