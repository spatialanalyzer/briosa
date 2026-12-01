using Briosa.Worker.Control;

namespace Briosa.Worker.Sdk;

/// <summary>
/// Reads the connected SpatialAnalyzer release from the text that
/// <c>Make a System String</c> returns for <c>SA Version</c> on SpatialAnalyzer
/// 2024.1.0508.5, for example <c>SA 2024.1.0508.5 ( x64 )</c>. The format is known
/// from licensed observations, not from a vendor statement, so the parser is strict:
/// the whole text must be <c>SA </c>, a canonical four-part version
/// (<see cref="WorkerSpatialAnalyzerVersion"/>) and <c> ( x64 )</c>, compared as
/// ordinal ASCII, at most <see cref="MaximumLength"/> characters. Anything else is
/// not recognized and yields no version. The canonical version keeps the vendor's
/// zero padding (<c>0529</c>). Callers discard the text itself: it is never logged
/// and never leaves the worker.
/// </summary>
/// <remarks>
/// <c>SpatialAnalyzerSdkProcessMonitor.NormalizeVersion</c> is deliberately not
/// reused: it reads file versions, accepts commas and trims each part.
/// </remarks>
internal static class SpatialAnalyzerVersionText
{
    internal const int MaximumLength = 128;
    private const string Prefix = "SA ";
    private const string Suffix = " ( x64 )";

    public static bool TryParse(string? text, out string? canonicalVersion)
    {
        canonicalVersion = null;
        if (text is null || text.Length > MaximumLength ||
            !text.StartsWith(Prefix, StringComparison.Ordinal) ||
            !text.EndsWith(Suffix, StringComparison.Ordinal) ||
            text.Length < Prefix.Length + Suffix.Length)
        {
            return false;
        }

        var version = text.AsSpan(Prefix.Length, text.Length - Prefix.Length - Suffix.Length);
        if (!WorkerSpatialAnalyzerVersion.IsCanonical(version))
        {
            return false;
        }

        canonicalVersion = version.ToString();
        return true;
    }
}
