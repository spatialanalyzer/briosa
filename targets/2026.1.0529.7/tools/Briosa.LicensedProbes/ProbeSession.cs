using System.Diagnostics.CodeAnalysis;
using Api = global::Briosa;

namespace Briosa.LicensedProbes;

/// <summary>Both signals latch for the run, including transport startup and disposal.</summary>
internal sealed record ProbeStopSignals(LicenseAbortSignal LicenseAbort, OperatorStopSignal OperatorStop)
{
    public static ProbeStopSignals Never => new(LicenseAbortSignal.Never, OperatorStopSignal.Never);

    public bool Raised => LicenseAbort.Raised || OperatorStop.Raised;

    public string Reason => LicenseAbort.Raised ? ProbeSession.LicensePromptStop : ProbeSession.OperatorStopSignalStop;
}

/// <summary>
/// Executes planned steps through exactly one client. Implementations never
/// retry: a step is sent at most once, and an unknown outcome is reported, not
/// replayed. They report diagnostic codes only, never raw exception text.
/// </summary>
internal interface IProbeTransport : IAsyncDisposable
{
    ProbePhase Phase { get; }

    /// <summary>
    /// Verifies identity and readiness. Throws <see cref="ProbeRefusedException"/> to refuse. The
    /// transport consults <paramref name="signals"/> before it starts, sends or terminates
    /// anything, including in disposal, for the rest of the run.
    /// </summary>
    Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken);

    /// <summary>
    /// Sends one step once. Transport failures become an indeterminate outcome.
    /// After an outcome whose completion is unknown the session sends no further
    /// step. Probe 61 abandons the worker without intervening in a pending call.
    /// </summary>
    Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken);

    /// <summary>
    /// A stop was signalled. From now on the transport sends nothing, not even a
    /// graceful stop, and terminates nothing. Disposal then only releases the harness's own handles.
    /// </summary>
    void Abandon();
}

/// <summary>
/// The operator at the SpatialAnalyzer desktop. It reports each step as it is
/// dispatched and completed, and it answers checkpoints. Progress carries step
/// identifiers, outcome kinds, and MP codes only, never values.
/// </summary>
internal interface IOperatorConsole
{
    void Dispatching(ProbeStep step, int ordinal, int count);

    void Completed(ProbeStep step, int ordinal, int count, ProbeOutcome outcome, long elapsedMilliseconds);

    /// <summary>
    /// Waits for the operator's observation at one checkpoint. Returns null when
    /// the operator did not answer in time or the session was cancelled.
    /// </summary>
    Task<string?> CheckpointAsync(ProbeStep step, OperatorCheckpoint timing, CancellationToken cancellationToken);

    /// <summary>
    /// The operator's license-abort signal (#402), raised by the signal file or by a checkpoint
    /// answer. Distinct from Ctrl+C, which cancels and lets the run clean up: from the harness's
    /// next check of it, nothing more is sent, started or terminated, not even a graceful stop.
    /// </summary>
    LicenseAbortSignal LicenseAbort { get; }

    /// <summary>
    /// The operator's stop signal (session 6, #573), raised by its signal file when SpatialAnalyzer
    /// shows an unexpected non-license prompt or dialog, or a step hangs. The session looks for it
    /// before and after each step and while a step is pending; from the check that sees it, nothing
    /// more is sent, started or terminated, and no step is sent again.
    /// </summary>
    OperatorStopSignal OperatorStop { get; }
}

/// <summary>A refusal before any planned step, with any identity observed during startup.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors",
    Justification = "The refusal carries a stable diagnostic code and never wraps vendor exceptions.")]
internal sealed class ProbeRefusedException(string diagnosticCode, SessionIdentity? identity = null) : Exception(diagnosticCode)
{
    public string DiagnosticCode { get; } = SafeCode.OrNull(diagnosticCode) ?? "probe-refused";

    public SessionIdentity? Identity { get; } = identity;
}

/// <summary>Non-sensitive identity facts recorded with a session.</summary>
internal sealed record SessionIdentity
{
    public string? ServerVersion { get; init; }

    public string? ServerSourceRevision { get; init; }

    public string? ActivatedSdkVersion { get; init; }

    public string? ActivatedSdkEvidence { get; init; }

    public Api.RuntimeIdentityEvidenceSource? ConnectedSpatialAnalyzerEvidence { get; init; }

    public string? ConnectedSpatialAnalyzerRuntimeVersion { get; init; }

    public string? ConnectedSpatialAnalyzerAttestedVersion { get; init; }

