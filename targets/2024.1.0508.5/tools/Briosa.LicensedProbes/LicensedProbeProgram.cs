using System.Globalization;
using System.Text.Json;
using Briosa.Server.Services;
using Microsoft.Extensions.Configuration;

namespace Briosa.LicensedProbes;

internal static class LicensedProbeProgram
{
    public const string Usage = """
        Usage (exact target only; see docs/testing/licensed-probe-session.md):
          Briosa.LicensedProbes --phase public-api|worker --dry-run [--fixtures <manifest.json>] [--output-directory <empty dir>]
          Briosa.LicensedProbes --phase public-api --confirm-licensed-sa2024 --fixtures <manifest.json>
              --output-directory <empty dir> --restore-sa-interaction-mode manual|automatic [--address http://127.0.0.1:50051]
          Briosa.LicensedProbes --phase worker --confirm-licensed-sa2024 --fixtures <manifest.json>
              --output-directory <empty dir> --restore-sa-interaction-mode manual|automatic
              --worker-path <package>\Briosa.Worker.exe
          Optional worker fallback (supply both or omit both):
              --connected-sa-attested-version 2024.1.0508.5 --connected-sa-attestation-reference <id>
          Recovery after a session stopped inside probe 25 or 29: add --interaction-mode-restore-only to either form.
          Optional: --activated-sdk-attestation-reference <id> --harness-revision <sha>
              --step-timeout-seconds <5-600> --operator-timeout-seconds <30-1800>
              --exclude-probe <n> (repeatable; a probe number of the selected phase, e.g. 12)
              --probe <n> (repeatable; run only these probes of the selected phase; opt-in probes 26 to 29 and 34 to 61 need it; 45 and 48 are 2026 only; 50 is not prepared)
              Run the associated data check alone with --phase worker --probe 56.
              Run the single-object runtime select check alone with --phase public-api --probe 57.
              Run --phase public-api --probe 58 alone on a fresh job.
              Worker probes 51 and 59 are dry-run only. Never replay the interrupted signed radial trial.
              Run the opted-in public associated data read alone on a fresh job, --phase public-api --probe 60.
              Run the opt-in unsigned radial check alone on a fresh job with --phase worker --probe 61.
          A licensed run pauses at operator checkpoints; answer each by writing its response file
          in the checkpoints folder of the output directory.
          To stop a licensed run, leave SpatialAnalyzer untouched and use one method only.
          Create signal files in the output directory and leave them empty.
          For a license prompt, create checkpoints\license-prompt-abort.signal or answer license-prompt-abort at a checkpoint.
          For other unexpected prompts, dialogs or hangs, create checkpoints\operator-stop.signal.
          Once detected, nothing more is sent, started or terminated. No step is sent again.
          In session 6 (probes 51 to 57) no dialog is dismissed for the harness.
          Licensed session 4 (#402) also has --observe-processes, a read-only process observation; run it with
          no other options for its own usage.
        """;

    public static IProbeTransport CreateTransport(ProbeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Phase == ProbePhase.PublicApi)
        {
            return new PublicApiTransport(options.Address!, options.StepTimeout, options.OperatorTimeout, ProcessCensus.Instance);
        }

