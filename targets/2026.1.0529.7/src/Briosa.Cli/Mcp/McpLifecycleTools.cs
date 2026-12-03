using System.Text.Json;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Mcp;

internal static class McpLifecycleTools
{
    public const string GenerationArgument = "expected_sdk_generation";
    public const string GenerationSchema = """
        {"type":"object","properties":{"expected_sdk_generation":{"type":"integer","minimum":1,"maximum":2147483647,"description":"The SDK generation shown by an earlier lifecycle result in this attachment."}},"required":["expected_sdk_generation"],"additionalProperties":false}
        """;

    public static IReadOnlyList<McpTool> Changes { get; } =
        [McpTool.StartSdk, McpTool.ConnectSdk, McpTool.ReconnectSdk, McpTool.RecoverSdk, McpTool.StopSdk];

    public static bool IsHiddenChange(string? name, IReadOnlyList<string> allowed) =>
        !allowed.Contains(BridgeGrants.SdkLifecycle) &&
        Changes.Any(tool => string.Equals(Name(tool), name, StringComparison.Ordinal));

    public static SdkLifecycleAction? Action(McpTool tool) => tool switch
    {
        McpTool.StartSdk => SdkLifecycleAction.Start,
        McpTool.ConnectSdk => SdkLifecycleAction.Connect,
        McpTool.ReconnectSdk => SdkLifecycleAction.Reconnect,
        McpTool.RecoverSdk => SdkLifecycleAction.Recover,
        McpTool.StopSdk => SdkLifecycleAction.Stop,
        _ => null
    };

    public static bool IsLifecycle(McpTool tool) => tool == McpTool.LifecycleStatus || Action(tool) is not null;

    public static string Name(McpTool tool) => tool switch
    {
        McpTool.StartSdk => "briosa_start_spatial_analyzer_sdk",
        McpTool.ConnectSdk => "briosa_connect_to_spatial_analyzer",
        McpTool.ReconnectSdk => "briosa_reconnect_to_spatial_analyzer",
        McpTool.RecoverSdk => "briosa_recover_spatial_analyzer_sdk",
        McpTool.StopSdk => "briosa_stop_spatial_analyzer_sdk",
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    public static (string Title, string Description) Describe(SdkLifecycleAction action)
    {
        const string attachment = " After a new attachment, inspect the working frame, active collection, and units again.";
        const string scope = " Works with Server 0.10.2 or later for SA 2026.1.0529.7. " +
            "This request is sent once. Read briosa_lifecycle_status before any further change if mcp.do_not_retry is true.";
        var (title, description) = action switch
        {
            SdkLifecycleAction.Start => ("Start the SpatialAnalyzer SDK",
                "Starts the SDK worker on the running Briosa server. Every program using this server shares that worker."),
            SdkLifecycleAction.Connect => ("Connect Briosa to SpatialAnalyzer",
                "Attaches the named SDK generation to SpatialAnalyzer for every program using this server. The server runs its " +
                "readiness probe and applies its configured interaction mode in SpatialAnalyzer when a mode is configured." + attachment),
            SdkLifecycleAction.Reconnect => ("Reconnect Briosa to SpatialAnalyzer",
                "Attempts attachment again on the named live SDK generation after a failed Connect, for every program using " +
                "this server. The server runs its readiness probe and applies its configured interaction mode when configured." + attachment),
            SdkLifecycleAction.Recover => ("Recover the SpatialAnalyzer SDK",
                "Replaces the named faulted worker for every program using this server. Recovery does not replay earlier commands." +
                attachment),
            SdkLifecycleAction.Stop => ("Stop the SpatialAnalyzer SDK",
                "Stops the named SDK generation and ends MP readiness for every program using this server. An in-flight MP call " +
                "finishes under its own budget before Stop takes effect."),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return (title, description + scope);
    }
}

internal readonly record struct ShownLifecycleGenerations(string AttachmentId, int? Sdk, int? Application)
{
    // Only bridge-authored result members are read. Server text inside data cannot
    // create another member in the JSON-RPC message.
    public static ShownLifecycleGenerations? Read(JsonElement result)
    {
        if (!ObjectMember(result, "structuredContent", out var structured) ||
            !ObjectMember(structured, "mcp", out var mcp) ||
            !mcp.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
            !McpTools.TryFind(tool.GetString(), out var found, [BridgeGrants.SdkLifecycle]) ||
            !McpLifecycleTools.IsLifecycle(found) ||
            !ObjectMember(mcp, "session", out var session) ||
            !session.TryGetProperty("attachment_id", out var attachment) || attachment.ValueKind != JsonValueKind.String ||
            !ObjectMember(structured, "data", out var data))
        {
            return null;
        }

        var sdk = Generation(data, "sdk_state", "sdk_generation");
        var application = Generation(data, "spatial_analyzer_state", "application_generation");
        return sdk is null && application is null ? null : new(attachment.GetString()!, sdk, application);
    }

    private static bool ObjectMember(JsonElement parent, string name, out JsonElement member)
    {
        member = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out member) &&
            member.ValueKind == JsonValueKind.Object;
    }

    private static int? Generation(JsonElement data, string stateName, string generationName) =>
        ObjectMember(data, stateName, out var state) && state.TryGetProperty(generationName, out var generation) &&
        generation.ValueKind == JsonValueKind.Number && generation.TryGetInt32(out var value) && value > 0
            ? value
            : null;
}