    public string? ConnectedSpatialAnalyzerAttestationReference { get; init; }

    public string? ActivatedSdkAttestationReference { get; init; }

    public string? HarnessRevision { get; init; }

    public static SessionIdentity None { get; } = new();
}

internal enum StepClassification
{
    NotRun,
    Observed,
    Unexpected,
    Refused,

    // Removed from the plan by an operator --exclude-probe; never sent. Distinct
    // from NotRun, which is a planned step that a stop or refusal prevented.
    Excluded,

    // Its manual fixture is missing from the manifest (#402); never sent. It is not
    // run, and never a pass.
    FixtureMissing,

    // Session 6 (#573): a step it is sent only after did not succeed or was not sent, or the
    // file an earlier step was to produce is absent; never sent. It is not run, and never a pass.
    PrerequisiteNotMet
}

internal sealed record HypothesisResult(string Label, string ObservationKey, string ExpectedValue, bool Matched);

/// <summary>What the operator reported at one checkpoint, already validated as value-free text.</summary>
internal sealed record OperatorObservation(OperatorCheckpoint Timing, string Text);

internal sealed record ProbeStepRecord(
    ProbeStep Step,
    ProbeOutcome? Outcome,
    StepClassification Classification,
    IReadOnlyList<HypothesisResult> Hypotheses,
    bool? RequirementSatisfied)
{
    public IReadOnlyList<OperatorObservation> OperatorObservations { get; init; } = [];

    // From dispatch to the transport's answer, by the session clock. Null when not sent.
    public long? ElapsedMilliseconds { get; init; }
}

internal sealed record ProbeSessionRecord(
    ProbePhase Phase,
    bool DryRun,
    bool PlaceholderFixtures,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    SessionIdentity Identity,
    IReadOnlyList<ProbeStepRecord> Steps,
    string? StoppedAt,
    string? StopReason)
{
    /// <summary>Probe numbers the operator excluded, ascending. Their steps are recorded as excluded.</summary>
    public IReadOnlyList<int> ExcludedProbes { get; init; } = [];

    /// <summary>The interaction-mode settings when the plan changes SA's interaction mode; otherwise null.</summary>
    public InteractionModeSettings? InteractionMode { get; init; }

    /// <summary>Probe numbers the operator selected with --probe, ascending; empty for the default plan.</summary>
    public IReadOnlyList<int> SelectedProbes { get; init; } = [];

    /// <summary>The server interaction-mode setting the public plan needed (#313); null in the worker phase.</summary>
    public string? ServerInteractionModeSetting { get; init; }

    /// <summary>
    /// The stop reason a license prompt took precedence over (#402), for example a cancellation
    /// or an unknown outcome that was still being cleaned up when the signal was raised.
    /// </summary>
    public string? SupersededStopReason { get; init; }

    /// <summary>
    /// The standalone scratch jobs require all steps and both confirmations
    /// for each one. Earlier plans may include unexecuted steps.
    /// </summary>
    public bool Completed => StopReason is null && !DryRun && (SelectedProbes is [60 or 61]
        ? Steps.Count == (SelectedProbes[0] == 60 ? 9 : 15) && Steps.All(static step => step is
        {
            Classification: StepClassification.Observed,
            Outcome: not null,
            RequirementSatisfied: true,
            OperatorObservations:
            [
            { Timing: OperatorCheckpoint.Before, Text: OperatorObservationText.None },
            { Timing: OperatorCheckpoint.After, Text: OperatorObservationText.None }
            ]
        })
        : Steps.All(static step => step.Classification is StepClassification.Observed or StepClassification.Excluded or
            StepClassification.FixtureMissing or StepClassification.PrerequisiteNotMet));

    /// <summary>The manifest keys whose absence kept steps from running, in step order.</summary>
    public IReadOnlyList<string> MissingFixtures =>
        [.. Steps.Where(static step => step.Classification == StepClassification.FixtureMissing)
            .Select(static step => step.Step.RequiredFixture!).Distinct(StringComparer.Ordinal)];

    /// <summary>The run ended, as planned, in its stall step's stall: that step's completion is unknown.</summary>
    public bool EndedInPlannedStall => Steps.LastOrDefault(static step =>
        step.Classification is not (StepClassification.Excluded or StepClassification.FixtureMissing or
            StepClassification.PrerequisiteNotMet)) is
    {
        Classification: StepClassification.Observed, Step.ExpectedStall: not null
    };
}

