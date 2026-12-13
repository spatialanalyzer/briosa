using System.Net.Sockets;
using Briosa.Desktop;
using Microsoft.AspNetCore.Connections;

namespace Briosa.Server.Services;

/// <summary>The documented reasons a server start is refused.</summary>
internal enum ServerStartupFailureKind
{
    /// <summary>Exit code 2: the effective configuration is invalid.</summary>
    InvalidConfiguration,

    /// <summary>Exit code 3: the configured public endpoint could not be bound.</summary>
    EndpointBindFailed
}

/// <summary>
/// A refused start ends with one value-free line on standard error, never a stack trace;
/// a documented exit code, which the desktop exit record also carries; and one value-free
/// StartupFailed record whenever validated logging settings make a logger usable.
/// </summary>
internal static partial class ServerStartupFailure
{
    internal const string LogCategory = "Briosa.Server.Startup";

    internal const string InvalidConfigurationLine = "Invalid Briosa server configuration.";

    internal const string ObservabilityConfigurationLine = "Invalid Briosa observability configuration.";

    internal const string EndpointBindFailedLine =
        "Briosa could not listen on its configured endpoint. Another program, such as another Briosa server, " +
        "may be using the port. Stop that program or set 'Briosa:Endpoint:Port' to a free port.";

    /// <summary>
    /// Briosa's own validators name the setting and its rule, never the configured value.
    /// Any other message, such as a framework conversion error, can quote the value, so it
    /// is replaced by the generic line.
    /// </summary>
    public static string ConfigurationLine(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is InvalidOperationException &&
            exception.TargetSite?.Module.Assembly == typeof(ServerStartupFailure).Assembly &&
            exception.Message is { Length: > 0 and <= 1024 } message &&
            message.AsSpan().IndexOfAny('\r', '\n') < 0
                ? message
                : InvalidConfigurationLine;
    }

    /// <summary>
    /// Kestrel reports an occupied address as an <see cref="IOException"/> over
    /// <see cref="AddressInUseException"/>, and any other refused bind as the socket error.
    /// </summary>
    public static bool IsEndpointBindFailure(Exception exception) => exception switch
    {
        AggregateException { InnerExceptions: [var single] } => IsEndpointBindFailure(single),
        AddressInUseException or SocketException => true,
        IOException { InnerException: AddressInUseException } => true,
        _ => false
    };

    /// <summary>Reports a refusal found before the host exists, with a logger of its own.</summary>
    public static int Refuse(ServerStartupFailureKind kind, string line, DesktopAnnouncement announcement,
        IConfiguration loggingConfiguration)
    {
        ArgumentNullException.ThrowIfNull(loggingConfiguration);
        using var services = new ServiceCollection()
            .AddLogging(logging => logging.AddBriosaLogging(loggingConfiguration))
            .BuildServiceProvider();
        return Refuse(kind, line, announcement, services.GetRequiredService<ILoggerProvider>());
    }

    /// <summary>
    /// Writes the line, records the refusal when a logger is available, and marks the desktop
    /// exit record. Returns the documented exit code.
    /// </summary>
    public static int Refuse(ServerStartupFailureKind kind, string line, DesktopAnnouncement? announcement,
        ILoggerProvider? logging)
    {
        Console.Error.WriteLine(line);
        // Send only this required, value-free event straight to the configured provider.
        // Category filters still apply to ordinary logs, and disabled sinks stay disabled.
        if (logging is not null)
            BestEffortDiagnostics.Record(() => LogStartupFailed(logging.CreateLogger(LogCategory), kind));
        var exitCode = kind == ServerStartupFailureKind.EndpointBindFailed
            ? ServerExitCode.EndpointBindFailed
            : ServerExitCode.InvalidConfiguration;
        announcement?.Refused(exitCode);
        return exitCode;
    }

    [LoggerMessage(EventId = 1002, Level = LogLevel.Error,
        Message = "Briosa server startup was refused: {StartupFailure}.")]
    private static partial void LogStartupFailed(ILogger logger, ServerStartupFailureKind startupFailure);
}
