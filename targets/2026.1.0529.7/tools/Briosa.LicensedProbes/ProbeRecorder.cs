using System.Globalization;
using System.Text;
using System.Text.Json;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>
/// Writes a session as structured JSON and as a markdown evidence draft in the
/// style of docs/testing/evidence. Neither contains argument or returned values,
/// manifest contents, paths, or raw exception text.
/// </summary>
internal static class ProbeRecorder
{
    internal const string StoppedStallGuidance =
        "Leave SpatialAnalyzer, the server, the worker and any open dialog untouched for the maintainer. " +
        "Follow the license instructions first if a license prompt appeared.";

    // 2 adds the "exclusions" object and the "excluded" step classification.
    // 3 adds "interaction_mode", and per step the planned operator checkpoints, the
    // operator's observations, the client deadline, and the elapsed time.
    // 4 adds "ended_in_planned_stall", "selection", and "server_interaction_mode_setting",
    // per step "expected_stall" and "server_interaction_mode", and per outcome
    // "recovery_guidance" and "execution_state".
    // 5 (#402) adds "fixtures_missing" and "response_limits", per step "required_fixture",
    // "measures_response_size" and the "fixture-missing" classification, and per outcome
    // "response_size"; a size step also has "list_result" (whether a list came back, and where
    // its element count comes from, if anywhere).
    // 6 adds the connected SpatialAnalyzer runtime version and identity evidence source.
    // 7 (#546) adds the "replace-list-entry-item-type" variant with its "entry_index" and
    // "item_type", and per step "json_file" (whether the harness wrote the file before the step).
    // 8 (#573) adds the "unsigned-axis-name" and "signed-axis-name" variants (the one a step has
    // is the family the shipped sequence does not send), the "prerequisite-not-met"
    // classification, and per step "data_file" (the frame-set file's role),
    // "only_after_success_of", "only_after_observation" and "required_operator_detail"; the stop
    // reasons "operator-stop-signal" and "data-file-changed-since-produced"; and "derives_flags".
    public const int SchemaVersion = 8;

    public static string FileStem(ProbeSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return $"probe-277-{ProbePlan.PhaseName(record.Phase)}-{ProbeTarget.SpatialAnalyzerTarget}{(record.DryRun ? "-dry-run" : string.Empty)}";
    }

