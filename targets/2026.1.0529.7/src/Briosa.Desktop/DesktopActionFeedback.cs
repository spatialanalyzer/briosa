namespace Briosa.Desktop;

public static class DesktopActionFeedback
{
    public static string Rejected(string? diagnostic, RuntimeIdentityEvidenceSource? activatedSdkSource = null) => diagnostic switch
    {
        "runtime-identity-not-ready" => "Attachment succeeded, but version checks blocked commands. For a runtime mismatch, stop the SDK and make sure the matching SpatialAnalyzer owns SDK communication. If Briosa could not read a version, review the optional fallback in Connection setup.",
        "activated-sdk-version-mismatch" => activatedSdkSource switch
        {
            RuntimeIdentityEvidenceSource.RuntimeVerification => "The SDK version read at runtime blocked the connection. See the registration steps in Overview.",
            RuntimeIdentityEvidenceSource.OperatorAttestation => "The activated SDK fallback blocked the connection. See the fallback steps in Overview.",
            _ => "An activated SDK version mismatch blocked the connection. Review the version evidence in Overview."
        },
        "spatial-analyzer-application-not-found" => "The matching SpatialAnalyzer application was not found. Open it, then connect again.",
        "sdk-client-activation-failed" => "Windows could not activate the SDK. Check the matching SpatialAnalyzer installation and SDK registration before recovery.",
        "sdk-reconnect-not-required" => "The SDK is already ready. Reconnection is unnecessary.",
        _ => "The server rejected the action. Review its current state. Diagnostic: " + SafeText.Code(diagnostic)
    };
}