        // The server's own modal-dialog detector (#313), bound as the packaged server binds it by
        // default: the exact-target SpatialAnalyzer that installation discovery finds. It only
        // reads that process's window state and never sends input.
        var detector = new SpatialAnalyzerModalDialogProbe(
            SpatialAnalyzerApplicationOptions.BindAndValidate(new ConfigurationBuilder().Build()),
            new WindowsSpatialAnalyzerProcessPlatform(),
            new WindowsSpatialAnalyzerWindowSource());
        return new WorkerTransport(options.WorkerPath!, options.StepTimeout, ProcessCensus.Instance,
            () => detector.Observe() == SpatialAnalyzerModalDialogState.ModalDialogOpen,
            matchingConnectedSaAttestation: options.MatchingConnectedSaAttestation);
    }

    /// <summary>The licensed-run operator console: progress on standard output, checkpoints through files.</summary>
    public static IOperatorConsole CreateOperatorConsole(ProbeOptions options, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new FileOperatorConsole(Path.Combine(options.OutputDirectory!, FileOperatorConsole.DirectoryName),
            output, options.OperatorTimeout, TimeProvider.System);
    }

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        TextWriter output,
        TextWriter error,
        Func<ProbeOptions, IProbeTransport> transportFactory,
        Func<ProbeOptions, TextWriter, IOperatorConsole> consoleFactory,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentNullException.ThrowIfNull(consoleFactory);
        ArgumentNullException.ThrowIfNull(clock);

        ProbeOptions options;
        ProbePlan plan;
        try
        {
            options = ProbeOptions.Parse(arguments);
            var manifest = options.FixturesPath is null
                ? FixtureManifest.Placeholder
                : FixtureManifest.Parse(await File.ReadAllTextAsync(options.FixturesPath, cancellationToken).ConfigureAwait(false));
            if (!options.DryRun && !File.Exists(manifest.UiProfileFile))
                throw new ProbeUsageException("The manifest's ui_profile_file does not exist.");
            if (options.OutputDirectory is not null && (File.Exists(options.OutputDirectory) ||
                (Directory.Exists(options.OutputDirectory) && Directory.EnumerateFileSystemEntries(options.OutputDirectory).Any())))
                throw new ProbeUsageException("--output-directory must be new or empty; records are never overwritten.");

            // An exclusion outside this phase or of a prerequisite is a usage error.
            plan = options.InteractionModeRestoreOnly
                ? ProbePlan.CreateInteractionModeRestore(options.Phase, options.InteractionMode)
                : ProbePlan.Create(options.Phase, manifest, options.ExcludedProbes, options.InteractionMode, options.SelectedProbes);

            // SA keeps the mode across restarts and has no getter: only the operator knows what to restore.
            if (!options.DryRun && plan.SetsInteractionMode && !options.InteractionMode.Supplied)
                throw new ProbeUsageException(
                    $"The plan changes SA Interaction Mode (probes 25 to 29); a licensed run requires {ProbeOptions.RestoreModeOption} " +
                    "manual|automatic, or --exclude-probe 25 in the default plan.");
        }
        catch (ProbeUsageException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            await error.WriteLineAsync(Usage).ConfigureAwait(false);
            return 2;
        }
        catch (InvalidDataException exception)
        {
            // Manifest validation messages are harness-authored and contain no manifest values.
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync("The fixture manifest could not be read.").ConfigureAwait(false);
            return 2;
        }

        if (options.DryRun)
        {
            await output.WriteAsync(plan.RenderDryRun()).ConfigureAwait(false);
            if (options.OutputDirectory is not null)
            {
                if (!TryWrite(ProbeSession.DryRun(plan, clock), options.OutputDirectory, out var files))
                {
                    await error.WriteLineAsync(RecordFiles.WriteFailure).ConfigureAwait(false);
                    return 2;
                }

                await output.WriteLineAsync($"Plan records: {Path.GetFileName(files.JsonPath)}, {Path.GetFileName(files.MarkdownPath)}").ConfigureAwait(false);
            }

            return 0;
        }

        // Fail before any client starts if the record cannot be written.
        try
        {
            Directory.CreateDirectory(options.OutputDirectory!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            await error.WriteLineAsync(RecordFiles.WriteFailure).ConfigureAwait(false);
            return 2;
        }
        var operatorIdentity = new SessionIdentity
        {
            ConnectedSpatialAnalyzerAttestedVersion = options.ConnectedSaAttestedVersion,
            ConnectedSpatialAnalyzerAttestationReference = options.ConnectedSaAttestationReference,
            ActivatedSdkAttestationReference = options.ActivatedSdkAttestationReference,
            HarnessRevision = options.HarnessRevision
        };

        ProbeSessionRecord record;
        var console = consoleFactory(options, output);
        var transport = transportFactory(options);
        await using (transport.ConfigureAwait(false))
        {
            record = await ProbeSession.RunAsync(plan, transport, clock, operatorIdentity, console, cancellationToken).ConfigureAwait(false);
        }

        // The operator can signal a stop during graceful shutdown. A license prompt still takes precedence.
        record = ProbeSession.WithOperatorStop(record, console.OperatorStop, transport: null);
        record = ProbeSession.WithLicensePrecedence(record, console.LicenseAbort, transport: null);
        if (!TryWrite(record, options.OutputDirectory!, out var written))
        {
            await error.WriteLineAsync(RecordFiles.WriteFailure).ConfigureAwait(false);
            return 2;
        }

        var observed = record.Steps.Count(static step => step.Classification == StepClassification.Observed);
        var excluded = record.Steps.Count(static step => step.Classification == StepClassification.Excluded);
        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"Phase {ProbePlan.PhaseName(record.Phase)}: {observed} of {record.Steps.Count - excluded} steps observed; " +
            $"excluded_steps={excluded}; " +
            $"completed={record.Completed}; stopped_at={record.StoppedAt ?? "none"}; stop_reason={record.StopReason ?? "none"}.")).ConfigureAwait(false);
        if (record.ExcludedProbes.Count > 0)
        {
            await output.WriteLineAsync(ProbePlan.ExclusionStatement(record.ExcludedProbes) + ".").ConfigureAwait(false);
        }

        if (record.SelectedProbes.Count > 0)
        {
            await output.WriteLineAsync(ProbePlan.SelectionStatement(record.SelectedProbes) + ".").ConfigureAwait(false);
        }

        if (record.EndedInPlannedStall)
        {
            await output.WriteLineAsync(
                "The last step stalled as planned: its completion is unknown and nothing was sent after it. " +
                (record.StopReason is null
                    ? "Dismiss the dialog if it is still open, then follow the runbook's stall recovery before any further SDK use."
                    : ProbeRecorder.StoppedStallGuidance)).ConfigureAwait(false);
        }

        if (plan.ServerSetsSilent && !record.Completed)
        {
            await output.WriteLineAsync(
                "The server set Silent at Connect, and SA stays in Silent unless the restore step completed: stop the server, " +
                $"start it again without the Silent setting (InteractionMode=Unchanged), and run {ProbeOptions.RestoreOnlyFlag} on a clean SA.").ConfigureAwait(false);
        }
        else if (plan.SetsInteractionMode && !record.Completed && !plan.InteractionModeRestoreOnly)
        {
            await output.WriteLineAsync(
                "If probe 25 set Silent before the stop, SA is still in Silent: after recovery, run this phase again with " +
                $"{ProbeOptions.RestoreOnlyFlag} on a clean SA.").ConfigureAwait(false);
        }

        // Probes 54 and 55: the one folder this run made for its frame-set files, by its exact
        // name and never its path. Nothing else is the run's to clean.
        foreach (var area in plan.CatalogSteps.Select(static step => step.DataFile?.Area).OfType<ProbeFileArea>().Distinct().Where(static area => area.Created))
        {
            await output.WriteLineAsync(
                $"Frame-set files: this run made the folder {Path.GetFileName(area.DirectoryPath)} under the temporary folder. " +
                "Delete exactly that folder once SpatialAnalyzer is closed, never by a wildcard, and keep its name out of the evidence.").ConfigureAwait(false);
        }

        await output.WriteLineAsync($"Records: {Path.GetFileName(written.JsonPath)}, {Path.GetFileName(written.MarkdownPath)}").ConfigureAwait(false);
        return record.Completed ? 0 : 1;
    }

    // Records are written at the command's boundary: a folder or file that cannot be written ends
    // the command with a fixed message that names no path.
    private static bool TryWrite(ProbeSessionRecord record, string directory, out (string JsonPath, string MarkdownPath) files)
    {
        try
        {
            files = ProbeRecorder.Write(record, directory);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            files = default;
            return false;
        }
    }
}
