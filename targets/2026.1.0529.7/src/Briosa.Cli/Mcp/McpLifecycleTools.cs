using System.Text.Json;
using Briosa.Cli.Engine;
using Google.Protobuf;

namespace Briosa.Cli.Mcp;

internal static class McpLifecycleTools
{
    public const string GenerationArgument = "expected_sdk_generation";
    public const string ApplicationGenerationArgument = "expected_application_generation";
    public const string StartMinimizedArgument = "start_minimized";
    public const string GenerationSchema = """
        {"type":"object","properties":{"expected_sdk_generation":{"type":"integer","minimum":1,"maximum":2147483647,"description":"The SDK generation shown by an earlier lifecycle result in this attachment."}},"required":["expected_sdk_generation"],"additionalProperties":false}
        """;
    public const string ApplicationGenerationSchema = """
        {"type":"object","properties":{"expected_application_generation":{"type":"integer","minimum":1,"maximum":2147483647,"description":"The application generation shown by an earlier lifecycle result in this attachment."}},"required":["expected_application_generation"],"additionalProperties":false}
        """;
    public const string LaunchSchema = """
        {"type":"object","properties":{"start_minimized":{"type":"boolean","description":"Ask the server to start SpatialAnalyzer minimized."}},"additionalProperties":false}
        """;

    public static IReadOnlyList<McpTool> Changes { get; } =
        [McpTool.StartSdk, McpTool.ConnectSdk, McpTool.ReconnectSdk, McpTool.RecoverSdk, McpTool.StopSdk];
    public static IReadOnlyList<McpTool> ApplicationChanges { get; } = [McpTool.LaunchApplication, McpTool.CloseApplication];

    public static bool IsHiddenChange(string? name, IReadOnlyList<string> allowed) =>
        Changes.Concat(ApplicationChanges).Any(tool => string.Equals(Name(tool), name, StringComparison.Ordinal) &&
            !allowed.Contains(Grant(tool)!));

    public static string? Grant(McpTool tool) => ApplicationAction(tool) is not null ? BridgeGrants.ApplicationLifecycle :
        Action(tool) is not null ? BridgeGrants.SdkLifecycle : null;

    public static SdkLifecycleAction? Action(McpTool tool) => tool switch
    {
        McpTool.StartSdk => SdkLifecycleAction.Start,
        McpTool.ConnectSdk => SdkLifecycleAction.Connect,
        McpTool.ReconnectSdk => SdkLifecycleAction.Reconnect,
        McpTool.RecoverSdk => SdkLifecycleAction.Recover,
        McpTool.StopSdk => SdkLifecycleAction.Stop,
        _ => null
    };

    public static ApplicationLifecycleAction? ApplicationAction(McpTool tool) => tool switch
    {
        McpTool.LaunchApplication => ApplicationLifecycleAction.Launch,
        McpTool.CloseApplication => ApplicationLifecycleAction.Close,
        _ => null
    };

    public static string? ChangingMethod(McpTool tool) => tool switch
    {
        _ when ApplicationAction(tool) is { } action => LifecycleTransport.ChangingMethod(action),
        _ when Action(tool) is { } action => LifecycleTransport.ChangingMethod(action),
        _ => null
    };

    public static string? Rpc(McpTool tool) => tool switch
    {
        _ when ApplicationAction(tool) is { } action => ApplicationLifecycleActions.Rpc(action),
        _ when Action(tool) is { } action => SdkLifecycleActions.Rpc(action),
        _ => null
    };

    public static bool IsLifecycle(McpTool tool) => tool == McpTool.LifecycleStatus || Grant(tool) is not null;

