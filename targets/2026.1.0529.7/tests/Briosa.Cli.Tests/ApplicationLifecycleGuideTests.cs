namespace Briosa.Cli.Tests;

public sealed class ApplicationLifecycleGuideTests
{
    [Theory]
    [InlineData("briosa-cli.md")]
    [InlineData("briosa-mcp.md")]
    [InlineData("workflow-isolation.md")]
    [InlineData("threat-model.md")]
    public async Task ApplicationGenerationChecksDoNotPromiseFreshObservations(string name)
    {
        var text = await ReadGuideAsync(name);
        Assert.DoesNotContain("guards a request against stale state", text, StringComparison.Ordinal);
        Assert.Contains("Observations can become stale within", text, StringComparison.Ordinal);
        Assert.Contains("no expected state revision", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("briosa-cli.md", "This CLI works with Briosa Server 0.10.0 or later")]
    [InlineData("briosa-mcp.md", "version or target is unsupported")]
    public async Task GuidesExplainSupportedServerVersions(string name, string wording)
    {
        var text = await ReadGuideAsync(name);
        Assert.DoesNotContain("compatibility major", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(wording, text, StringComparison.Ordinal);
    }

    private static async Task<string> ReadGuideAsync(string name)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Guides", name));
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
