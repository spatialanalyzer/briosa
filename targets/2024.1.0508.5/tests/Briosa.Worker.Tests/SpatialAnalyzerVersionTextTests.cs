using Briosa.Worker.Control;
using Briosa.Worker.Sdk;

namespace Briosa.Worker.Tests;

public sealed class SpatialAnalyzerVersionTextTests
{
    [Theory]
    // Observed on licensed SA 2024.1.0508.5 (Gate G1, #477).
    [InlineData("SA 2024.1.0508.5 ( x64 )", "2024.1.0508.5")]
    // Observed on licensed SA 2026.1.0529.7 (#476): a valid, different version.
    [InlineData("SA 2026.1.0529.7 ( x64 )", "2026.1.0529.7")]
    // Vendor zero padding is kept, never normalized.
    [InlineData("SA 0002026.01.0529.07 ( x64 )", "0002026.01.0529.07")]
    [InlineData("SA 0.0.0.0 ( x64 )", "0.0.0.0")]
    [InlineData("SA 12345678.12345678.12345678.12345678 ( x64 )", "12345678.12345678.12345678.12345678")]
    public void RecognizesTheObservedFormat(string text, string expected)
    {
        Assert.True(SpatialAnalyzerVersionText.TryParse(text, out var version));
        Assert.Equal(expected, version);
        Assert.True(WorkerSpatialAnalyzerVersion.IsCanonical(version));
    }

    public static TheoryData<string?> UnrecognizedTexts => new()
    {
        null,
        "",
        "SA",
        "SA  ( x64 )",
        // Commas, as a file version might carry them.
        "SA 2026,1,0529,7 ( x64 )",
        "SA 2026.1.0529,7 ( x64 )",
        // Missing or altered prefix.
        "2024.1.0508.5 ( x64 )",
        "sa 2024.1.0508.5 ( x64 )",
        "SA2024.1.0508.5 ( x64 )",
        "SpatialAnalyzer 2024.1.0508.5 ( x64 )",
        // Missing or altered suffix.
        "SA 2024.1.0508.5",
        "SA 2024.1.0508.5 ( x86 )",
        "SA 2024.1.0508.5 (x64)",
        "SA 2024.1.0508.5 ( X64 )",
        "SA 2024.1.0508.5 ( x64)",
        "SA 2024.1.0508.5 (  x64 )",
        // Short, long or malformed versions.
        "SA 2026.1.0529 ( x64 )",
        "SA 2026.1 ( x64 )",
        "SA 2026 ( x64 )",
        "SA 2024.1.0508.5.1 ( x64 )",
        "SA 2026..0529.7 ( x64 )",
        "SA .1.0529.7 ( x64 )",
        "SA 2024.1.0508.5. ( x64 )",
        "SA 2026.1.0529. ( x64 )",
        "SA 123456789.1.0529.7 ( x64 )",
        "SA +2024.1.0508.5 ( x64 )",
        "SA -2024.1.0508.5 ( x64 )",
        "SA 2024.1.0508.5a ( x64 )",
        "SA v2024.1.0508.5 ( x64 )",
        // Whitespace anywhere it does not belong.
        " SA 2024.1.0508.5 ( x64 )",
        "SA 2024.1.0508.5 ( x64 ) ",
        "SA  2024.1.0508.5 ( x64 )",
        "SA 2024.1.0508.5  ( x64 )",
        "SA 2026 .1.0529.7 ( x64 )",
        "SA\t2024.1.0508.5 ( x64 )",
        "SA 2024.1.0508.5 ( x64 )",
        // Control characters.
        "SA 2024.1.0508.5 ( x64 )\n",
        "SA 2024.1.0508.5 ( x64 )\r\n",
        "SA 2024.1.0508.5\n ( x64 )",
        // Unicode digits that are not ASCII.
        "SA ２０２６.1.0529.7 ( x64 )",
        "SA ٢٠٢٦.1.0529.7 ( x64 )",
        "SA 2026.१.0529.7 ( x64 )",
        // Trailing or leading text.
        "SA 2024.1.0508.5 ( x64 ) extra",
        "Version: SA 2024.1.0508.5 ( x64 )",
        "SA 2024.1.0508.5 ( x64 )SA 2024.1.0508.5 ( x64 )",
        // More than 128 characters.
        "SA 2024.1.0508.5 ( x64 )" + new string('x', 105),
        new string('9', 129)
    };

    [Theory]
    [MemberData(nameof(UnrecognizedTexts))]
    public void RejectsEverythingElse(string? text)
    {
        Assert.False(SpatialAnalyzerVersionText.TryParse(text, out var version));
        Assert.Null(version);
    }

    // Kept out of theory data so no test name or result file carries a NUL.
    [Fact]
    public void RejectsNulAndOtherC0Controls()
    {
        for (var control = '\0'; control < ' '; control++)
        {
            Assert.False(SpatialAnalyzerVersionText.TryParse($"SA 2024.1.0508.5 ( x64 ){control}", out _));
            Assert.False(SpatialAnalyzerVersionText.TryParse($"SA 2026.1.{control}0529.7 ( x64 )", out _));
            Assert.False(SpatialAnalyzerVersionText.TryParse($"SA{control}2024.1.0508.5 ( x64 )", out _));
        }

        Assert.False(SpatialAnalyzerVersionText.TryParse("SA 2024.1.0508.5 ( x64 )\u007F", out _));
    }

    [Fact]
    public void BoundsTheWholeTextAt128Characters()
    {
        Assert.Equal(128, SpatialAnalyzerVersionText.MaximumLength);
        Assert.True(("SA 2024.1.0508.5 ( x64 )" + new string('x', 105)).Length > 128);
        // The longest canonical version fits well within the bound.
        Assert.Equal(35, WorkerSpatialAnalyzerVersion.MaximumLength);
    }

    [Theory]
    [InlineData("2024.1.0508.5", true)]
    [InlineData("2026.1.0529.7", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("12345678.12345678.12345678.12345678", true)]
    [InlineData("2026.1.0529", false)]
    [InlineData("2024.1.0508.5.0", false)]
    [InlineData("2026,1,0529,7", false)]
    [InlineData("2024.1.0508.5 ", false)]
    [InlineData(" 2024.1.0508.5", false)]
    [InlineData("2026..0529.7", false)]
    [InlineData("2026.1.0529.", false)]
    [InlineData("123456789.1.0529.7", false)]
    [InlineData("SA 2024.1.0508.5 ( x64 )", false)]
    [InlineData("２０２６.1.0529.7", false)]
    [InlineData("2025.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void CanonicalVersionIsFourGroupsOfAsciiDigits(string? version, bool canonical) =>
        Assert.Equal(canonical, WorkerSpatialAnalyzerVersion.IsCanonical(version));
}