/// <summary>
/// Runs a plan, stopping at the first unexpected disposition. An outcome whose
/// completion is unknown is never accepted, except the planned stall of a stall step,
/// which is always the plan's last step; nothing is ever sent after such an outcome,
/// and it is never replayed.
/// </summary>
internal static class ProbeSession
{
    public const string UnknownOutcomeStop = "outcome-unknown-do-not-replay";
    public const string UnexpectedDispositionStop = "unexpected-disposition";
    public const string RequirementStop = "requirement-not-satisfied";
    public const string DestructiveRefusalStop = "destructive-target-not-created-by-harness";
    public const string CheckpointStop = "operator-checkpoint-not-confirmed";

    // The operator answered license-prompt-abort: a license prompt is open, and nothing more
    // is sent (#402). The prompt is never copied or dismissed by the run.
    public const string LicensePromptStop = "license-prompt-operator-abort";

    // Probe 40: the harness could not prepare the JSON file a step names, so the step was not sent.
    public const string JsonFileStop = "json-file-not-prepared";

    // Probes 54 and 55: the harness could not prepare the frame-set file a step names, so the
    // step was not sent.
    public const string DataFileStop = "data-file-not-prepared";

    // Probe 53: the operator's answer after a control step did not hold the detail the step
    // requires (the highlights it must have made visible), so nothing later is sent.
    public const string OperatorDetailStop = "operator-observation-not-as-required";

    // Session 6: the operator created the stop signal. Nothing more is sent, started or
    // terminated, and no step is sent again. The reason the run would otherwise have stopped
    // for, if any, is kept as superseded.
    public const string OperatorStopSignalStop = "operator-stop-signal";

    // Session 6: the step was pending when the operator's stop signal was seen and did not
    // return within the signal's bounded wait. It may have run: its completion is unknown.
    public const string OperatorStopPendingCode = "operator-stop-while-pending";
    public const string LicensePromptPendingCode = "license-prompt-while-pending";

    // Probes 54 and 55: the file an earlier export step wrote is not the file that step's
    // observation saw (it appeared, changed, shrank, grew or went away since), so the import that
    // names it is not sent and the run stops.
    public const string DataFileChangedStop = "data-file-changed-since-produced";

    /// <summary>Records the plan without starting any transport.</summary>
    public static ProbeSessionRecord DryRun(ProbePlan plan, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow();
        return Describe(new ProbeSessionRecord(plan.Phase, DryRun: true, plan.PlaceholderFixtures, now, now, SessionIdentity.None,
            [.. plan.CatalogSteps.Select(step => Unsent(plan, step))], StoppedAt: null, StopReason: null), plan);
    }