    public static string Name(McpTool tool) => tool switch
    {
        McpTool.StartSdk => "briosa_start_spatial_analyzer_sdk",
        McpTool.ConnectSdk => "briosa_connect_to_spatial_analyzer",
        McpTool.ReconnectSdk => "briosa_reconnect_to_spatial_analyzer",
        McpTool.RecoverSdk => "briosa_recover_spatial_analyzer_sdk",
        McpTool.StopSdk => "briosa_stop_spatial_analyzer_sdk",
        McpTool.LaunchApplication => "briosa_launch_spatial_analyzer",
        McpTool.CloseApplication => "briosa_close_owned_spatial_analyzer",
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

    public static (string Title, string Description) Describe(ApplicationLifecycleAction action)
    {
        const string scope = " Works with Server 0.10.2 or later for SA 2026.1.0529.7. This request is sent once.";
        var (title, description) = action switch
        {
            ApplicationLifecycleAction.Launch => ("Launch SpatialAnalyzer",
                "Opens a licensed desktop application on this computer under the Briosa server's account. The server's " +
                "configuration selects the executable. Its duplicate check refuses launch when it observes an eligible " +
                "SpatialAnalyzer, and it can miss processes it cannot observe. Launch gives no particular job and no claim " +
                "on the SDK ports. After the startup bound the process can keep starting, become ready, or exit. " +
                "Use a station set aside for unattended launch."),
            ApplicationLifecycleAction.Close => ("Close the server-owned SpatialAnalyzer",
                "Attempts to close normally the named SpatialAnalyzer generation this server launched, whoever asked for " +
                "the launch. The SDK must be stopped. This affects every program using the application, and the server " +
                "never forces it closed. After an unknown or continuing result, read briosa_lifecycle_status and do not " +
                "send Close again on the strength of a state read alone."),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        return (title, description + scope);
    }
}

internal readonly record struct ShownLifecycleGenerations(
    string AttachmentId, int? Sdk, int? Application, int? SdkApplication)
{
    public bool ShowsApplication(int generation) => Application == generation || SdkApplication == generation;

    // Only bridge-authored result members are read. Server text inside data cannot
    // create another member in the JSON-RPC message.
    public static ShownLifecycleGenerations? Read(JsonElement result)
    {
        if (!ObjectMember(result, "structuredContent", out var structured) ||
            !ObjectMember(structured, "mcp", out var mcp) ||
            !mcp.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String ||
            !McpTools.TryFind(tool.GetString(), out var found, [BridgeGrants.SdkLifecycle, BridgeGrants.ApplicationLifecycle]) ||
            !McpLifecycleTools.IsLifecycle(found) ||
            !ObjectMember(mcp, "session", out var session) ||
            !session.TryGetProperty("attachment_id", out var attachment) || attachment.ValueKind != JsonValueKind.String ||
            !ObjectMember(structured, "data", out var data))
        {
            return null;
        }

        var sdk = ReadState<SpatialAnalyzerSdkLifecycleState>(data, "sdk_state");
        var application = ReadState<SpatialAnalyzerLifecycleState>(data, "spatial_analyzer_state");
        var sdkUnderstood = sdk is not null && LifecycleStates.Understood(sdk);
        int? sdkGeneration = sdkUnderstood && sdk!.HasSdkGeneration ? sdk.SdkGeneration : null;
        int? associatedGeneration = sdkGeneration.HasValue && sdk!.HasApplicationGeneration &&
            sdk.ConnectionState == SpatialAnalyzerConnectionState.Connected ? sdk.ApplicationGeneration : null;
        int? applicationGeneration = application is { HasApplicationGeneration: true } &&
            LifecycleStates.ApplicationEvidenceUnderstood(application) ? application.ApplicationGeneration : null;
        return sdkGeneration is null && applicationGeneration is null && associatedGeneration is null ? null :
            new(attachment.GetString()!, sdkGeneration, applicationGeneration, associatedGeneration);
    }

    private static bool ObjectMember(JsonElement parent, string name, out JsonElement member)
    {
        member = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out member) &&
            member.ValueKind == JsonValueKind.Object;
    }

    private static T? ReadState<T>(JsonElement data, string name) where T : class, IMessage<T>, new()
    {
        if (!ObjectMember(data, name, out var state))
        {
            return null;
        }

        try
        {
            return JsonParser.Default.Parse<T>(state.GetRawText());
        }
        catch (Exception exception) when (exception is InvalidProtocolBufferException or InvalidJsonException)
        {
            return null;
        }
    }
}
