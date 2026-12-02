namespace Briosa.Cli.Engine;

internal static class BridgeGrants
{
    public const string Option = "--allow";
    public const string SdkLifecycle = "sdk-lifecycle";
    public const string ApplicationLifecycle = "application-lifecycle";

    public static bool AreValid(IReadOnlyList<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return values.All(value => (value is SdkLifecycle or ApplicationLifecycle) && seen.Add(value));
    }
}

internal enum SdkLifecycleAction
{
    Start,
    Connect,
    Reconnect,
    Recover,
    Stop
}

internal static class SdkLifecycleActions
{
    public const string Start = "lifecycle start-spatial-analyzer-sdk";
    public const string Connect = "lifecycle connect-to-spatial-analyzer";
    public const string Reconnect = "lifecycle reconnect-to-spatial-analyzer";
    public const string Recover = "lifecycle recover-spatial-analyzer-sdk";
    public const string Stop = "lifecycle stop-spatial-analyzer-sdk";
    public const string GenerationOption = "--expected-sdk-generation";
    public const string DeadlineOption = "--deadline-seconds";

    public static SdkLifecycleAction? Parse(string? command) => command switch
    {
        Start => SdkLifecycleAction.Start,
        Connect => SdkLifecycleAction.Connect,
        Reconnect => SdkLifecycleAction.Reconnect,
        Recover => SdkLifecycleAction.Recover,
        Stop => SdkLifecycleAction.Stop,
        _ => null
    };

    public static string Command(SdkLifecycleAction action) => action switch
    {
        SdkLifecycleAction.Start => Start,
        SdkLifecycleAction.Connect => Connect,
        SdkLifecycleAction.Reconnect => Reconnect,
        SdkLifecycleAction.Recover => Recover,
        SdkLifecycleAction.Stop => Stop,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    public static string Rpc(SdkLifecycleAction action) => action switch
    {
        SdkLifecycleAction.Start => "StartSpatialAnalyzerSdk",
        SdkLifecycleAction.Connect => "ConnectToSpatialAnalyzer",
        SdkLifecycleAction.Reconnect => "ReconnectToSpatialAnalyzer",
        SdkLifecycleAction.Recover => "RecoverSpatialAnalyzerSdk",
        SdkLifecycleAction.Stop => "StopSpatialAnalyzerSdk",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    public static bool IsAttach(SdkLifecycleAction action) =>
        action is SdkLifecycleAction.Connect or SdkLifecycleAction.Reconnect;

    public static bool CanClearFault(SdkLifecycleAction action) =>
        action is SdkLifecycleAction.Recover or SdkLifecycleAction.Stop;
}

internal sealed record LifecycleRequest(
    SdkLifecycleAction Action,
    int ExpectedGeneration,
    IReadOnlyList<string> Allowed,
    TimeSpan? Deadline = null,
    Func<int, CancellationToken, ValueTask<bool>>? GenerationShown = null,
    Action? Sending = null);
