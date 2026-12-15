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
    [InlineData("briosa-cli.md", "The 0.14.0 and later row applies to releases that still pass this CLI's version and target checks.")]
    [InlineData("briosa-mcp.md", "version or target is unsupported")]
    public async Task GuidesExplainSupportedServerVersions(string name, string wording)
    {
        var text = await ReadGuideAsync(name);
        Assert.DoesNotContain("compatibility major", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(wording, text, StringComparison.Ordinal);
        Assert.Contains("Server 0.14.0 or later", text, StringComparison.Ordinal);
    }

    // The CLI and the MCP server once read Server 0.10.0 and 0.10.1 in part and changed
    // lifecycle from Server 0.10.2. Neither guide states those floors any longer.
    [Theory]
    [InlineData("briosa-cli.md")]
    [InlineData("briosa-mcp.md")]
    public async Task GuidesStateNoEarlierServerFloor(string name)
    {
        var text = await ReadGuideAsync(name);
        Assert.DoesNotContain("Server 0.10.0 or later", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Server 0.10.2 or later", text, StringComparison.Ordinal);
        Assert.DoesNotContain("from Server 0.10.0", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CliVersionTableIncludesLifecycleFloors()
    {
        var text = await ReadGuideAsync("briosa-cli.md");
        Assert.Contains("| `lifecycle status` | Lifecycle changes |", text, StringComparison.Ordinal);
        Assert.Contains("| 0.14.0 and later | Full detail, including `mp_step` | Yes | Yes | Yes |", text, StringComparison.Ordinal);
        Assert.Contains("| 0.13.1 and earlier | Refused | Refused | Refused | Refused |", text, StringComparison.Ordinal);
        Assert.Contains("exits with code 5 after that discovery read and sends no further request", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task McpGuideExplainsQueryCanFinishBeforeListing()
    {
        var text = await ReadGuideAsync("briosa-mcp.md");
        Assert.Contains("a tool call against Server 0.13.1 or earlier finishes there", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Each tool call still asks `GetServerInfo` and `ListCapabilities`", text, StringComparison.Ordinal);
    }

    private static async Task<string> ReadGuideAsync(string name)
    {
        var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Guides", name));
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
