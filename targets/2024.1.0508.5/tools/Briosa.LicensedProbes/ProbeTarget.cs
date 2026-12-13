namespace Briosa.LicensedProbes;

/// <summary>Exact-target identity of this harness build.</summary>
internal static class ProbeTarget
{
    public const string SpatialAnalyzerTarget = "2024.1.0508.5";

    // A licensed run refuses to start without this exact-target confirmation.
    public const string ConfirmFlag = "--confirm-licensed-sa2024";

    // Any other target's confirmation is a refusal, never a substitute.
    public const string ConfirmFlagPrefix = "--confirm-licensed-sa";

    public const string Issue = "spatialanalyzer/briosa#277";

    // Licensed session 4: result sizes and the corrected bindings.
    public const string Session4Issue = "spatialanalyzer/briosa#402";

    // Licensed session 5: probes 38 to 50.
    public const string Session5Issue = "spatialanalyzer/briosa#546";

    // Licensed session 6: probes 51 to 55.
    public const string Session6Issue = "spatialanalyzer/briosa#573";

    // Session 5 (#546) probe numbers this target refuses, with the reason --probe prints.
    // Probes 45 and 48 ask about operations only the 2026 target ships.
    public static IReadOnlyDictionary<string, string> UnavailableProbes { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["45"] = "probe 45 exists on the 2026 target only: this target has no auto-vectors group prefix operation",
            ["48"] = "probe 48 exists on the 2026 target only: this target does not ship Extract Geometry from Point Clouds"
        };
}
