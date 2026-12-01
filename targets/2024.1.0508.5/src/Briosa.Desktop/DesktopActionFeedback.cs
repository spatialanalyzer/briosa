namespace Briosa.Desktop;

public static class DesktopActionFeedback
{
    // The text names no evidence source. The state that arrives with a rejection can already
    // describe a later generation, so only Overview, which is rendered from the current state,
    // says which recovery applies.
    public static string Rejected(string? diagnostic) => diagnostic switch
    {
        "runtime-identity-not-ready" => "Attachment succeeded, but version checks blocked commands. For a runtime mismatch, stop the SDK and make sure the matching SpatialAnalyzer owns SDK communication. If Briosa could not read a version, review the optional fallback in Connection setup.",
        "activated-sdk-version-mismatch" => "An activated SDK version mismatch blocked the connection. Follow the recovery steps in Overview.",
        "spatial-analyzer-application-not-found" => "The matching SpatialAnalyzer application was not found. Open it, then connect again.",
        "sdk-client-activation-failed" => "Windows could not activate the SDK. Check the matching SpatialAnalyzer installation and SDK registration before recovery.",
        "sdk-reconnect-not-required" => "The SDK is already ready. Reconnection is unnecessary.",
        _ => "The server rejected the action. Review its current state. Diagnostic: " + SafeText.Code(diagnostic)
    };
}
