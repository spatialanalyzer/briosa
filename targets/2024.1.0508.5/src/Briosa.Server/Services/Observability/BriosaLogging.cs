using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Briosa.Server.Services;

internal static class BriosaLogging
{
    /// <summary>
    /// Keeps the default server log sink usable by an ordinary Windows user.
    /// The Windows Event Log provider can require privileges that a client-
    /// launched Briosa process does not have, and provider failures must never
    /// replace a typed gRPC operation outcome.
    /// </summary>
    public static ILoggingBuilder AddBriosaLogging(
        this ILoggingBuilder logging, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(logging);
        configuration ??= new ConfigurationBuilder().Build();
        var options = BriosaLoggingOptions.Bind(configuration);
        logging.ClearProviders();
        var settings = configuration.GetSection("Logging");
        // The host binds these settings before our filter rules replace the
        // defaults. Reject malformed values before that binder can echo them.
        _ = settings.GetValue<bool?>("CaptureScopes");
        var levels = new Dictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in settings.GetChildren())
        {
            // The host reads nested category paths for both global and provider filters.
            var global = section.Key.Equals("LogLevel", StringComparison.OrdinalIgnoreCase);
            var filters = global ? section : section.GetSection("LogLevel");
            // Restore GetChildren's key order. The last matching rule wins equal-length ties.
            foreach (var (category, value) in filters.AsEnumerable(makePathsRelative: true)
                         .OrderBy(pair => pair.Key, ConfigurationKeyComparer.Instance))
            {
                // The host ignores empty provider levels. Global levels still require a name.
                if (value is null || (!global && value.Length == 0)) continue;
                if (category.Count(character => character == '*') > 1)
                    throw new InvalidOperationException("A logging category can contain at most one wildcard.");
                var level = BriosaLoggingOptions.ParseLevel(value);
                if (global) levels.Add(category, level);
            }
        }
        // Capture startup filtering; logging policy is not reloaded.
        logging.Services.PostConfigure<LoggerFilterOptions>(filters =>
        {
            filters.Rules.Clear();
            filters.MinLevel = levels.GetValueOrDefault("Default", LogLevel.Information);
            filters.Rules.Add(new LoggerFilterRule(null, "Microsoft", LogLevel.Warning, null));
            foreach (var (category, level) in levels)
            {
                if (!category.Equals("Default", StringComparison.OrdinalIgnoreCase))
                    filters.Rules.Add(new LoggerFilterRule(null, category, level, null));
            }
        });
        logging.Services.AddSingleton(options);
        logging.Services.TryAddSingleton<BriosaLogHealth>();
        logging.Services.AddSingleton<ILoggerProvider, BriosaLogProvider>();
        return logging;
    }
}
