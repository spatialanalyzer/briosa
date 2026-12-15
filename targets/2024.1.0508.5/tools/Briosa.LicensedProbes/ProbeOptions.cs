using System.Globalization;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Parsed command line. Parsing is strict: unknown, repeated, or contradictory
/// options are refused before any plan is built or any client is created.
/// </summary>
internal sealed record ProbeOptions
{
    public const string RestoreModeOption = "--restore-sa-interaction-mode";
    public const string RestoreOnlyFlag = "--interaction-mode-restore-only";

    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "--dry-run", ProbeTarget.ConfirmFlag, RestoreOnlyFlag };

    private static readonly HashSet<string> Valued = new(StringComparer.Ordinal)
    {
        "--phase", "--fixtures", "--output-directory", "--address", "--worker-path",
        "--connected-sa-attested-version", "--connected-sa-attestation-reference",
        "--activated-sdk-attestation-reference", "--step-timeout-seconds", "--operator-timeout-seconds",
        "--harness-revision", RestoreModeOption
    };

    // The only options that may repeat: each occurrence names one more probe.
    private const string ExcludeProbe = "--exclude-probe";
    public const string SelectProbe = "--probe";

    public ProbePhase Phase { get; init; }

    public bool DryRun { get; init; }

    public string? FixturesPath { get; init; }

    public string? OutputDirectory { get; init; }

    public Uri? Address { get; init; }

    public string? WorkerPath { get; init; }

    public string? ConnectedSaAttestedVersion { get; init; }

    public string? ConnectedSaAttestationReference { get; init; }

    public bool MatchingConnectedSaAttestation => ConnectedSaAttestationReference is not null &&
        string.Equals(ConnectedSaAttestedVersion, ProbeTarget.SpatialAnalyzerTarget, StringComparison.Ordinal);

    public string? ActivatedSdkAttestationReference { get; init; }

    public string? HarnessRevision { get; init; }

    public TimeSpan StepTimeout { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan OperatorTimeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>
    /// Catalog probe numbers the operator excluded, ascending. Whether each one
    /// belongs to the selected phase is checked when the plan is built.
    /// </summary>
    public IReadOnlyList<int> ExcludedProbes { get; init; } = [];

    /// <summary>
    /// Catalog probe numbers the operator selected with --probe, ascending: only these run.
    /// Empty means the default plan, every probe that is not opt-in.
    /// </summary>
    public IReadOnlyList<int> SelectedProbes { get; init; } = [];

    /// <summary>
    /// The SA Interaction Mode probe 25 restores, from the operator: SA has no getter,
    /// so the harness cannot read the mode in effect before the session.
    /// </summary>
    public Api.SaInteractionMode? RestoreSaInteractionMode { get; init; }

    /// <summary>Run only the probe 25 restore step (recovery after a stopped session).</summary>
    public bool InteractionModeRestoreOnly { get; init; }

    public InteractionModeSettings InteractionMode => RestoreSaInteractionMode is { } mode
        ? new InteractionModeSettings(mode, Supplied: true)
        : InteractionModeSettings.Placeholder;

    public static ProbeOptions Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var excluded = new SortedSet<int>();
        var selected = new SortedSet<int>();
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.StartsWith(ProbeTarget.ConfirmFlagPrefix, StringComparison.Ordinal) &&
                !string.Equals(argument, ProbeTarget.ConfirmFlag, StringComparison.Ordinal))
            {
                throw new ProbeUsageException("This harness serves only its exact target; another target's confirmation is refused.");
            }

            if (Flags.Contains(argument))
            {
                if (!flags.Add(argument))
                    throw new ProbeUsageException($"Option '{argument}' is repeated.");
                continue;
            }

            if (string.Equals(argument, ExcludeProbe, StringComparison.Ordinal))
            {
                if (index + 1 >= arguments.Count)
                    throw new ProbeUsageException($"Option '{argument}' needs a value.");
                var probe = ProbeNumber(ExcludeProbe, arguments[++index]);
                if (ProbeCatalog.OptInProbeNumbers.Contains(arguments[index], StringComparer.Ordinal))
                    throw new ProbeUsageException($"{ExcludeProbe} {arguments[index]} names an opt-in probe; it runs only when {SelectProbe} names it.");
                if (!excluded.Add(probe))
                    throw new ProbeUsageException($"Probe #{arguments[index]} is excluded more than once.");
                continue;
            }

            if (string.Equals(argument, SelectProbe, StringComparison.Ordinal))
            {
                if (index + 1 >= arguments.Count)
                    throw new ProbeUsageException($"Option '{argument}' needs a value.");
                if (!selected.Add(ProbeNumber(SelectProbe, arguments[++index])))
                    throw new ProbeUsageException($"Probe #{arguments[index]} is selected more than once.");
                continue;
            }

            if (!Valued.Contains(argument))
                throw new ProbeUsageException("An unknown option was supplied.");
            if (index + 1 >= arguments.Count)
                throw new ProbeUsageException($"Option '{argument}' needs a value.");
            if (!values.TryAdd(argument, arguments[++index]))
                throw new ProbeUsageException($"Option '{argument}' is repeated.");
        }

        var dryRun = flags.Contains("--dry-run");
        var confirmed = flags.Contains(ProbeTarget.ConfirmFlag);
        var phase = Value(values, "--phase") switch
        {
            "public-api" => ProbePhase.PublicApi,
            "worker" => ProbePhase.Worker,
            null => throw new ProbeUsageException("--phase public-api|worker is required."),
            _ => throw new ProbeUsageException("--phase must be public-api or worker.")
        };

        var options = new ProbeOptions
        {
            Phase = phase,
            DryRun = dryRun,
            FixturesPath = Value(values, "--fixtures"),
            OutputDirectory = Value(values, "--output-directory"),
            ConnectedSaAttestedVersion = Value(values, "--connected-sa-attested-version"),
            ConnectedSaAttestationReference = Value(values, "--connected-sa-attestation-reference"),
            ActivatedSdkAttestationReference = Value(values, "--activated-sdk-attestation-reference"),
            HarnessRevision = Value(values, "--harness-revision"),
            WorkerPath = Value(values, "--worker-path"),
            StepTimeout = Seconds(values, "--step-timeout-seconds", 120, 5, 600),
            OperatorTimeout = Seconds(values, "--operator-timeout-seconds", 300, 30, 1800),
            ExcludedProbes = [.. excluded],
            SelectedProbes = [.. selected],
            RestoreSaInteractionMode = Value(values, RestoreModeOption) switch
            {
                null => null,
                "manual" => Api.SaInteractionMode.Manual,
                "automatic" => Api.SaInteractionMode.Automatic,
                _ => throw new ProbeUsageException($"{RestoreModeOption} must be manual or automatic; Silent is never restored.")
            },
            InteractionModeRestoreOnly = flags.Contains(RestoreOnlyFlag)
        };

        if (options.SelectedProbes.Count > 0 && options.ExcludedProbes.Count > 0)
            throw new ProbeUsageException($"{SelectProbe} and {ExcludeProbe} cannot be combined; name only the probes to run.");

        if (options.InteractionModeRestoreOnly)
        {
            if (options.ExcludedProbes.Count > 0 || options.SelectedProbes.Count > 0)
                throw new ProbeUsageException($"{RestoreOnlyFlag} runs one step; {ExcludeProbe} and {SelectProbe} do not apply.");
            if (options.RestoreSaInteractionMode is null)
                throw new ProbeUsageException($"{RestoreOnlyFlag} requires {RestoreModeOption}.");
        }

        if ((options.ConnectedSaAttestedVersion is null) != (options.ConnectedSaAttestationReference is null))
            throw new ProbeUsageException("Supply both --connected-sa-attested-version and --connected-sa-attestation-reference, or omit both.");
        if (options.ConnectedSaAttestedVersion is not null && !options.MatchingConnectedSaAttestation)
            throw new ProbeUsageException("The connected-SA attestation must name the exact target.");
        if (phase == ProbePhase.PublicApi && options.MatchingConnectedSaAttestation)
            throw new ProbeUsageException("Configure the connected-SA attestation on the server for the public-api phase.");

        foreach (var reference in new[] { options.ConnectedSaAttestationReference, options.ActivatedSdkAttestationReference })
        {
            if (reference is not null && !IsSafeReference(reference))
                throw new ProbeUsageException(
                    $"An attestation reference must be one of the predefined evidence aliases: {string.Join(", ", AttestationAliases)}.");
        }

        if (options.HarnessRevision is not null &&
            (options.HarnessRevision.Length != 40 || !options.HarnessRevision.All(char.IsAsciiHexDigitLower)))
            throw new ProbeUsageException("--harness-revision must be a 40-character lowercase commit SHA.");

        if (dryRun)
        {
            // A dry run never connects; connection options would only mislead.
            if (confirmed || values.ContainsKey("--address") || options.WorkerPath is not null)
                throw new ProbeUsageException("--dry-run never connects; remove the confirmation and connection options.");
            return options;
        }

        if (phase == ProbePhase.Worker && selected.Any(static number => number is 51 or 59))
            throw new ProbeUsageException("Worker probes 51 and 59 are dry-run only. Never replay the interrupted signed radial trial.");

        if (!confirmed)
            throw new ProbeUsageException($"A licensed session requires {ProbeTarget.ConfirmFlag} or --dry-run.");
        if (options.FixturesPath is null || options.OutputDirectory is null)
            throw new ProbeUsageException("A licensed session requires --fixtures and --output-directory.");

        if (phase == ProbePhase.PublicApi)
        {
            if (options.WorkerPath is not null)
                throw new ProbeUsageException("Worker options are not valid for the public-api phase.");
            var address = new Uri(Value(values, "--address") ?? "http://127.0.0.1:50051", UriKind.Absolute);
            if (!address.IsLoopback || address.Scheme != Uri.UriSchemeHttp)
                throw new ProbeUsageException("--address must be loopback HTTP.");
            return options with { Address = address };
        }

        if (values.ContainsKey("--address"))
            throw new ProbeUsageException("--address is not valid for the worker phase.");
        if (options.WorkerPath is null)
            throw new ProbeUsageException("The worker phase requires --worker-path.");

        return options;
    }

    // One catalog probe number in canonical form ("12", never "012", "+12", or "5-6").
    private static int ProbeNumber(string option, string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            !string.Equals(number.ToString(CultureInfo.InvariantCulture), text, StringComparison.Ordinal))
            throw new ProbeUsageException($"{option} takes one probe number from the approved list, for example 12.");
        if (!ProbeCatalog.ProbeNumbers.Contains(text, StringComparer.Ordinal))
            throw new ProbeUsageException($"{option} named a probe that is not in the approved list (1 to {ProbeCatalog.ProbeNumbers.Count}).");
        if (ProbeCatalog.RetiredProbeNumbers.Contains(text, StringComparer.Ordinal))
            throw new ProbeUsageException($"{option} named a retired probe; its operation was removed and the plan no longer sends it.");
        if (ProbeCatalog.NotPreparedProbes.TryGetValue(text, out var notPrepared))
            throw new ProbeUsageException($"{option} named probe {text}, which is not prepared: {notPrepared}.");
        if (ProbeTarget.UnavailableProbes.TryGetValue(text, out var unavailable))
            throw new ProbeUsageException($"{option} named probe {text}, which this target refuses: {unavailable}.");
        return number;
    }

    /// <summary>
    /// The evidence an operator attestation may cite (#402): which kind of evidence the operator
    /// read, never what it said, so no machine, account, license or path text can reach a record.
    /// </summary>
    public static IReadOnlyList<string> AttestationAliases { get; } =
        ["sa-title-bar", "sa-about-dialog", "sa-installed-programs", "sdk-file-version", "installer-record"];

    internal static bool IsSafeReference(string value) => AttestationAliases.Contains(value, StringComparer.Ordinal);

    private static string? Value(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? value : null;

    private static TimeSpan Seconds(Dictionary<string, string> values, string key, int fallback, int minimum, int maximum)
    {
        var text = Value(values, key);
        if (text is null)
            return TimeSpan.FromSeconds(fallback);
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < minimum || seconds > maximum)
            throw new ProbeUsageException($"{key} must be between {minimum} and {maximum}.");
        return TimeSpan.FromSeconds(seconds);
    }
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1032:Implement standard exception constructors",
    Justification = "Usage errors carry one reviewed message and never wrap other exceptions.")]
internal sealed class ProbeUsageException(string message) : Exception(message);