    public static async Task<ProbeSessionRecord> RunAsync(
        ProbePlan plan,
        IProbeTransport transport,
        TimeProvider clock,
        SessionIdentity operatorIdentity,
        IOperatorConsole console,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(operatorIdentity);
        ArgumentNullException.ThrowIfNull(console);
        if (transport.Phase != plan.Phase)
        {
            throw new InvalidOperationException("The transport serves a different phase than the plan.");
        }

        var started = clock.GetUtcNow();
        var records = new List<ProbeStepRecord>(plan.CatalogSteps.Count);
        var licenseAbort = console.LicenseAbort;
        var operatorStop = console.OperatorStop;
        var signals = new ProbeStopSignals(licenseAbort, operatorStop);

        // A license prompt already signalled: the transport is never started.
        if (licenseAbort.Raised)
        {
            transport.Abandon();
            records.AddRange(plan.CatalogSteps.Select(step => Unsent(plan, step)));
            return Describe(new ProbeSessionRecord(plan.Phase, DryRun: false, plan.PlaceholderFixtures, started, clock.GetUtcNow(),
                operatorIdentity, records, StoppedAt: null, LicensePromptStop), plan);
        }

        // The operator's stop already signalled: the transport is never started either.
        if (operatorStop.Raised)
        {
            transport.Abandon();
            records.AddRange(plan.CatalogSteps.Select(step => Unsent(plan, step)));
            return Describe(new ProbeSessionRecord(plan.Phase, DryRun: false, plan.PlaceholderFixtures, started, clock.GetUtcNow(),
                operatorIdentity, records, StoppedAt: null, OperatorStopSignalStop), plan);
        }

        ProbeSessionRecord Finish(ProbeSessionRecord record)
        {
            // A failed control can leave a healthy worker. Once this standalone
            // run has stopped, disposal must not send it a graceful Stop.
            if (record.StopReason is not null && plan.Phase == ProbePhase.Worker && plan.SelectedProbes is [59 or 61])
                transport.Abandon();

            return WithLicensePrecedence(WithOperatorStop(Describe(record, plan), operatorStop, transport), licenseAbort, transport);
        }

        SessionIdentity identity;
        try
        {
            identity = Merge(await StartAsync(transport, plan, signals, cancellationToken).ConfigureAwait(false), operatorIdentity);
        }
        catch (ProbeRefusedException refusal)
        {
            records.AddRange(plan.CatalogSteps.Select(step => Unsent(plan, step)));
            return Finish(new ProbeSessionRecord(plan.Phase, DryRun: false, plan.PlaceholderFixtures, started,
                clock.GetUtcNow(), Merge(refusal.Identity ?? SessionIdentity.None, operatorIdentity),
                records, StoppedAt: null, refusal.DiagnosticCode));
        }

        var startingFrame = plan.Steps.Any(static step => step.Probe == ProbeCatalog.FramePointProbe) ? new StartingFrame() : null;
        var unsignedRadial = plan.Steps.Any(static step => step.Probe == ProbeCatalog.UnsignedRadialProbe) ? new UnsignedRadialRun() : null;
        var history = new Dictionary<string, ProbeOutcome>(StringComparer.Ordinal);
        var created = new HashSet<string>(StringComparer.Ordinal);
        string? stoppedAt = null;
        string? stopReason = null;
        string? stalledAt = null;
        var ordinal = 0;

        // The operator's stop signal, looked for before a step is sent: the step is refused, it
        // and every later step are never sent, and the transport sends and terminates nothing more.
        bool StoppedByOperator(ProbeStep step, IReadOnlyList<OperatorObservation> observations)
        {
            if (!operatorStop.Raised)
            {
                return false;
            }

            transport.Abandon();
            records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(OperatorStopSignalStop), StepClassification.Refused, [], null)
            {
                OperatorObservations = observations
            });
            (stoppedAt, stopReason) = (step.Id, OperatorStopSignalStop);
            return true;
        }

        async Task<(ProbeOutcome Outcome, long Elapsed, bool InvalidInput)?> DispatchAsync(
            ProbeStep step, IReadOnlyList<OperatorObservation> operatorObservations)
        {
            // Probes 54 and 55: the frame-set file is prepared right before the step. A file an
            // earlier step was to produce and did not is a prerequisite that was not met: the step
            // is never sent and the run goes on. A file the harness cannot prepare stops the run.
            using var verifiedInput = ProbeDataFile.Prepare(step.DataFile, out var preparation);
            if (preparation == ProbeDataFilePreparation.NotProduced)
            {
                ordinal--;
                records.Add(PrerequisiteNotMet(step) with { OperatorObservations = operatorObservations });
                return null;
            }

            if (preparation != ProbeDataFilePreparation.Ready)
            {
                // A file that is no longer what its export's observation saw, or one the
                // harness could not prepare: the step is not sent and the run stops.
                var reason = preparation == ProbeDataFilePreparation.ChangedSinceProduced ? DataFileChangedStop : DataFileStop;
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(reason), StepClassification.Refused, [], null)
                {
                    OperatorObservations = operatorObservations
                });
                (stoppedAt, stopReason) = (step.Id, reason);
                return null;
            }

            // Only the explicitly planned public restore uses a returned reference. Keep the
            // original step in all records, and never dispatch the plan's structural example.
            var sending = startingFrame is null ? step : startingFrame.ForDispatch(step);
            if (sending is null)
            {
                const string refusal = "starting-frame-unverified";
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(refusal), StepClassification.Refused, [], null));
                (stoppedAt, stopReason) = (step.Id, refusal);
                return null;
            }

            // The last look for the operator's stop signal before the step is sent.
            if (StoppedByOperator(step, operatorObservations))
            {
                return null;
            }

            console.Dispatching(step, ordinal, plan.Steps.Count);
            var dispatched = clock.GetUtcNow();
            var outcome = await ExecuteAsync(transport, sending, signals, verifiedInput, cancellationToken).ConfigureAwait(false);
            var elapsed = (long)(clock.GetUtcNow() - dispatched).TotalMilliseconds;
            if (step.Probe is ProbeCatalog.FramePointProbe or ProbeCatalog.RadialProbe)
            {
                outcome = AxisEvidence.Observe(step, outcome);
            }

            if (unsignedRadial is not null)
            {
                outcome = unsignedRadial.Observe(step, outcome);
            }

            if (step.Probe is ProbeCatalog.AssociatedDataReadProbe or ProbeCatalog.SingleObjectSelectProbe or
                ProbeCatalog.AssociatedDataPartialReadProbe)
            {
                // These runs record getter categories, or the two match flags of a selection,
                // without the size of the returned data.
                outcome = outcome with { Size = null };
            }

            if (step.JsonFile is { } observedFile)
            {
                outcome = outcome with { Observations = WithFileFlags(outcome.Observations, observedFile.Observe()) };
            }

            // The file is attributed to the step only when the step succeeded with MP code 2.
            if (step.DataFile is { } observedDataFile)
            {
                outcome = outcome with
                {
                    Observations = WithFileFlags(outcome.Observations, observedDataFile.Observe(SucceededWithCodeTwo(outcome)))
                };
            }

            var invalidInput = verifiedInput is not null && outcome.Fact("data_file_created_or_changed") != "false";
            return (outcome, elapsed, invalidInput);
        }

        foreach (var step in plan.CatalogSteps)
        {
            // An operator-excluded step, or one whose manual fixture is missing, is recorded
            // in its catalog position and never sent.
            if (plan.IsExcluded(step) || plan.IsFixtureMissing(step))
            {
                records.Add(Unsent(plan, step));
                continue;
            }

            // Defence in depth: validation makes a stall step the plan's last step, and
            // nothing is ever sent after an outcome whose completion is unknown.
            if (stopReason is null && stalledAt is not null)
            {
                (stoppedAt, stopReason) = (stalledAt, UnknownOutcomeStop);
            }

            if (stopReason is not null)
            {
                records.Add(NotRun(step));
                continue;
            }

            // A license prompt signalled between checkpoints: this step and every later one is
            // never sent.
            if (licenseAbort.Raised)
            {
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(LicensePromptStop), StepClassification.Refused, [], null));
                (stoppedAt, stopReason) = (step.Id, LicensePromptStop);
                continue;
            }

            if (StoppedByOperator(step, []))
            {
                continue;
            }

            // Session 6: a step sent only after other steps succeeded. When one of them did not
            // succeed in this run, or was not sent, this step is never sent and the run goes on.
            // The same holds for a step sent only after an earlier step observed a given value.
            if (step.OnlyAfterSuccessOf.Any(id => !history.TryGetValue(id, out var earlier) || earlier.Kind != ProbeOutcomeKind.Succeeded) ||
                step.OnlyAfterObservation.Any(needed => !history.TryGetValue(needed.StepId, out var earlier) ||
                    !string.Equals(earlier.Fact(needed.Key), needed.Value, StringComparison.Ordinal)))
            {
                records.Add(PrerequisiteNotMet(step));
                // No branch is optional in the unsigned radial experiment. Missing
                // the evidence for one axis rules out all later trials.
                if (unsignedRadial is not null)
                    (stoppedAt, stopReason) = (step.Id, RequirementStop);
                continue;
            }

            ordinal++;

            // Defence in depth: the plan already proves this, and the session
            // re-checks that the disposable target was actually created now.
            if (step.DestructiveTarget is not null && !created.Contains(step.DestructiveTarget))
            {
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused("destructive-target-not-created"),
                    StepClassification.Refused, [], null));
                (stoppedAt, stopReason) = (step.Id, DestructiveRefusalStop);
                continue;
            }

            // The step is sent only after the operator confirms SA's screen.
            var operatorObservations = new List<OperatorObservation>();
            if (step.Checkpoints.HasFlag(OperatorCheckpoint.Before))
            {
                var before = await console.CheckpointAsync(step, OperatorCheckpoint.Before, cancellationToken).ConfigureAwait(false);
                if (before is null && StoppedByOperator(step, []))
                {
                    continue;
                }

                if (before is null || OperatorObservationText.IsLicensePromptAbort(before) ||
                    (step.ChecksScratchJob && before != OperatorObservationText.None))
                {
                    var license = OperatorObservationText.IsLicensePromptAbort(before);
                    if (license)
                    {
                        licenseAbort.Raise();
                    }

                    records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(license ? LicensePromptStop : "operator-checkpoint-not-confirmed"),
                        StepClassification.Refused, [], null)
                    {
                        OperatorObservations = license ? [new OperatorObservation(OperatorCheckpoint.Before, before!)] : []
                    });
                    (stoppedAt, stopReason) = (step.Id, license ? LicensePromptStop : CheckpointStop);
                    continue;
                }

                operatorObservations.Add(new OperatorObservation(OperatorCheckpoint.Before, before));
            }

            if (licenseAbort.Raised)
            {
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(LicensePromptStop), StepClassification.Refused, [], null)
                {
                    OperatorObservations = operatorObservations
                });
                (stoppedAt, stopReason) = (step.Id, LicensePromptStop);
                continue;
            }

            if (StoppedByOperator(step, operatorObservations))
            {
                continue;
            }

            // Probe 40: the JSON file is prepared right before the step; if it cannot be, the
            // step is never sent.
            if (step.JsonFile is { } jsonFile && !jsonFile.TryPrepare())
            {
                records.Add(new ProbeStepRecord(step, ProbeOutcome.Refused(JsonFileStop), StepClassification.Refused, [], null)
                {
                    OperatorObservations = operatorObservations
                });
                (stoppedAt, stopReason) = (step.Id, JsonFileStop);
                continue;
            }

            var dispatched = await DispatchAsync(step, operatorObservations).ConfigureAwait(false);
            if (dispatched is null)
            {
                continue;
            }

            var (outcome, elapsed, invalidInput) = dispatched.Value;
            // Compare both collection counts in memory. The operator and the
            // record need only the outcome and the decision for each guard.
            history[step.Id] = outcome;
            var privateCount = step.ChecksScratchJob && step.Phase == ProbePhase.PublicApi &&
                step.Request is Api.GetNumberOfCollectionsRequest;
            var reported = privateCount ? outcome with { Observations = ProbeOutcome.EmptyObservations, Size = null } : outcome;
            console.Completed(step, ordinal, plan.Steps.Count, reported, elapsed);

            // A stall step accepts only the stall it plans to end in (#313); every other
            // step accepts only its determinate outcomes.
            var stalled = step.ExpectedStall?.Matches(outcome) == true;
            var accepted = !invalidInput && (stalled || step.Acceptable.Accepts(outcome));
            bool? requirement = step.Requirement is null || !accepted ? null : step.Requirement.IsSatisfied(history, outcome);

            outcome = reported;
            // A failed scratch-job control or unknown outcome stops immediately.
            // Other plans can ask for observations even after a failed call.
            // A license prompt signalled while the step ran: its own result stands, and no
            // checkpoint or later step follows.
            // The operator's stop signalled while the step was pending or right after it: the
            // step's own result stands too, and no checkpoint or later step follows.
            var unanswered = false;
            var detailMissing = false;
            var licensePrompt = licenseAbort.Raised;
            var stopped = operatorStop.Raised;
            if (!licensePrompt && !stopped && step.Checkpoints.HasFlag(OperatorCheckpoint.After) &&
                (!step.ChecksScratchJob || (accepted && requirement == true)))
            {
                var after = await console.CheckpointAsync(step, OperatorCheckpoint.After, cancellationToken).ConfigureAwait(false);
                if (after is null || (step.ChecksScratchJob &&
                    after is not (OperatorObservationText.None or OperatorObservationText.LicensePromptAbort)))
                {
                    // The stop signal ends a waiting checkpoint without an answer.
                    stopped = operatorStop.Raised;
                    unanswered = !stopped;
                }
                else
                {
                    operatorObservations.Add(new OperatorObservation(OperatorCheckpoint.After, after));
                    licensePrompt = OperatorObservationText.IsLicensePromptAbort(after);

                    // Probe 53: a control step whose visible effect the operator did not report.
                    detailMissing = !licensePrompt && step.RequiredOperatorDetail is { } detail &&
                        !OperatorObservationText.HasDetail(after, detail);

                    // Probe 53: no getter reads highlight state, so the count the operator reports
                    // joins the step's observations, where the step's hypotheses can name it.
                    if (!licensePrompt && ProbeCatalog.AsksHighlightCount(step) &&
                        OperatorObservationText.HighlightCountOf(after) is { } shown)
                    {
                        outcome = outcome with
                        {
                            Observations = WithFileFlags(outcome.Observations, Observations.Of((OperatorObservationText.HighlightCountKey, shown)))
                        };
                        history[step.Id] = outcome;
                    }
                }

                if (licensePrompt)
                {
                    licenseAbort.Raise();
                }
            }

            if (stopped)
            {
                transport.Abandon();
            }

            // Session 6: flags worked out from this step's outcome and earlier steps' outcomes,
            // after the operator's answer, if any, joined the observations.
            if (step.Derives is { } derives)
            {
                outcome = outcome with { Observations = WithFileFlags(outcome.Observations, derives(history, outcome)) };
                history[step.Id] = outcome;
            }

            // An inconclusive comparison with the fixture evaluates none of the step's hypotheses.
            List<HypothesisResult> hypotheses = invalidInput || Observations.IsInconclusive(outcome.Observations) ? [] : step.Hypotheses
                .Select(hypothesis => new HypothesisResult(hypothesis.Label, hypothesis.ObservationKey, hypothesis.ExpectedValue,
                    string.Equals(outcome.Fact(hypothesis.ObservationKey), hypothesis.ExpectedValue, StringComparison.Ordinal)))
                .ToList();

            if (accepted && requirement != false)
            {
                records.Add(new ProbeStepRecord(step, outcome, StepClassification.Observed, hypotheses, requirement)
                {
                    OperatorObservations = operatorObservations,
                    ElapsedMilliseconds = elapsed
                });
                if (step.CreatesFixture is not null && outcome.Kind == ProbeOutcomeKind.Succeeded)
                {
                    created.Add(step.CreatesFixture);
                }

                // The step's own result stands; nothing later is sent without the operator. Its
                // ordinary stop, if any, comes first; a license prompt then takes precedence once,
                // at the end of the run, and keeps that reason as superseded.
                if (unanswered)
                {
                    (stoppedAt, stopReason) = (step.Id, CheckpointStop);
                }
                else if (stalled)
                {
                    stalledAt = step.Id;
                }
                else if (detailMissing)
                {
                    (stoppedAt, stopReason) = (step.Id, OperatorDetailStop);
                }

                if (licensePrompt && stopReason is null)
                {
                    (stoppedAt, stopReason) = (step.Id, LicensePromptStop);
                }

                if (stopped && stopReason is null)
                {
                    (stoppedAt, stopReason) = (step.Id, OperatorStopSignalStop);
                }

                continue;
            }

            records.Add(new ProbeStepRecord(step, outcome, StepClassification.Unexpected, hypotheses, requirement)
            {
                OperatorObservations = operatorObservations,
                ElapsedMilliseconds = elapsed
            });
            stoppedAt = step.Id;
            // ExecuteStep false, a missing MP result, or any other unknown completion:
            // the step is never replayed and no later step runs.
            // A license prompt signalled during the step takes precedence once, at the end of the
            // run, and keeps this reason as superseded.
            stopReason = outcome.CompletionUnknown
                ? UnknownOutcomeStop
                : invalidInput ? DataFileChangedStop
                : accepted ? RequirementStop : UnexpectedDispositionStop;
        }

        return Finish(new ProbeSessionRecord(plan.Phase, DryRun: false, plan.PlaceholderFixtures, started,
            clock.GetUtcNow(), identity, records, stoppedAt, stopReason));
    }

    // Poll both stop signals during startup as well as during each step.
    // On either signal, abandon the transport and allow only the bounded wait.
    // Keep a start that completes in time. In either case no step may follow.
    private static async Task<SessionIdentity> StartAsync(
        IProbeTransport transport, ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken)
    {
        var operatorStop = signals.OperatorStop;
        var pending = transport.StartAsync(plan, signals, cancellationToken);
        using var waiting = new CancellationTokenSource();
        try
        {
            while (!pending.IsCompleted && !signals.Raised)
            {
                await Task.WhenAny(pending, Task.Delay(operatorStop.PollInterval, waiting.Token)).ConfigureAwait(false);
            }

            if (pending.IsCompleted)
            {
                return await pending.ConfigureAwait(false);
            }

            transport.Abandon();
            await Task.WhenAny(pending, Task.Delay(operatorStop.PendingWait, waiting.Token)).ConfigureAwait(false);
            if (!pending.IsCompleted)
            {
                // The start is left behind, never awaited again; a later failure of it is observed here.
                _ = pending.ContinueWith(static left => _ = left.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw new ProbeRefusedException(signals.Reason);
            }

            return await pending.ConfigureAwait(false);
        }
        finally
        {
            await waiting.CancelAsync().ConfigureAwait(false);
        }
    }

    // Send one step once. On either signal the transport sends and terminates
    // nothing more. Keep the outcome if it arrives during the bounded wait.
    // Otherwise record unknown completion and never send the step again.
    private static async Task<ProbeOutcome> ExecuteAsync(
        IProbeTransport transport, ProbeStep step, ProbeStopSignals signals, VerifiedProbeInput? verifiedInput, CancellationToken cancellationToken)
    {
        var operatorStop = signals.OperatorStop;
        var pending = transport.ExecuteAsync(step, cancellationToken);
        using var waiting = new CancellationTokenSource();
        try
        {
            while (!pending.IsCompleted && !signals.Raised)
            {
                await Task.WhenAny(pending, Task.Delay(operatorStop.PollInterval, waiting.Token)).ConfigureAwait(false);
            }

            if (pending.IsCompleted)
            {
                return await pending.ConfigureAwait(false);
            }

            transport.Abandon();
            await Task.WhenAny(pending, Task.Delay(operatorStop.PendingWait, waiting.Token)).ConfigureAwait(false);
            if (pending.IsCompleted)
            {
                return await pending.ConfigureAwait(false);
            }

            verifiedInput?.KeepUntilSettled(pending);
            // The step is left behind, never awaited again; a later failure of it is observed here.
            _ = pending.ContinueWith(static left => _ = left.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return ProbeOutcome.Unknown("harness", signals.LicenseAbort.Raised ? LicensePromptPendingCode : OperatorStopPendingCode);
        }
        finally
        {
            await waiting.CancelAsync().ConfigureAwait(false);
        }
    }

    private static bool SucceededWithCodeTwo(ProbeOutcome outcome) => outcome is { Kind: ProbeOutcomeKind.Succeeded, MpResultCode: 2 };

    /// <summary>
    /// The operator's stop signal, seen at any check of the run, is the run's stop reason, and
    /// the transport sends and terminates nothing more, including on disposal. The reason it took
    /// precedence over, for example the unknown outcome of the step that was pending, is kept.
    /// </summary>
    internal static ProbeSessionRecord WithOperatorStop(ProbeSessionRecord record, OperatorStopSignal operatorStop, IProbeTransport? transport)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(operatorStop);
        if (!operatorStop.Raised || record.StopReason == LicensePromptStop)
        {
            return record;
        }

        transport?.Abandon();
        return record.StopReason == OperatorStopSignalStop
            ? record
            : record with { StopReason = OperatorStopSignalStop, SupersededStopReason = record.StopReason };
    }

    /// <summary>
    /// A license prompt signalled at any time during the run, including while a stop or a
    /// cancellation was being handled, is the run's stop reason, and the transport sends nothing
    /// more, including on disposal. The reason it took precedence over is kept.
    /// </summary>
    internal static ProbeSessionRecord WithLicensePrecedence(ProbeSessionRecord record, LicenseAbortSignal licenseAbort, IProbeTransport? transport)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(licenseAbort);
        if (!licenseAbort.Raised && record.StopReason != LicensePromptStop)
        {
            return record;
        }

        licenseAbort.Raise();
        transport?.Abandon();
        return record.StopReason == LicensePromptStop
            ? record
            : record with { StopReason = LicensePromptStop, SupersededStopReason = record.StopReason };
    }

    // The plan-level facts every record states, whether or not anything ran.
    private static ProbeSessionRecord Describe(ProbeSessionRecord record, ProbePlan plan) => record with
    {
        ExcludedProbes = plan.ExcludedProbes,
        SelectedProbes = plan.SelectedProbes,
        InteractionMode = plan.SetsInteractionMode ? plan.InteractionMode : null,
        ServerInteractionModeSetting = plan.Phase == ProbePhase.PublicApi ? plan.ServerInteractionModeSetting : null
    };

    private static SortedDictionary<string, string> WithFileFlags(
        IReadOnlyDictionary<string, string> observations, IReadOnlyDictionary<string, string> flags)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in observations.Concat(flags))
        {
            merged[key] = value;
        }

        return merged;
    }

    private static ProbeStepRecord NotRun(ProbeStep step) => new(step, null, StepClassification.NotRun, [], null);

    private static ProbeStepRecord Excluded(ProbeStep step) => new(step, null, StepClassification.Excluded, [], null);

    private static ProbeStepRecord FixtureMissing(ProbeStep step) => new(step, null, StepClassification.FixtureMissing, [], null);

    private static ProbeStepRecord PrerequisiteNotMet(ProbeStep step) => new(step, null, StepClassification.PrerequisiteNotMet, [], null);

    // A step that is never sent by design, or else not run yet.
    private static ProbeStepRecord Unsent(ProbePlan plan, ProbeStep step) =>
        plan.IsExcluded(step) ? Excluded(step) : plan.IsFixtureMissing(step) ? FixtureMissing(step) : NotRun(step);

    private static SessionIdentity Merge(SessionIdentity runtime, SessionIdentity operatorIdentity) => runtime with
    {
        ConnectedSpatialAnalyzerAttestedVersion = operatorIdentity.ConnectedSpatialAnalyzerAttestedVersion,
        ConnectedSpatialAnalyzerAttestationReference = operatorIdentity.ConnectedSpatialAnalyzerAttestationReference,
        ActivatedSdkAttestationReference = operatorIdentity.ActivatedSdkAttestationReference,
        HarnessRevision = operatorIdentity.HarnessRevision
    };
}
