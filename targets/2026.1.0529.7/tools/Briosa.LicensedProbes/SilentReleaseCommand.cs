using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Grpc.Net.Client;

namespace Briosa.LicensedProbes;

/// <summary>
/// An explicit, separate command for the Server 0.14.0 release sweep. Never part of a numbered plan.
/// The operator owns the server, the scratch job and the independent package and process checks.
/// </summary>
internal static class SilentReleaseCommand
{
    public const string Option = "--silent-regression";
    public const string RecordName = "silent-regression.json";
    internal const string Marker = "silent-regression.started";

    private const string Recovery =
        "Silent may persist. Check the record and the application before any recovery. Do not repeat the sweep.";
    private static string Usage =>
        $"Use {Option} --dry-run, or see docs/testing/silent-regression.md for the exact licensed command. " + Recovery;

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args is [Option, "--dry-run"])
        {
            await output.WriteLineAsync($"Server {SilentReleasePackage.Version} for SA {SilentReleasePackage.Target}. " +
                "Dry run only. No connection, job, mode change or verification.").ConfigureAwait(false);
            foreach (var step in SilentRegressionSweep.Steps)
                await output.WriteLineAsync(FormattableString.Invariant($"{step.Position} {step.OperationId}")).ConfigureAwait(false);
            await output.WriteLineAsync("Use the standard profile with only the Set Interaction Mode override. " +
                "The unmodified profile denies restoration.").ConfigureAwait(false);
            await output.WriteLineAsync("On full success and a matching session, restore the supplied interaction mode once.")
                .ConfigureAwait(false);
            return 0;
        }

        var options = Parse(args);
        if (options is null)
        {
            await TryDisplayAsync(error, Usage).ConfigureAwait(false);
            return 2;
        }

        return await RunReservedAsync(options, output, error, RunConnectedAsync, ProcessCensus.Instance,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // Exact spelling and order keep the live path distinct from every dry, worker and probe mode.
    internal static Launch? Parse(IReadOnlyList<string> args)
    {
        if (args is not [Option, ProbeTarget.ConfirmFlag, "--confirm-exclusive-use", "--confirm-blank-job",
            "--zip", var archive, "--sha256", var digest, "--output-directory", var directory,
            "--application-generation", var app, "--sdk-generation", var sdk,
            ProbeOptions.RestoreModeOption, var mode, ..] ||
            !(args.Count == 16 || (args.Count == 17 && args[16] == "--allow-attested-sdk")) ||
            !DrivePath(archive) || !DrivePath(directory) ||
            digest.Length != 64 || !digest.All(char.IsAsciiHexDigit) ||
            !int.TryParse(app, NumberStyles.None, CultureInfo.InvariantCulture, out var appGeneration) || appGeneration < 1 ||
            !int.TryParse(sdk, NumberStyles.None, CultureInfo.InvariantCulture, out var sdkGeneration) || sdkGeneration < 1 ||
            mode is not ("manual" or "automatic"))
            return null;

        return new(archive, digest, directory, appGeneration, sdkGeneration, args.Count == 17,
            mode == "manual" ? SaInteractionMode.Manual : SaInteractionMode.Automatic);
    }

    // Reject UNC and device forms before using any filesystem API on the supplied paths.
    private static bool DrivePath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' &&
        !path.AsSpan(2).Contains(':');

    internal static bool LocalPath(string path, Func<string, DriveType> drive, Func<string, FileAttributes> attributes)
    {
        if (!DrivePath(path)) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        if (drive(root) != DriveType.Fixed) return false;
        // Check parents first. Opening a child of a junction can already reach a remote share.
        var current = root;
        if ((attributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        foreach (var segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((attributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private static bool LocalPath(string path) =>
        LocalPath(path, static root => new DriveInfo(root).DriveType, File.GetAttributes);

    internal sealed record Launch(string Archive, string Digest, string Directory,
        int ApplicationGeneration, int SdkGeneration, bool AllowAttestedSdk, SaInteractionMode Restore);

    internal delegate Task<SilentReleaseResult> Connect(SilentReleaseConnection expected, Func<bool> stop,
        Action<SilentRegressionRecord> progress, CancellationToken token);

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "No path, exception text or application data can be printed on a failed check.")]
    internal static async Task<int> RunReservedAsync(
        Launch options, TextWriter output, TextWriter error, Connect connect, IProcessCensus census,
        Func<string, IEnumerable<string>>? listEvidence = null, TimeProvider? clock = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (!LocalPath(options.Directory) || !LocalPath(options.Archive))
                throw new InvalidDataException();
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Directory));
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                Directory.EnumerateFileSystemEntries(folder).Any() || cancellationToken.IsCancellationRequested)
                throw new InvalidDataException();

            using var input = File.Open(Path.GetFullPath(options.Archive), FileMode.Open, FileAccess.Read, FileShare.Read);
            var package = SilentReleasePackage.Verify(input, options.Digest);
            if (package is null)
                throw new InvalidDataException();

            // An existing marker refuses another launch, including a concurrent one. Its continued
            // presence is required, and any additional entry is a stop signal until recording.
            var marker = Path.Combine(folder, Marker);
            using var claim = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            clock ??= TimeProvider.System;
            var budget = TimeSpan.FromMinutes(15);
            var started = clock.GetTimestamp();
            using var deadline = new CancellationTokenSource(budget, clock);
            using var session = new CancellationTokenSource();
            // Capture the origin before cancelling an in-flight call. A later signal
            // cannot change which interruption the session first observed.
            var interruption = 0;
            void Interrupt(SilentReleaseStop source)
            {
                if (Interlocked.CompareExchange(ref interruption, (int)source + 1, 0) == 0)
                    session.Cancel();
            }

            using var onDeadline = deadline.Token.Register(() => Interrupt(SilentReleaseStop.SessionDeadline));
            using var onCancel = cancellationToken.Register(() => Interrupt(SilentReleaseStop.Cancelled));
            listEvidence ??= Directory.EnumerateFileSystemEntries;
            SilentReleaseStop? reason = null;
            bool Stop() => (reason ??= Observe()) is not null;
            SilentReleaseStop? TimeOrCancellation()
            {
                var expired = clock.GetElapsedTime(started) >= budget;
                var source = Volatile.Read(ref interruption);
                if (source != 0) return (SilentReleaseStop)(source - 1);
                return expired ? SilentReleaseStop.SessionDeadline : null;
            }

            SilentReleaseStop? Observe()
            {
                if (TimeOrCancellation() is { } interrupted) return interrupted;
                var issue = CheckEnvironment();
                // An interruption recorded while a read was in progress precedes
                // the result of that read, including a failed observation.
                return TimeOrCancellation() ?? issue;
            }

            SilentReleaseStop? CheckEnvironment()
            {
                try
                {
                    if (!File.Exists(marker) ||
                        !listEvidence(folder).SequenceEqual([marker], StringComparer.OrdinalIgnoreCase))
                        return SilentReleaseStop.EvidenceDirectoryChanged;
                }
                catch (Exception)
                {
                    return SilentReleaseStop.EvidenceDirectoryChanged;
                }

                try
                {
                    return ProcessIssue(census);
                }
                catch (Exception)
                {
                    return SilentReleaseStop.ProcessCheckFailed;
                }
            }

            var expected = new SilentReleaseConnection(package, options.ApplicationGeneration,
                options.SdkGeneration, options.AllowAttestedSdk, options.Restore);
            var result = Stop()
                ? new SilentReleaseResult("preflight", null, null, SilentRegressionDecision.NotReached, true, reason)
                : await connect(expected, Stop, record =>
                    output.WriteLine(FormattableString.Invariant($"{record.Step.Position} {record.Step.OperationId} {record.Decision}")),
                    session.Token).ConfigureAwait(false);

            // Resolve a cancellation seen inside the session. The final observation
            // can veto a pass but cannot revise an earlier failure or a received reply.
            reason ??= result.Reason == SilentReleaseStop.Cancelled
                ? TimeOrCancellation() ?? result.Reason : result.Reason;
            if (Stop())
                result = result with { Stopped = true, Reason = reason };
            var saved = await RecordFiles.TryWriteNewAsync(error, (Path.Combine(folder, RecordName),
                Serialize(package, result))).ConfigureAwait(false);
            if (!saved || !result.Passed)
            {
                await TryDisplayAsync(error, Recovery).ConfigureAwait(false);
                return 3;
            }
        }
        catch (Exception)
        {
            await TryDisplayAsync(error, "Release sweep refused or interrupted. " + Recovery).ConfigureAwait(false);
            return 3;
        }

        // Diagnostic output cannot reverse a completed, saved result.
        if (!await TryDisplayAsync(output, $"SA {SilentReleasePackage.Target} fixed checks passed. " +
            "Restore returned MP code 2. Verify the mode with the operator.").ConfigureAwait(false))
            await TryDisplayAsync(error, "Passing result saved. Final message unavailable. Verify the mode with the operator.")
                .ConfigureAwait(false);
        return 0;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "Display failures cannot override the recorded result or escape a controlled refusal.")]
    private static async Task<bool> TryDisplayAsync(TextWriter writer, string message)
    {
        try
        {
            await writer.WriteLineAsync(message).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static SilentReleaseStop? ProcessIssue(IProcessCensus census)
    {
        if (census.Count(ProcessCensus.SpatialAnalyzer) != 1) return SilentReleaseStop.ApplicationCount;
        if (census.Count(ProcessCensus.BriosaServer) != 1) return SilentReleaseStop.ServerCount;
        if (census.Count(ProcessCensus.BriosaWorker) != 1) return SilentReleaseStop.WorkerCount;
        if (census.Count(ProcessCensus.SpatialAnalyzerSdk) != 1) return SilentReleaseStop.SdkCount;
        return null;
    }

    private static async Task<SilentReleaseResult> RunConnectedAsync(
        SilentReleaseConnection expected, Func<bool> stop, Action<SilentRegressionRecord> progress, CancellationToken token)
    {
        // The externally started server is the only owner of a worker and an SDK connection.
        // Never follow redirects, environment proxies or a caller-supplied endpoint.
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var channel = GrpcChannel.ForAddress("http://127.0.0.1:50051",
            new GrpcChannelOptions { HttpHandler = handler, MaxRetryAttempts = 1 });
        return await new SilentReleaseSession(channel.CreateCallInvoker(), expected, stop, progress, token)
            .RunAsync().ConfigureAwait(false);
    }

    // Record only the release identities and decisions from the fixed plan. No runtime data, timing,
    // process IDs, caller arguments or returned objects. There is no read-back of the mode in SA.
    internal static string Serialize(SilentReleasePackage package, SilentReleaseResult result) =>
        JsonSerializer.Serialize(new
        {
            schema = 1,
            target = SilentReleasePackage.Target,
            version = SilentReleasePackage.Version,
            revision = package.Revision,
            zip_sha256 = package.Sha256,
            phase = result.Phase,
            passed = result.Passed,
            stop_reason = result.Reason?.ToString(),
            activated_sdk = result.SdkEvidence?.ToString(),
            connected_sa = result.SdkEvidence is null ? null : "RuntimeVerification",
            configured_mode = result.SdkEvidence is null ? null : "Silent",
            sweep = result.Sweep?.Decision.ToString(),
            restore = result.Restore.ToString(),
            steps = result.Sweep?.Records.Select(static record => new
            {
                position = record.Step.Position,
                operation = record.Step.OperationId,
                decision = record.Decision.ToString()
            })
        });
}
