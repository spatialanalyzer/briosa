using System.Text.Json.Nodes;

namespace Briosa.Cli.Engine;

/// <summary>
/// What <c>GetServerInfo</c> says about the server, checked against this build's
/// exact target and compatibility. It reports the server's own claims and infers
/// no readiness from them.
/// </summary>
internal sealed class ServerAssessment
{
    /// <summary>
    /// The guidance of a command that refused the server it reached. It names the
    /// servers this build works with and is the same whichever check failed.
    /// </summary>
    public const string IncompatibleGuidance =
        "The server that answered is not one this CLI works with, so nothing more was sent. This CLI needs " +
        BridgeContract.ServerVersions + ". The Briosa.Cli.exe in a server package works with that package's server.";

    private ServerAssessment(GetServerInfoResponse info, IReadOnlyList<string> problems)
    {
        Info = info;
        Problems = problems;
    }

    public GetServerInfoResponse Info { get; }

    /// <summary>Value-free codes for each reason the server is not usable at all.</summary>
    public IReadOnlyList<string> Problems { get; }

    /// <summary>The exact target, protocol package and compatibility requirement all match.</summary>
    public bool Verified => Problems.Count == 0;

    /// <summary>
    /// An operation may be sent with the caller restriction header. Every server of the
    /// compatibility major this build requires enforces the header, so a verified
    /// server is one. No other server is sent an operation or a lifecycle request.
    /// </summary>
    public bool SupportsExecution => Verified;

    public static ServerAssessment Assess(GetServerInfoResponse info)
    {
        ArgumentNullException.ThrowIfNull(info);
        List<string> problems = [];
        if (!string.Equals(info.Version?.SpatialAnalyzerTarget, BridgeContract.SpatialAnalyzerTarget, StringComparison.Ordinal))
        {
            problems.Add("server-target-mismatch");
        }

        if (!string.Equals(info.Version?.ProtocolPackage, BridgeContract.ProtocolPackage, StringComparison.Ordinal))
        {
            problems.Add("server-protocol-package-mismatch");
        }

        if (info.Compatibility is null)
        {
            problems.Add("server-compatibility-missing");
        }
        else if (info.Compatibility.Major != BridgeContract.CompatibilityMajor)
        {
            problems.Add("server-compatibility-major-unsupported");
        }
        else if (info.Compatibility.Revision < BridgeContract.MinimumExecutionRevision)
        {
            problems.Add("server-compatibility-revision-unsupported");
        }

        return new ServerAssessment(info, problems);
    }

    /// <summary>The identity block of the envelope: the server's claims, and the verification result.</summary>
    public JsonObject ToJson()
    {
        var version = Info.Version;
        return new JsonObject
        {
            ["briosa_version"] = version is { HasBriosaVersion: true } ? version.BriosaVersion : null,
            ["source_revision"] = version is { HasSourceRevision: true } ? version.SourceRevision : null,
            ["protocol_package"] = version is { HasProtocolPackage: true } ? version.ProtocolPackage : null,
            ["spatial_analyzer_target"] = version is { HasSpatialAnalyzerTarget: true } ? version.SpatialAnalyzerTarget : null,
            ["interop_fingerprint"] = version is { HasInteropFingerprint: true } ? version.InteropFingerprint : null,
            ["compatibility"] = Info.Compatibility is null
                ? null
                : new JsonObject { ["major"] = Info.Compatibility.Major, ["revision"] = Info.Compatibility.Revision },
            ["expected_spatial_analyzer_target"] = BridgeContract.SpatialAnalyzerTarget,
            ["expected_compatibility_major"] = BridgeContract.CompatibilityMajor,
            ["verified"] = Verified,
            ["verification_problems"] = new JsonArray(Problems.Select(problem => (JsonNode)problem).ToArray()),
            ["execution_supported"] = SupportsExecution
        };
    }
}
