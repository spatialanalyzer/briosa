namespace Briosa.Worker.Control;

/// <summary>
/// The canonical form of a SpatialAnalyzer release version on the private channel:
/// exactly four dot-separated groups of 1 to <see cref="MaximumGroupDigits"/> ASCII
/// digits, with any vendor zero padding kept (for example <c>2026.1.0529.7</c>).
/// A runtime-verified connected SpatialAnalyzer version and the version the host
/// expects both use this form, so the only text derived from SpatialAnalyzer output
/// that crosses the pipe is digits and dots.
/// </summary>
public static class WorkerSpatialAnalyzerVersion
{
    /// <summary>The number of dot-separated groups in a canonical version.</summary>
    public const int GroupCount = 4;

    /// <summary>The most ASCII digits one group may hold.</summary>
    public const int MaximumGroupDigits = 8;

    /// <summary>The longest canonical version: four full groups and three dots.</summary>
    public const int MaximumLength = GroupCount * MaximumGroupDigits + GroupCount - 1;

    /// <summary>Whether <paramref name="version"/> is a canonical four-part version.</summary>
    public static bool IsCanonical(string? version) =>
        version is not null && IsCanonical(version.AsSpan());

    /// <summary>Whether <paramref name="version"/> is a canonical four-part version.</summary>
    public static bool IsCanonical(ReadOnlySpan<char> version)
    {
        if (version.Length is 0 or > MaximumLength)
        {
            return false;
        }

        var groups = 1;
        var digits = 0;
        foreach (var character in version)
        {
            if (character == '.')
            {
                // An empty group, or a fifth group, is never canonical.
                if (digits == 0 || ++groups > GroupCount)
                {
                    return false;
                }

                digits = 0;
            }
            else if (char.IsAsciiDigit(character))
            {
                if (++digits > MaximumGroupDigits)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        return groups == GroupCount && digits > 0;
    }
}
