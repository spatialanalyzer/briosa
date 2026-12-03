namespace Briosa.Cli.Engine;

internal enum ApplicationLifecycleAction
{
    Launch,
    Close
}

internal static class ApplicationLifecycleActions
{
    public const string Launch = "lifecycle launch-spatial-analyzer";
    public const string Close = "lifecycle close-owned-spatial-analyzer";
    public const string StartMinimizedOption = "--start-minimized";
    public const string GenerationOption = "--expected-application-generation";

    public static ApplicationLifecycleAction? Parse(string? command) => command switch
    {
        Launch => ApplicationLifecycleAction.Launch,
        Close => ApplicationLifecycleAction.Close,
        _ => null
    };

    public static string Command(ApplicationLifecycleAction action) => action switch
    {
        ApplicationLifecycleAction.Launch => Launch,
        ApplicationLifecycleAction.Close => Close,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    public static string Rpc(ApplicationLifecycleAction action) => action switch
    {
        ApplicationLifecycleAction.Launch => "LaunchSpatialAnalyzer",
        ApplicationLifecycleAction.Close => "CloseOwnedSpatialAnalyzer",
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}

internal sealed record ApplicationLifecycleRequest(
    ApplicationLifecycleAction Action,
    int ExpectedGeneration,
    IReadOnlyList<string> Allowed,
    bool StartMinimized = false,
    TimeSpan? Deadline = null,
    Func<int, CancellationToken, ValueTask<bool>>? GenerationShown = null,
    Action? Sending = null);
