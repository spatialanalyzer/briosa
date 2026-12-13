namespace Briosa.Desktop;

/// <summary>
/// A server's exit record. <paramref name="ExitCode"/> is present only when the server refused
/// to start with a documented exit code; records from earlier servers carry only Clean.
/// </summary>
public sealed record DesktopExit(string Instance, bool Clean, int? ExitCode = null);

/// <summary>The documented exit codes of a refused <c>Briosa.Server.exe</c> start.</summary>
public static class ServerExitCode
{
    /// <summary>The effective configuration is invalid.</summary>
    public const int InvalidConfiguration = 2;

    /// <summary>The configured public endpoint could not be bound, for example because its port is in use.</summary>
    public const int EndpointBindFailed = 3;
}
