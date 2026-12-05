using System.Text.Json.Nodes;

namespace Briosa.Cli.Engine;

internal static class LifecycleResult
{
    public const string ReadStateGuidance = "Read lifecycle status before deciding what to do next. Do not resend this request automatically.";

    public static JsonObject CreateRequest(string rpc) => new()
    {
        ["rpc"] = rpc,
        ["request_sent"] = false,
        ["acceptance"] = "not_accepted",
        ["completion"] = null,
        ["effect"] = null,
        ["evidence"] = "cli",
        ["failure_kind"] = null,
        ["recovery_guidance"] = null,
        ["deadline_milliseconds"] = null
    };

    public static void Unknown(BridgeEnvelope envelope, JsonObject facts, string source, string code,
        string? evidence = null)
    {
        envelope.Outcome = BridgeOutcome.LifecycleOutcomeUnknown;
        envelope.Failure = BridgeEngine.Failure(source, code);
        facts["acceptance"] = "unknown";
        facts["completion"] = "unknown";
        facts["effect"] = "unknown";
        facts["evidence"] = evidence;
        facts["failure_kind"] = null;
        facts["recovery_guidance"] = null;
        envelope.Guidance.Clear();
        envelope.Guidance.Add(ReadStateGuidance);
    }
}