    /// <summary>Writes both files into an empty or new directory. Never overwrites.</summary>
    public static (string JsonPath, string MarkdownPath) Write(ProbeSessionRecord record, string directory)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        var stem = Path.Combine(directory, FileStem(record));
        var jsonPath = stem + ".json";
        var markdownPath = stem + ".md";
        using (var json = new FileStream(jsonPath, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(json, new UTF8Encoding(false)))
        {
            writer.Write(ToJson(record));
        }

        using (var markdown = new FileStream(markdownPath, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(markdown, new UTF8Encoding(false)))
        {
            writer.Write(ToMarkdown(record));
        }

        return (jsonPath, markdownPath);
    }

    public static string ToJson(ProbeSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schema_version", SchemaVersion);
            json.WriteString("issue", ProbeTarget.Issue);
            json.WriteString("spatial_analyzer_target", ProbeTarget.SpatialAnalyzerTarget);
            json.WriteString("phase", ProbePlan.PhaseName(record.Phase));
            json.WriteString("mode", record.DryRun ? "dry-run" : "licensed");
            json.WriteBoolean("placeholder_fixtures", record.PlaceholderFixtures);
            json.WriteString("started_at", record.StartedAt.ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("completed_at", record.CompletedAt.ToString("O", CultureInfo.InvariantCulture));
            json.WriteBoolean("completed", record.Completed);
            WriteNullable(json, "stopped_at", record.StoppedAt);
            WriteNullable(json, "stop_reason", record.StopReason);
            WriteNullable(json, "superseded_stop_reason", record.SupersededStopReason);
            json.WriteBoolean("ended_in_planned_stall", record.EndedInPlannedStall);
            WriteExclusions(json, record);
            WriteSelection(json, record);
            WriteInteractionMode(json, record.InteractionMode);
            WriteNullable(json, "server_interaction_mode_setting", record.ServerInteractionModeSetting);
            json.WriteStartArray("fixtures_missing");
            foreach (var fixture in record.MissingFixtures)
            {
                json.WriteStringValue(fixture);
            }

            json.WriteEndArray();
            json.WriteStartObject("response_limits");
            json.WriteNumber("worker_response_budget_bytes", WorkerResponseBudget.Bytes);
            json.WriteNumber("published_client_receive_limit_bytes", ResponseSize.PublishedClientReceiveLimitBytes);
            json.WriteEndObject();
            json.WriteStartObject("identity");
            WriteNullable(json, "server_version", record.Identity.ServerVersion);
            WriteNullable(json, "server_source_revision", record.Identity.ServerSourceRevision);
            WriteNullable(json, "activated_sdk_version", record.Identity.ActivatedSdkVersion);
            WriteNullable(json, "activated_sdk_evidence", record.Identity.ActivatedSdkEvidence);
            WriteNullable(json, "activated_sdk_attestation_reference", record.Identity.ActivatedSdkAttestationReference);
            WriteNullable(json, "connected_sa_runtime_version", ConnectedRuntimeVersion(record.Identity));
            WriteNullable(json, "connected_sa_evidence", ConnectedEvidence(record.Identity));
            WriteNullable(json, "connected_sa_attested_version", record.Identity.ConnectedSpatialAnalyzerAttestedVersion);
            WriteNullable(json, "connected_sa_attestation_reference", record.Identity.ConnectedSpatialAnalyzerAttestationReference);
            WriteNullable(json, "harness_revision", record.Identity.HarnessRevision);
            json.WriteEndObject();
            json.WriteStartArray("steps");
            foreach (var step in record.Steps)
            {
                WriteStep(json, step, record);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    // Always present, so a record with no exclusions says so explicitly.
    private static void WriteExclusions(Utf8JsonWriter json, ProbeSessionRecord record)
    {
        json.WriteStartObject("exclusions");
        var any = record.ExcludedProbes.Count > 0;
        WriteNullable(json, "statement", any ? ProbePlan.ExclusionStatement(record.ExcludedProbes) : null);
        WriteNullable(json, "excluded_by", any ? "operator" : null);

        // The harness never records why; the committed evidence must.
        json.WriteBoolean("reason_recorded_by_harness", false);
        json.WriteStartArray("probes");
        foreach (var probe in record.ExcludedProbes)
        {
            json.WriteNumberValue(probe);
        }

        json.WriteEndArray();
        json.WriteStartArray("steps");
        foreach (var step in record.Steps.Where(static step => step.Classification == StepClassification.Excluded))
        {
            json.WriteStringValue(step.Step.Id);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    // Null for the default plan; otherwise the probes the operator named with --probe.
    private static void WriteSelection(Utf8JsonWriter json, ProbeSessionRecord record)
    {
        if (record.SelectedProbes.Count == 0)
        {
            json.WriteNull("selection");
            return;
        }

        json.WriteStartObject("selection");
        json.WriteString("statement", ProbePlan.SelectionStatement(record.SelectedProbes));
        json.WriteString("selected_by", "operator");
        json.WriteStartArray("probes");
        foreach (var probe in record.SelectedProbes)
        {
            json.WriteNumberValue(probe);
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    // Null when the plan never changes SA's interaction mode.
    private static void WriteInteractionMode(Utf8JsonWriter json, InteractionModeSettings? mode)
    {
        if (mode is null)
        {
            json.WriteNull("interaction_mode");
            return;
        }

        json.WriteStartObject("interaction_mode");
        json.WriteString("restore_sa_interaction_mode", InteractionModeSettings.ModeName(mode.Restore));
        json.WriteBoolean("restore_supplied_by_operator", mode.Supplied);
        json.WriteString("mp_interaction_mode", "Halt on Failure or Partial Success");
        json.WriteString("mp_dialog_interaction_mode", "Allow Application Interaction");
        json.WriteEndObject();
    }

    private static void WriteStep(Utf8JsonWriter json, ProbeStepRecord record, ProbeSessionRecord session)
    {
        var step = record.Step;
        json.WriteStartObject();
        json.WriteString("id", step.Id);
        json.WriteString("probe", step.Probe);
        json.WriteString("kind", ProbePlan.KindName(step.Kind));
        json.WriteString("purpose", step.Purpose);
        json.WriteString("rpc", step.Operation.FullyQualifiedMethod);
        json.WriteString("mp_step", step.Command.StepName);
        json.WriteBoolean("mp_step_is_shipped_text", string.Equals(step.Command.StepName, step.ShippedCommand.StepName, StringComparison.Ordinal));
        json.WriteStartObject("variant");
        json.WriteString("kind", VariantName(step.Variant.Kind));
        WriteNullable(json, "argument", step.Variant.ArgumentLabel);
        WriteNullable(json, "replacement", step.Variant.Replacement);
        if (step.Variant.EntryIndex is { } entry)
        {
            json.WriteNumber("entry_index", entry);
        }
        else
        {
            json.WriteNull("entry_index");
        }

        WriteNullable(json, "item_type", step.Variant.ItemType?.ToString());
        json.WriteEndObject();
        json.WriteStartArray("sequence");
        foreach (var line in ProbePlan.DescribeSequence(step))
        {
            json.WriteStringValue(line);
        }

        json.WriteEndArray();
        json.WriteString("acceptable", ProbePlan.AcceptanceText(step));
        if (step.ExpectedStall is { } stall)
        {
            json.WriteStartObject("expected_stall");
            json.WriteString("transport", stall.Transport);
            json.WriteString("diagnostic_code", stall.DiagnosticCode);
            WriteNullable(json, "failure_kind", stall.FailureKind);
            WriteNullable(json, "recovery_guidance", stall.RecoveryGuidance);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("expected_stall");
        }

        WriteNullable(json, "server_interaction_mode",
            step.ServerInteractionMode is { } setting ? InteractionModeSettings.ModeName(setting) : null);
        WriteNullable(json, "destructive_target", step.DestructiveTarget);
        WriteNullable(json, "required_fixture", step.RequiredFixture);
        json.WriteBoolean("measures_response_size", step.MeasuresResponseSize);
        if (step.JsonFile is { } jsonFile)
        {
            json.WriteStartObject("json_file");
            json.WriteBoolean("harness_writes_before", jsonFile.HarnessWritesBefore);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("json_file");
        }

        if (step.DataFile is { } dataFile)
        {
            json.WriteStartObject("data_file");
            json.WriteString("role", DataFileRoleName(dataFile.Role));
            json.WriteBoolean("compares_with_control", dataFile.ComparesWithControl);
            json.WriteBoolean("checks_fields", dataFile.ChecksFields);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("data_file");
        }

        json.WriteStartArray("only_after_success_of");
        foreach (var id in step.OnlyAfterSuccessOf)
        {
            json.WriteStringValue(id);
        }

        json.WriteEndArray();
        json.WriteStartArray("only_after_observation");
        foreach (var needed in step.OnlyAfterObservation)
        {
            json.WriteStartObject();
            json.WriteString("step", needed.StepId);
            json.WriteString("key", needed.Key);
            json.WriteString("value", needed.Value);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteBoolean("derives_flags", step.Derives is not null);
        WriteNullable(json, "required_operator_detail", step.RequiredOperatorDetail);

        if (step.MeasuresResponseSize && record.Outcome is not null)
        {
            var list = ListResultOf(session, record);
            json.WriteStartObject("list_result");
            json.WriteString("list", list.List);
            if (list.Elements is { } elements)
                json.WriteNumber("elements", elements);
            else
                json.WriteNull("elements");
            json.WriteString("elements_from", list.ElementsFrom);
            json.WriteEndObject();
        }

        json.WriteBoolean("requires_operator", step.RequiresOperator);
        json.WriteStartArray("operator_checkpoints");
        foreach (var timing in new[] { OperatorCheckpoint.Before, OperatorCheckpoint.After }.Where(timing => step.Checkpoints.HasFlag(timing)))
        {
            json.WriteStringValue(FileOperatorConsole.TimingName(timing));
        }

        json.WriteEndArray();
        if (step.ClientTimeout is { } deadline)
        {
            json.WriteNumber("client_timeout_seconds", (long)deadline.TotalSeconds);
        }
        else
        {
            json.WriteNull("client_timeout_seconds");
        }

        json.WriteString("classification", ClassificationName(record.Classification));
        if (record.ElapsedMilliseconds is { } elapsed)
        {
            json.WriteNumber("elapsed_ms", elapsed);
        }
        else
        {
            json.WriteNull("elapsed_ms");
        }

        json.WriteStartArray("operator_observations");
        foreach (var observation in record.OperatorObservations)
        {
            json.WriteStartObject();
            json.WriteString("timing", FileOperatorConsole.TimingName(observation.Timing));
            json.WriteString("text", observation.Text);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        if (record.Outcome is null)
        {
            json.WriteNull("outcome");
        }
        else
        {
            WriteOutcome(json, record.Outcome);
        }

        json.WriteStartArray("hypotheses");
        foreach (var hypothesis in record.Hypotheses)
        {
            json.WriteStartObject();
            json.WriteString("label", hypothesis.Label);
            json.WriteString("observation", hypothesis.ObservationKey);
            json.WriteString("expected", hypothesis.ExpectedValue);
            json.WriteBoolean("matched", hypothesis.Matched);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        if (step.Requirement is null)
        {
            json.WriteNull("requirement");
        }
        else
        {
            json.WriteStartObject("requirement");
            json.WriteString("description", step.Requirement.Description);
            if (record.RequirementSatisfied is { } satisfied)
            {
                json.WriteBoolean("satisfied", satisfied);
            }
            else
            {
                json.WriteNull("satisfied");
            }

            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    private static void WriteOutcome(Utf8JsonWriter json, ProbeOutcome outcome)
    {
        json.WriteStartObject("outcome");
        json.WriteString("kind", outcome.Kind.ToString());
        json.WriteString("transport", outcome.Transport);
        WriteNullable(json, "execute_step_returned", outcome.ExecuteStepReturned);
        WriteNullable(json, "mp_result_retrieved", outcome.MpResultRetrieved);
        if (outcome.MpResultCode is { } code)
        {
            json.WriteNumber("mp_result_code", code);
        }
        else
        {
            json.WriteNull("mp_result_code");
        }

        json.WriteStartArray("outputs");
        foreach (var output in outcome.Outputs)
        {
            json.WriteStartObject();
            json.WriteString("name", output.Name);
            json.WriteBoolean("retrieved", output.Retrieved);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        WriteNullable(json, "diagnostic_code", outcome.DiagnosticCode);
        WriteNullable(json, "failure_kind", outcome.FailureKind);
        WriteNullable(json, "execution_disposition", outcome.ExecutionDisposition);
        WriteNullable(json, "recovery_guidance", outcome.RecoveryGuidance);
        WriteNullable(json, "execution_state", outcome.ExecutionState);
        if (outcome.Size is { } size)
        {
            json.WriteStartObject("response_size");
            WriteNullable(json, "received_frame_bytes", size.ReceivedFrameBytes);
            WriteNullable(json, "public_message_bytes", size.PublicMessageBytes);
            json.WriteBoolean("encoding_rejected", size.EncodingRejected);

            // A rejected result's own size is never measured: the frame is its replacement.
            json.WriteString("original_size", size.EncodingRejected ? "unknown" : "as received");
            WriteNullable(json, "exceeds_published_client_limit", size.ExceedsPublishedClientLimit);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("response_size");
        }

        json.WriteStartObject("observations");
        foreach (var (key, value) in outcome.Observations)
        {
            json.WriteString(key, value);
        }

        json.WriteEndObject();
        json.WriteEndObject();
    }

    public static string ToMarkdown(ProbeSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = new StringBuilder();
        var date = record.StartedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        text.Append(CultureInfo.InvariantCulture,
            $"# SA {ProbeTarget.SpatialAnalyzerTarget} licensed probe observations, {ProbePlan.PhaseName(record.Phase)} phase ({ProbeTarget.Issue}) — {date}\n\n");
        if (record.DryRun)
        {
            text.Append("**Dry run.** This file lists planned calls only. Nothing was started, connected, or executed; ")
                .Append("it is not evidence and must not be committed as an observation record.\n\n");
        }
        else
        {
            text.Append(Introduction(record)).Append("\n\n");
        }

        if (!record.DryRun && record.InteractionMode is { } mode)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"**Interaction mode.** The plan's Set Interaction Mode steps send SA Interaction Mode `{InteractionModeSettings.ModeName(mode.Restore)}` ")
                .Append(mode.Supplied ? "(the operator's restore mode)" : "(a placeholder)")
                .Append(", except a Silent step, which sends `Silent`. Each sends MP mode `Halt on Failure or Partial Success` and MP dialog mode ")
                .Append("`Allow Application Interaction`. SA keeps these across restarts and has no getter. ")
                .Append("The table shows which of these steps ran.\n\n");
        }

        if (record.ServerInteractionModeSetting is { } setting)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"**Server setting.** The plan needed the server started with `--Briosa:SpatialAnalyzer:InteractionMode={setting}`, as the dry run printed it")
                .Append(string.Equals(setting, ProbePlan.UnchangedSetting, StringComparison.Ordinal)
                    ? ", so only the plan's own steps set SA Interaction Mode.\n\n"
                    : ". The server applies it after each Connect, before it reports ready.\n\n");
        }

        if (record.SelectedProbes.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"**{ProbePlan.SelectionStatement(record.SelectedProbes)}.** ")
                .Append("The JSON record identifies each guard and setup step. The table below lists probes and checks. Projection surface setup for probe 38 or 46 depends on the selection and the fixture manifest.\n\n");
        }

        if (record.MissingFixtures.Count > 0)
        {
            var missing = record.Steps.Where(static step => step.Classification == StepClassification.FixtureMissing).Select(static step => $"`{step.Step.Id}`");
            text.Append(CultureInfo.InvariantCulture, $"**{ProbePlan.FixtureMissingStatement(record.MissingFixtures)}.** ")
                .Append(CultureInfo.InvariantCulture, $"Steps never sent: {string.Join(", ", missing)}.\n\n");
        }

        if (record.ExcludedProbes.Count > 0)
        {
            var excluded = record.Steps.Where(static step => step.Classification == StepClassification.Excluded).Select(static step => $"`{step.Step.Id}`");
            text.Append(CultureInfo.InvariantCulture,
                $"**{ProbePlan.ExclusionStatement(record.ExcludedProbes)}.** Excluded steps, never sent: {string.Join(", ", excluded)}. ")
                .Append("Guard and fixture setup steps are never excluded. ")
                .Append("The justification for each exclusion must be stated in the committed evidence.\n\n");
        }

        text.Append("| Step | # | MP step | Variant | Observed result |\n");
        text.Append("| --- | --- | --- | --- | --- |\n");
        foreach (var step in record.Steps.Where(static step => step.Step.Kind is ProbeStepKind.Probe or ProbeStepKind.Check))
        {
            text.Append(CultureInfo.InvariantCulture,
                $"| `{step.Step.Id}` | {step.Step.Probe} | {Cell(step.Step.Command.StepName)} | {Cell(VariantText(step.Step))} | {Cell(ResultText(record.Phase, step))} |\n");
        }

        AppendResultSizes(text, record);

        var fixtures = record.Steps.Where(static step => step.Step.Kind is ProbeStepKind.Guard or ProbeStepKind.Setup).ToList();
        text.Append(CultureInfo.InvariantCulture,
            $"\nGuard and fixture steps: {fixtures.Count(static step => step.Classification == StepClassification.Observed)} of {fixtures.Count} observed as planned.\n");

        if (record.StopReason is not null)
        {
            var where = record.StoppedAt is { } id ? $" at `{id}`"
                : record.Steps.Any(static step => step.ElapsedMilliseconds.HasValue) ? " during shutdown" : " before any step";
            text.Append(CultureInfo.InvariantCulture, $"\nThe session stopped{where} (`{record.StopReason}`). ");
            if (record.SupersededStopReason is { } superseded)
            {
                var signal = record.StopReason == ProbeSession.LicensePromptStop
                    ? "A license prompt was signalled" : "The operator signalled a stop";
                text.Append(CultureInfo.InvariantCulture,
                    $"{signal} while `{superseded}` was being handled. The signal takes precedence. ")
                    .Append("Once the harness saw it, it sent, started and terminated nothing more. An action already sent was not recalled. ");
            }
        }

        if (record.EndedInPlannedStall)
        {
            var stall = record.Steps.Last(static step => step.Classification != StepClassification.Excluded).Step.Id;
            if (record.StopReason is null)
            {
                text.Append('\n');
            }

            text.Append(CultureInfo.InvariantCulture, $"The run ended as planned in the stall of its last step, `{stall}`. ")
                .Append("Completion of that step is unknown. It was not replayed and nothing was sent after it. ")
                .Append(record.StopReason is null
                    ? "Follow the runbook's stall recovery before any further SDK use."
                    : StoppedStallGuidance)
                .Append('\n');
        }
        else if (record.StopReason is not null)
        {
            var unknown = record.StopReason == ProbeSession.UnknownOutcomeStop ||
                record.SupersededStopReason == ProbeSession.UnknownOutcomeStop ||
                record.Steps.Any(static step => step.Outcome?.CompletionUnknown == true);
            text.Append(unknown
                ? "Completion of that step is unknown. It was not replayed. Follow the runbook's recovery before any further SDK use.\n"
                : "Nothing was replayed.\n");
        }

        var notRun = record.Steps.Where(static step => step.Classification == StepClassification.NotRun).Select(static step => step.Step.Id).ToList();
        if (!record.DryRun && notRun.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nNot run: {string.Join(", ", notRun.Select(static id => $"`{id}`"))}.\n");
        }

        var notMet = record.Steps.Where(static step => step.Classification == StepClassification.PrerequisiteNotMet).Select(static step => step.Step.Id).ToList();
        if (notMet.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture,
                    $"\nNever sent, because a step they are sent only after did not succeed or did not record what they wait for, or the file an earlier step was to produce was not seen written: {string.Join(", ", notMet.Select(static id => $"`{id}`"))}. ")
                .Append("That is not a pass, and it is not an answer to the step's own question.\n");
        }

        text.Append("\nThese are observations of one bounded session, not vendor guarantees. ")
            .Append("Maintainer follow-up tasks are recorded below before this draft is committed.\n\n## Follow-up\n\n- (maintainer)\n");
        return text.ToString();
    }

    // Probe 34 (#402): one row per size step, with counts and byte sizes only.
    private static void AppendResultSizes(StringBuilder text, ProbeSessionRecord record)
    {
        var sized = record.Steps.Where(static step => step.Step.MeasuresResponseSize).ToList();
        if (sized.Count == 0)
        {
            return;
        }

        text.Append(CultureInfo.InvariantCulture,
            $"\n**Result sizes (probe 34).** This build's worker response budget is {WorkerResponseBudget.Bytes} bytes; ")
            .Append(CultureInfo.InvariantCulture, $"the published clients receive at most {ResponseSize.PublishedClientReceiveLimitBytes} bytes.\n\n")
            .Append("| Step | Elements | Received frame bytes | Protobuf message bytes | Encoding |\n")
            .Append("| --- | --- | --- | --- | --- |\n");
        foreach (var step in sized)
        {
            var size = step.Outcome?.Size;
            var list = step.Outcome is null ? null : ListResultOf(record, step);
            var elements = list is null ? "-" : list.Elements?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            if (list is { ElementsFrom: "count" })
            {
                elements += " (from its count)";
            }

            text.Append(CultureInfo.InvariantCulture,
                $"| `{step.Step.Id}` | {elements} | {Bytes(size?.ReceivedFrameBytes)} | {Bytes(size?.PublicMessageBytes)} | ")
                .Append(step.Classification switch
                {
                    StepClassification.FixtureMissing => "not run (fixture missing)",
                    StepClassification.Excluded => "excluded",
                    StepClassification.NotRun => "not run",
                    _ => list?.List switch
                    {
                        "delivered" => "delivered",
                        "rejected" => "rejected; original size unknown",
                        _ => "unavailable (no list returned)"
                    }
                })
                .Append(" |\n");
        }

        text.Append("\nWhen the worker rejected a result's encoding, the frame size is that of its bounded replacement and the ")
            .Append("original size is unknown: the same code covers a result over the budget and a value that cannot be encoded. ")
            .Append("Worker: record the received replacement or error frame's bytes. Public RPC error: no result message was delivered; ")
            .Append("leave public message bytes blank. Trailer size was not measured. The element count comes from the ")
            .Append("list, or else from a successful count of the same group just before it; with neither, it is unknown.\n");
    }

    /// <summary>Whether a size step's list came back, and its element count with its source.</summary>
    internal sealed record ListResult(string List, int? Elements, string ElementsFrom);

    // A list is "delivered" only when the step succeeded with its element count; otherwise it was
    // "rejected" (its encoding) or is "unavailable". The count is the list's own, or else that of
    // a successful count check the step depends on (c34-count-N, c34-count-job-group); the
    // object lists have none, and a count check that ended in an MP failure supplies none.
    internal static ListResult ListResultOf(ProbeSessionRecord session, ProbeStepRecord step)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(step);
        var outcome = step.Outcome;
        int? listed = outcome is { Kind: ProbeOutcomeKind.Succeeded } &&
            (outcome.Observations.TryGetValue("element_count", out var text) || outcome.Observations.TryGetValue("match_count", out text)) &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        var list = listed is not null ? "delivered" : outcome?.Size is { EncodingRejected: true } ? "rejected" : "unavailable";
        if (listed is not null)
        {
            return new ListResult(list, listed, "list");
        }

        foreach (var prerequisite in step.Step.Prerequisites)
        {
            if (session.Steps.FirstOrDefault(other => other.Step.Id == prerequisite) is
                    { Step.Kind: ProbeStepKind.Check, Outcome: { Kind: ProbeOutcomeKind.Succeeded } counted } &&
                counted.Observations.TryGetValue("points_count", out var countText) &&
                int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                return new ListResult(list, count, "count");
            }
        }

        return new ListResult(list, null, "unknown");
    }

    private static string Bytes(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string Introduction(ProbeSessionRecord record)
    {
        var identity = record.Identity;
        var client = record.Phase == ProbePhase.PublicApi
            ? "the generated gRPC client against one packaged Briosa server and its single SDK worker"
            : "one directly hosted Briosa worker process with one SDK client on one STA";
        var sdk = identity.ActivatedSdkVersion is null
            ? "The activated SDK version was not runtime-observed by the harness"
            : $"The activated SDK version was `{identity.ActivatedSdkVersion}` ({identity.ActivatedSdkEvidence ?? "unclassified"} evidence)";
        var connected = ConnectedRuntimeVersion(identity) is { } version
            ? $" Connected SpatialAnalyzer runtime version: `{version}`."
            : string.Empty;
        if (ConnectedEvidence(identity) is { } evidence)
            connected += $" Connected SpatialAnalyzer evidence source: `{evidence}`.";
        if (identity.ConnectedSpatialAnalyzerAttestedVersion is { } attested)
            connected += $" The operator supplied a connected SpatialAnalyzer attestation of `{attested}` (reference `{identity.ConnectedSpatialAnalyzerAttestationReference}`).";
        var server = identity.ServerVersion is null ? string.Empty : $" Server `{identity.ServerVersion}` from `{identity.ServerSourceRevision ?? "unknown"}`.";
        // Probe 61 keeps its object names and its collection count out of every record.
        var retained = record.SelectedProbes is [60]
            ? "The plan creates a collection, four points and one plane fit. It destroys nothing. " +
              "It records guard decisions, step outcomes and read categories without collection counts or returned names. "
            : record.SelectedProbes is [61]
            ? "The plan uses its own fixtures in a new collection and destroys nothing. " +
              "Only structural results were retained: setter, `ExecuteStep`, and `GetMPStepResult` dispositions, MP result codes, " +
              "output retrieval, and which computed place each point matched. "
            : $"The plan uses fixtures in the new collection `{FixtureNames.Collection}` and destroys points only in its own disposable clouds. " +
              "Only structural results were retained: setter, `ExecuteStep`, and `GetMPStepResult` dispositions, MP result codes, " +
              "output retrieval, and counts of harness-created objects. ";
        return $"A maintainer-authorized, bounded probe session used {client}. " +
            $"The configured SpatialAnalyzer target was `{ProbeTarget.SpatialAnalyzerTarget}`. {sdk}.{connected}{server} " +
            retained + "No application values, paths, or license data were retained.";
    }

    private static string? ConnectedRuntimeVersion(SessionIdentity identity) =>
        identity.ConnectedSpatialAnalyzerEvidence == Api.RuntimeIdentityEvidenceSource.RuntimeVerification &&
        WorkerSpatialAnalyzerVersion.IsCanonical(identity.ConnectedSpatialAnalyzerRuntimeVersion)
            ? identity.ConnectedSpatialAnalyzerRuntimeVersion
            : null;

    private static string? ConnectedEvidence(SessionIdentity identity) =>
        identity.ConnectedSpatialAnalyzerEvidence is { } evidence ? ExternalValues.EnumName(evidence) : null;

    internal static string VariantText(ProbeStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.Variant.Kind switch
        {
            VariantKind.OmitArgument when step.Variant.AlsoOmitted.Count > 0 =>
                $"setters {string.Join(", ", step.Variant.OmittedLabels.Select(static label => $"`{label}`"))} skipped",
            VariantKind.OmitArgument => $"setter `{step.Variant.ArgumentLabel}` skipped",
            VariantKind.BlankArgument => $"`{step.Variant.ArgumentLabel}` blank",
            VariantKind.EmptyListArgument => $"`{step.Variant.ArgumentLabel}` empty list",
            VariantKind.RecaseArgumentLabel => $"label `{step.Variant.Replacement}` (exact `{step.Variant.ArgumentLabel}`)",
            VariantKind.ReplaceListEntryItemType => string.Create(CultureInfo.InvariantCulture,
                $"`{step.Variant.ArgumentLabel}` entry {step.Variant.EntryIndex + 1} typed {step.Variant.Replacement}"),
            VariantKind.UnsignedAxisName => $"`{step.Variant.ArgumentLabel}` unsigned axis name",
            VariantKind.SignedAxisName => $"`{step.Variant.ArgumentLabel}` signed axis name",
            VariantKind.ReplaceStepText => string.Equals(step.Command.StepName, step.ShippedCommand.StepName, StringComparison.Ordinal)
                ? "step text (shipped by this target)"
                : "step text (not shipped by this target)",
            _ => step.Kind == ProbeStepKind.Check ? "check" : "shipped"
        };
    }

    internal static string ResultText(ProbePhase phase, ProbeStepRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Classification == StepClassification.Excluded)
        {
            return "Excluded by operator; not sent.";
        }

        if (record.Classification == StepClassification.FixtureMissing)
        {
            return $"Not run: the manifest has no `{record.Step.RequiredFixture}`; not sent and not a pass.";
        }

        if (record.Classification == StepClassification.PrerequisiteNotMet)
        {
            return "Not run: a step it is sent only after did not succeed or did not record what it waits for, or the file an earlier step was to produce was not seen written; not sent and not a pass.";
        }

        var outcome = record.Outcome;
        if (outcome is null)
        {
            return "Not run.";
        }

        var text = new StringBuilder();
        var code = outcome.MpResultCode?.ToString(CultureInfo.InvariantCulture) ?? "?";
        if (record.Classification == StepClassification.Observed && record.Step.ExpectedStall is not null)
        {
            text.Append("Stalled as planned. ");
        }

        if (phase == ProbePhase.PublicApi && outcome.Kind != ProbeOutcomeKind.RefusedByHarness)
        {
            text.Append(CultureInfo.InvariantCulture, $"Public RPC `{outcome.Transport}`; ");
        }

        text.Append(outcome.Kind switch
        {
            ProbeOutcomeKind.Succeeded => $"setters returned true; `ExecuteStep` returned true; `GetMPStepResult` returned true with MP code `{code}`.",
            ProbeOutcomeKind.MpFailed => $"setters returned true; `ExecuteStep` returned true; `GetMPStepResult` returned true with MP code `{code}`.",
            ProbeOutcomeKind.ArgumentRejected => "a setter returned false; `ExecuteStep` was not called.",
            ProbeOutcomeKind.ExecuteStepRejected => "setters returned true; `ExecuteStep` returned false; completion unknown; not replayed.",
            ProbeOutcomeKind.MpResultUnavailable => "`ExecuteStep` returned true; `GetMPStepResult` returned false; completion unknown; not replayed.",
            ProbeOutcomeKind.OutputRetrievalFailed => $"MP code `{code}`, but at least one getter failed.",
            ProbeOutcomeKind.NotStarted => "definitely not started.",
            ProbeOutcomeKind.RefusedByHarness => "refused by the harness before dispatch.",
            _ => "completion unknown; not replayed."
        });
        if (outcome.Outputs.Count > 0)
        {
            text.Append(CultureInfo.InvariantCulture,
                $" Outputs retrieved: {outcome.Outputs.Count(static output => output.Retrieved)} of {outcome.Outputs.Count}.");
        }

        foreach (var (key, value) in outcome.Observations)
        {
            text.Append(CultureInfo.InvariantCulture, $" `{key}` = `{value}`.");
        }

        if (outcome.ExecutionState is { } state && outcome.Kind == ProbeOutcomeKind.Succeeded &&
            !string.Equals(state, Api.MpExecutionState.Succeeded.ToString(), StringComparison.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $" Execution state `{state}`.");
        }

        if (record.Step.MeasuresResponseSize && outcome.Size is { } size)
        {
            text.Append(size switch
            {
                { EncodingRejected: true } => " The worker rejected the result's encoding; its outputs were not delivered and its size is unknown.",
                { ReceivedFrameBytes: { } frame } => string.Create(CultureInfo.InvariantCulture, $" Worker frame {frame} bytes."),
                { PublicMessageBytes: { } message } => string.Create(CultureInfo.InvariantCulture, $" Protobuf message {message} bytes."),
                _ => string.Empty
            });
        }

        if (outcome.DiagnosticCode is not null && outcome.Kind != ProbeOutcomeKind.Succeeded)
        {
            text.Append(CultureInfo.InvariantCulture, $" Diagnostic `{outcome.DiagnosticCode}`.");
        }

        if (outcome.Kind == ProbeOutcomeKind.Indeterminate && outcome.FailureKind is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $" Failure kind `{outcome.FailureKind}`.");
        }

        if (outcome.RecoveryGuidance is { } guidance && outcome.Kind != ProbeOutcomeKind.Succeeded)
        {
            text.Append(CultureInfo.InvariantCulture, $" Recovery guidance `{guidance}`.");
        }

        if (record.Hypotheses.Count > 0)
        {
            var matched = record.Hypotheses.Where(static hypothesis => hypothesis.Matched).Select(static hypothesis => hypothesis.Label).ToList();
            text.Append(matched.Count > 0 ? $" Matches: {string.Join("; ", matched)}." : " No listed hypothesis matched.");
        }

        foreach (var observation in record.OperatorObservations)
        {
            text.Append(CultureInfo.InvariantCulture,
                $" Operator {(observation.Timing == OperatorCheckpoint.Before ? "before dispatch" : "after the result")}: `{observation.Text}`.");
        }

        if (record.Classification == StepClassification.Unexpected)
        {
            text.Append(outcome.CompletionUnknown
                ? " **Completion unknown; the session stopped here (do not replay).**"
                : " **Unexpected for this step; the session stopped here.**");
        }

        return text.ToString();
    }

    public static string VariantName(VariantKind kind) => kind switch
    {
        VariantKind.OmitArgument => "omit-argument",
        VariantKind.BlankArgument => "blank-argument",
        VariantKind.EmptyListArgument => "empty-list-argument",
        VariantKind.RecaseArgumentLabel => "recase-argument-label",
        VariantKind.ReplaceStepText => "replace-step-text",
        VariantKind.ReplaceListEntryItemType => "replace-list-entry-item-type",
        VariantKind.UnsignedAxisName => "unsigned-axis-name",
        VariantKind.SignedAxisName => "signed-axis-name",
        _ => "shipped"
    };

    public static string ClassificationName(StepClassification classification) => classification switch
    {
        StepClassification.Observed => "observed",
        StepClassification.Unexpected => "unexpected",
        StepClassification.Refused => "refused",
        StepClassification.Excluded => "excluded",
        StepClassification.FixtureMissing => "fixture-missing",
        StepClassification.PrerequisiteNotMet => "prerequisite-not-met",
        _ => "not-run"
    };

    public static string DataFileRoleName(ProbeDataFileRole role) => role switch
    {
        ProbeDataFileRole.AbsentBefore => "absent-before",
        ProbeDataFileRole.HarnessWritten => "harness-written",
        _ => "produced-earlier"
    };

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static void WriteNullable(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
        {
            json.WriteNull(name);
        }
        else
        {
            json.WriteString(name, value);
        }
    }

    private static void WriteNullable(Utf8JsonWriter json, string name, int? value)
    {
        if (value is { } number)
        {
            json.WriteNumber(name, number);
        }
        else
        {
            json.WriteNull(name);
        }
    }

    private static void WriteNullable(Utf8JsonWriter json, string name, bool? value)
    {
        if (value is { } flag)
        {
            json.WriteBoolean(name, flag);
        }
        else
        {
            json.WriteNull(name);
        }
    }
}
