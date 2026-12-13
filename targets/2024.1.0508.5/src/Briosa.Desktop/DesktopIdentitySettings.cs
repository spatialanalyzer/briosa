using System.Diagnostics;

namespace Briosa.Desktop;

/// <summary>Optional operator evidence for the activated SDK and connected SpatialAnalyzer versions when runtime evidence is unavailable.</summary>
public sealed record DesktopIdentitySettings(string SdkVersion = "", string SdkReference = "",
    string ApplicationVersion = "", string ApplicationReference = "")
{
    private const string Prefix = "Briosa__SpatialAnalyzer__Identity__";

    public void Validate()
    {
        ValidateClaim(SdkVersion, SdkReference);
        ValidateClaim(ApplicationVersion, ApplicationReference);
    }

    private static void ValidateClaim(string version, string reference)
    {
        if (string.IsNullOrEmpty(version) && string.IsNullOrEmpty(reference)) return;
        if (version is not { Length: > 0 and <= 96 } || !IsFourPartVersion(version) ||
            string.IsNullOrWhiteSpace(reference) || reference.Length > 256 || reference.Any(char.IsControl))
            throw new ArgumentException("Each identity claim needs a four-part numeric version and a non-sensitive evidence reference. Leave both fields empty when no evidence is available.");
    }

    private static bool IsFourPartVersion(string version)
    {
        var parts = version.Split('.');
        return parts.Length == 4 && parts.All(part => part.Length > 0 && part.All(char.IsAsciiDigit));
    }

    public void ApplyTo(ProcessStartInfo start)
    {
        ArgumentNullException.ThrowIfNull(start);
        Validate();
        ApplyClaim(start, "ActivatedSdk", SdkVersion, SdkReference);
        ApplyClaim(start, "ConnectedSpatialAnalyzer", ApplicationVersion, ApplicationReference);
    }

    private static void ApplyClaim(ProcessStartInfo start, string claim, string version, string reference)
    {
        // Empty pairs preserve fallback evidence already configured for the child server.
        if (string.IsNullOrEmpty(version)) return;
        start.Environment[Prefix + claim + "__OperatorAttestation__Version"] = version;
        start.Environment[Prefix + claim + "__OperatorAttestation__Reference"] = reference;
    }
}
