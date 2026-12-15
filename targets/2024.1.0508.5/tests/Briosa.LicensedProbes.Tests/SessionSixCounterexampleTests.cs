using System.Globalization;
using Briosa.Worker.Control;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

// Licensed session 6 (#573): counterexamples. Each test gives the harness a pretend
// SpatialAnalyzer, or an operator, that an honest record must tell apart from the one a
// conclusion would need: a step that is still pending when the operator asks to stop, a skipped
// list setter that reuses the last list, a clear that failed, a file that only looks written,
// frames that are not the known frames, and angles that only look like a complement. Nothing in
// this file is an observation of SpatialAnalyzer. This file is identical on both targets.
public sealed class SessionSixCounterexampleTests
{
    private const string StopSignalFile = "operator-stop.signal";
    private const string StopReason = "operator-stop-signal";
    private const string ChangedFileStop = "data-file-changed-since-produced";

    private static readonly FixedClock Clock = new();

    private static readonly string[] HighlightKinds = ["objects", "relationships"];

    private static ProbePlan Select(ProbePhase phase, params int[] probes) =>
        ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, probes);

    private static ProbeStep Step(ProbePlan plan, string id) => plan.CatalogSteps.Single(step => step.Id == id);

    private static ProbeStepRecord Of(ProbeSessionRecord record, string id) => record.Steps.Single(step => step.Step.Id == id);

    private static string? Observed(ProbeSessionRecord record, string id, string key) =>
        Of(record, id).Outcome is { } outcome && outcome.Observations.TryGetValue(key, out var value) ? value : null;

    private static List<string> MatchedLabels(ProbeSessionRecord record, string id) =>
        [.. Of(record, id).Hypotheses.Where(static hypothesis => hypothesis.Matched).Select(static hypothesis => hypothesis.Label)];

    private static void RemoveFileAreas(ProbePlan plan)
    {
        foreach (var directory in plan.CatalogSteps.Select(static step => step.DataFile?.Area.DirectoryPath).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task<(ProbeSessionRecord Record, FakeTransport Transport)> Run(
        ProbePlan plan, Func<ProbeStep, ProbeOutcome> respond, Func<ProbeStep, OperatorCheckpoint, string?>? answer = null)
    {
        var transport = new FakeTransport(plan.Phase, respond);
        try
        {
            var record = await ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), new FakeOperator(answer), CancellationToken.None);
            return (record, transport);
        }
        finally
        {
            RemoveFileAreas(plan);
        }
    }

    // The operator's stop signal

    // A transport whose chosen step, or whose start, stays pending until the test completes it.
    private sealed class PendingTransport(ProbePhase phase, string pendingId) : IProbeTransport
    {
        public TaskCompletionSource<ProbeOutcome> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Dispatched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // When set, the start stays pending until the test completes it.
        public TaskCompletionSource<SessionIdentity>? Start { get; init; }

        public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Executed { get; } = [];

        public bool Started { get; private set; }

        public bool Abandoned { get; private set; }

        public ProbePhase Phase { get; } = phase;

        public Task<SessionIdentity> StartAsync(ProbePlan plan, ProbeStopSignals signals, CancellationToken cancellationToken)
        {
            Started = true;
            StartEntered.TrySetResult();
            return Start?.Task ?? Task.FromResult(new SessionIdentity());
        }

        public Task<ProbeOutcome> ExecuteAsync(ProbeStep step, CancellationToken cancellationToken)
        {
            Executed.Add(step.Id);
            if (step.Id != pendingId)
            {
                return Task.FromResult(TestSupport.Succeeding(step));
            }

            Dispatched.TrySetResult();
            return Pending.Task;
        }

        public void Abandon() => Abandoned = true;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static FileOperatorConsole FileConsole(DirectoryInfo root, TimeSpan timeout) => new(
        Path.Combine(root.FullName, FileOperatorConsole.DirectoryName), TextWriter.Null, timeout, TimeProvider.System, TimeSpan.FromMilliseconds(10));

    private static void SignalStop(DirectoryInfo root) =>
        File.WriteAllText(Path.Combine(root.FullName, FileOperatorConsole.DirectoryName, StopSignalFile), string.Empty);

    // The one request file, once the console has closed it: until then it cannot be opened alone.
    private static async Task<string> ReadRequest(DirectoryInfo root)
    {
        var directory = Path.Combine(root.FullName, FileOperatorConsole.DirectoryName);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try
            {
                var request = Directory.GetFiles(directory, "*" + FileOperatorConsole.RequestSuffix).Single();
                var stream = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.None);
                await using (stream.ConfigureAwait(false))
                {
                    using var reader = new StreamReader(stream);
                    return await reader.ReadToEndAsync();
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10));
            }
        }
    }

    [Fact]
    public async Task AStopSignalledWhileAStepIsPendingKeepsThatStepsOwnOutcomeAndSendsNothingMore()
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        var plan = Select(ProbePhase.PublicApi, 52);
        var transport = new PendingTransport(plan.Phase, "p52-zxz-first");
        try
        {
            var run = ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), FileConsole(root, TimeSpan.FromSeconds(30)), CancellationToken.None);
            await transport.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(30));

            // The operator signals while the step is in flight; the step then returns by itself.
            SignalStop(root);
            await Task.Delay(TimeSpan.FromMilliseconds(300));
            transport.Pending.SetResult(TestSupport.Outcome(ProbeOutcomeKind.Succeeded));
            var record = await run.WaitAsync(TimeSpan.FromSeconds(30));

            // Its completion is known, and the record says so; nothing was sent after it.
            Assert.Equal((StopReason, "p52-zxz-first"), (record.StopReason, record.StoppedAt));
            Assert.False(record.Completed);
            Assert.Equal((StepClassification.Observed, ProbeOutcomeKind.Succeeded, false),
                (Of(record, "p52-zxz-first").Classification, Of(record, "p52-zxz-first").Outcome!.Kind, Of(record, "p52-zxz-first").Outcome!.CompletionUnknown));
            Assert.Equal("p52-zxz-first", transport.Executed[^1]);
            Assert.Equal(StepClassification.NotRun, Of(record, "p52-zxz-first-inverse").Classification);
            Assert.True(transport.Abandoned);
        }
        finally
        {
            transport.Pending.TrySetResult(TestSupport.Outcome(ProbeOutcomeKind.Succeeded));
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AnImportLeftPendingAtStopKeepsItsFileUntilTheCallSettles()
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        var plan = Select(ProbePhase.PublicApi, 54);
        const string import = "p54-import-harness-frames";
        var transport = new PendingTransport(plan.Phase, import);
        var path = Step(plan, import).DataFile!.Path;
        try
        {
            var run = ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), FileConsole(root, TimeSpan.FromMilliseconds(250)), CancellationToken.None);
            await transport.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(30));
            SignalStop(root);
            var record = await run.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(ProbeSession.UnknownOutcomeStop, record.SupersededStopReason);
            Assert.Equal(import, transport.Executed[^1]);
            Assert.Throws<IOException>(() => File.Delete(path));
        }
        finally
        {
            transport.Pending.TrySetResult(TestSupport.Outcome(ProbeOutcomeKind.Succeeded));
            // The transport task's continuations run asynchronously.
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (File.Exists(path))
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(10);
                }
            }

            RemoveFileAreas(plan);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AStopSignalledWhileAStepNeverReturnsEndsTheWaitAndRecordsAnUnknownOutcome()
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        var plan = Select(ProbePhase.PublicApi, 52);
        var transport = new PendingTransport(plan.Phase, "p52-zxz-first");
        try
        {
            // The wait for a pending step is bounded by the operator timeout, here 300 ms.
            var run = ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), FileConsole(root, TimeSpan.FromMilliseconds(300)), CancellationToken.None);
            await transport.Dispatched.Task.WaitAsync(TimeSpan.FromSeconds(30));
            SignalStop(root);
            var record = await run.WaitAsync(TimeSpan.FromSeconds(30));

            // The step may have run: its completion is unknown, it is never sent again, and the
            // ordinary reason for such a stop is kept next to the operator's.
            var pending = Of(record, "p52-zxz-first");
            Assert.Equal((StopReason, "p52-zxz-first", ProbeSession.UnknownOutcomeStop), (record.StopReason, record.StoppedAt, record.SupersededStopReason));
            var markdown = ProbeRecorder.ToMarkdown(record);
            Assert.DoesNotContain("A license prompt was signalled", markdown, StringComparison.Ordinal);
            Assert.Contains("Completion of that step is unknown", markdown, StringComparison.Ordinal);
            Assert.Contains("before any further SDK use", markdown, StringComparison.Ordinal);
            Assert.Equal((StepClassification.Unexpected, ProbeOutcomeKind.Indeterminate, true, "operator-stop-while-pending"),
                (pending.Classification, pending.Outcome!.Kind, pending.Outcome.CompletionUnknown, pending.Outcome.DiagnosticCode));
            Assert.Single(transport.Executed, static id => id == "p52-zxz-first");
            Assert.Equal("p52-zxz-first", transport.Executed[^1]);
            Assert.All(record.Steps.SkipWhile(static step => step.Step.Id != "p52-zxz-first").Skip(1),
                static step => Assert.Equal(StepClassification.NotRun, step.Classification));
            Assert.True(transport.Abandoned);
        }
        finally
        {
            transport.Pending.TrySetResult(TestSupport.Outcome(ProbeOutcomeKind.Succeeded));
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AStopSignalledBeforeTheRunStartsNothing()
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        var plan = Select(ProbePhase.Worker, 53);
        var transport = new PendingTransport(plan.Phase, "none");
        try
        {
            var console = FileConsole(root, TimeSpan.FromSeconds(30));
            SignalStop(root);
            var record = await ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), console, CancellationToken.None);

            Assert.Equal((StopReason, false, true), (record.StopReason, transport.Started, transport.Abandoned));
            Assert.Empty(transport.Executed);
            Assert.All(record.Steps, static step => Assert.Equal(StepClassification.NotRun, step.Classification));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // The transport's own start (the connection and its readiness read) can block as a step can.
    // A stop signalled while it is pending abandons the transport there, and no step is sent,
    // whether the start then returns or never does.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStopSignalledWhileTheTransportStartsSendsNoStep(bool startReturns)
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        var plan = Select(ProbePhase.Worker, 53);
        var transport = new PendingTransport(plan.Phase, "none") { Start = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        try
        {
            // The wait for a pending start is bounded by the operator timeout.
            var console = FileConsole(root, startReturns ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(300));
            var run = ProbeSession.RunAsync(plan, transport, Clock, new SessionIdentity(), console, CancellationToken.None);
            await transport.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            SignalStop(root);
            if (startReturns)
            {
                // The start returns by itself once the signal has been seen.
                var seen = DateTime.UtcNow.AddSeconds(10);
                while (!transport.Abandoned && DateTime.UtcNow < seen)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10));
                }

                transport.Start.SetResult(new SessionIdentity());
            }

            var record = await run.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal((StopReason, null, false), (record.StopReason, record.SupersededStopReason, record.Completed));
            Assert.True(transport.Abandoned);
            Assert.Empty(transport.Executed);
            Assert.All(record.Steps, static step => Assert.True(step.Classification is StepClassification.NotRun or StepClassification.Refused));
        }
        finally
        {
            // A start still pending here is refused, so that no session goes on after the test.
            transport.Start.TrySetException(new ProbeRefusedException("test-ended"));
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("p57-select-concrete", true)]
    [InlineData("p57-select-any", true)]
    [InlineData("p57-select-concrete", false)]
    [InlineData("p57-select-any", false)]
    public async Task TheSelectionCheckpointConfirmsThePlaneOnlyBeforeDispatch(string id, bool before)
    {
        var root = Directory.CreateTempSubdirectory("briosa-select-");
        try
        {
            var step = Select(ProbePhase.PublicApi, 57).Steps.Single(candidate => candidate.Id == id);
            var console = FileConsole(root, TimeSpan.FromSeconds(30));
            var pending = console.CheckpointAsync(step, before ? OperatorCheckpoint.Before : OperatorCheckpoint.After, CancellationToken.None);
            var instruction = await ReadRequest(root);
            SignalStop(root);
            Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(30)));

            Assert.DoesNotContain("dialog-dismissed", instruction, StringComparison.Ordinal);
            Assert.Contains("At this checkpoint, if any prompt or dialog is open", instruction, StringComparison.Ordinal);
            Assert.Contains($"create the empty file {StopSignalFile}", instruction, StringComparison.Ordinal);
            Assert.Contains("For a license prompt, use license-prompt-abort.signal or write license-prompt-abort", instruction, StringComparison.Ordinal);
            Assert.Contains($"Do not combine either with {StopSignalFile}.", instruction, StringComparison.Ordinal);
            if (!before)
            {
                Assert.Contains("This step has returned", instruction, StringComparison.Ordinal);
                Assert.DoesNotContain("B277::PA", instruction, StringComparison.Ordinal);
                Assert.DoesNotContain("selection prompt", instruction, StringComparison.Ordinal);
                return;
            }

            Assert.Contains("While you answer this checkpoint", instruction, StringComparison.Ordinal);
            Assert.Contains("B277::PA", instruction, StringComparison.Ordinal);
            Assert.Contains("correct scratch job", instruction, StringComparison.Ordinal);
            Assert.Contains("ready to select", instruction, StringComparison.Ordinal);
            Assert.Contains("one selection prompt", instruction, StringComparison.Ordinal);
            Assert.Contains($"If you cannot see the plane, create {StopSignalFile}", instruction, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ASessionSixCheckpointNeverAsksTheOperatorToDismissADialog()
    {
        var root = Directory.CreateTempSubdirectory("briosa-stop-");
        try
        {
            var plan = Select(ProbePhase.Worker, 53);
            var step = plan.Steps.First(static step => step.Probe == "53" && step.Checkpoints.HasFlag(OperatorCheckpoint.After));
            var console = FileConsole(root, TimeSpan.FromSeconds(30));
            var checkpoint = console.CheckpointAsync(step, OperatorCheckpoint.After, CancellationToken.None);
            var instruction = await ReadRequest(root);

            // The instruction names the signal and tells the operator to leave SpatialAnalyzer alone.
            Assert.DoesNotContain("dismiss it with OK", instruction, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("dialog-dismissed", instruction, StringComparison.Ordinal);
            Assert.Contains(StopSignalFile, instruction, StringComparison.Ordinal);
            Assert.Contains("do not click, type or dismiss anything", instruction, StringComparison.Ordinal);

            // The signal ends the checkpoint without an answer.
            SignalStop(root);
            Assert.Null(await checkpoint.WaitAsync(TimeSpan.FromSeconds(30)));

            // An answer that says a dialog was dismissed is refused at a session 6 checkpoint.
            Assert.False(OperatorObservationText.TryNormalize("dialog-dismissed highlights-2", step, OperatorCheckpoint.After, out _));
            Assert.False(OperatorObservationText.TryNormalize("dialog-seen highlights-2", step, OperatorCheckpoint.After, out _));
            Assert.True(OperatorObservationText.TryNormalize("none highlights-2", step, OperatorCheckpoint.After, out _));
            Assert.True(OperatorObservationText.TryNormalize("license-prompt-abort", step, OperatorCheckpoint.After, out _));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    // Probe 53: what a skipped list setter can and cannot show

    // A pretend SpatialAnalyzer for the two list highlight operations. It remembers the last
    // list a call named, so that a skipped list setter can reuse it.
    private sealed class HighlightSa
    {
        private readonly HashSet<string> _shown = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _lastList = new(StringComparer.Ordinal);

        // "clears-all", "last-list" (the skipped setter keeps the last named list), "no-change",
        // or "fails-but-clears" (MP failure, and the highlights are gone all the same).
        public string Omitted { get; init; } = "clears-all";

        public bool NamedClearOfOneClearsBoth { get; init; }

        public ProbeOutcomeKind EmptyList { get; init; } = ProbeOutcomeKind.ArgumentRejected;

        public bool EmptyListClears { get; init; } = true;

        public ProbeOutcome Respond(ProbeStep step)
        {
            if (step.Request is not (Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest))
            {
                return TestSupport.Succeeding(step);
            }

            var kind = Kind(step);
            var flag = step.Command.InputArguments.Single(static argument => argument.Kind == WorkerMpValueKind.Logical)
                .RequireValue<WorkerBooleanValue>().Value;
            var list = step.Command.InputArguments.SingleOrDefault(static argument => argument.Kind != WorkerMpValueKind.Logical);
            if (list is null)
            {
                switch (Omitted)
                {
                    case "last-list":
                        Apply(kind, _lastList.GetValueOrDefault(kind, []), flag);
                        break;
                    case "clears-all" when !flag:
                    case "fails-but-clears":
                        _shown.RemoveWhere(name => name.StartsWith(kind, StringComparison.Ordinal));
                        break;
                }

                return TestSupport.Outcome(Omitted == "fails-but-clears" ? ProbeOutcomeKind.MpFailed : ProbeOutcomeKind.Succeeded);
            }

            var names = Names(list);
            if (names.Count == 0)
            {
                if (EmptyList == ProbeOutcomeKind.Succeeded && EmptyListClears && !flag)
                {
                    _shown.RemoveWhere(name => name.StartsWith(kind, StringComparison.Ordinal));
                }

                return TestSupport.Outcome(EmptyList);
            }

            _lastList[kind] = names;
            if (!flag && names.Count == 1 && NamedClearOfOneClearsBoth)
            {
                _shown.RemoveWhere(name => name.StartsWith(kind, StringComparison.Ordinal));
            }
            else
            {
                Apply(kind, names, flag);
            }

            return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
        }

        // The operator of this world reports what is shown, and which item when it is one.
        public string? Answer(ProbeStep step, OperatorCheckpoint timing)
        {
            if (timing != OperatorCheckpoint.After || step.Request is not (Api.HighlightObjectsRequest or Api.HighlightRelationshipsRequest))
            {
                return "none";
            }

            var (first, second) = step.Request is Api.HighlightObjectsRequest
                ? (FixtureNames.PlaneA, FixtureNames.PlaneB)
                : (FixtureNames.Relationship, SessionSixNames.HighlightRelationship);
            var kind = Kind(step);
            return (_shown.Contains(kind + first), _shown.Contains(kind + second)) switch
            {
                (true, true) => "none highlights-2",
                (true, false) => "none highlights-1-first",
                (false, true) => "none highlights-1-second",
                _ => "none highlights-0"
            };
        }

        private static string Kind(ProbeStep step) => step.Request is Api.HighlightObjectsRequest ? "object:" : "relationship:";

        private static List<string> Names(WorkerMpInputArgument argument) => argument.Value switch
        {
            WorkerCollectionObjectNameListValue objects => [.. objects.Values.Select(static value => value.ObjectName)],
            WorkerCollectionItemNameListValue items => [.. items.Values.Select(static value => value.ItemName)],
            _ => throw new InvalidOperationException("Unexpected list kind.")
        };

        private void Apply(string kind, List<string> names, bool flag)
        {
            if (flag)
            {
                _shown.UnionWith(names.Select(name => kind + name));
            }
            else
            {
                _shown.ExceptWith(names.Select(name => kind + name));
            }
        }
    }

    private static async Task<ProbeSessionRecord> RunHighlights(HighlightSa sa)
    {
        var (record, _) = await Run(Select(ProbePhase.Worker, 53), sa.Respond, sa.Answer);
        return record;
    }

    private static string Summary(ProbeSessionRecord record, string id) =>
        string.Join(';', Of(record, id).Outcome!.Observations.Select(static pair => pair.Key + "=" + pair.Value)) + "|" +
        string.Join(';', Of(record, id).Hypotheses.Select(static hypothesis => hypothesis.Label + "=" + hypothesis.Matched));

    [Fact]
    public async Task ASkippedSetterThatReusesTheLastListIsToldFromOneThatClearsEverything()
    {
        var reuses = await RunHighlights(new HighlightSa { Omitted = "last-list" });
        var clears = await RunHighlights(new HighlightSa { Omitted = "clears-all" });
        var nothing = await RunHighlights(new HighlightSa { Omitted = "no-change" });

        Assert.True(reuses.Completed && clears.Completed && nothing.Completed);
        foreach (var kind in HighlightKinds)
        {
            var omit = $"p53-{kind}-omit-clear";
            Assert.NotEqual(Summary(clears, omit), Summary(reuses, omit));
            Assert.Equal(("2", "cleared-all-shown", "0"),
                (Observed(clears, omit, "highlights_before"), Observed(clears, omit, "clear_effect"), Observed(clears, omit, "operator_highlights_shown")));
            Assert.Equal(("2", "cleared-second-kept-first", "1-first"),
                (Observed(reuses, omit, "highlights_before"), Observed(reuses, omit, "clear_effect"), Observed(reuses, omit, "operator_highlights_shown")));
            Assert.Equal(("2", "no-change", "2"),
                (Observed(nothing, omit, "highlights_before"), Observed(nothing, omit, "clear_effect"), Observed(nothing, omit, "operator_highlights_shown")));
            Assert.Equal(["skipping the list setter cleared both highlights"], MatchedLabels(clears, omit));
            Assert.Equal(["skipping the list setter cleared only the item the last list named"], MatchedLabels(reuses, omit));
            Assert.Empty(MatchedLabels(nothing, omit));

            // The named clear of one item says which one stayed.
            Assert.Equal(("2", "cleared-first-kept-second", "1-second"),
                (Observed(clears, $"p53-{kind}-named-clear-one", "highlights_before"), Observed(clears, $"p53-{kind}-named-clear-one", "clear_effect"),
                    Observed(clears, $"p53-{kind}-named-clear-one", "operator_highlights_shown")));
        }
    }

    [Fact]
    public void TheLastListBeforeTheSkippedSetterNamesOneItemAndBothWereHighlightedByCallsOfTheirOwn()
    {
        var plan = Select(ProbePhase.Worker, 53);
        foreach (var kind in HighlightKinds)
        {
            var steps = plan.Steps.Where(step => step.Id.StartsWith($"p53-{kind}-", StringComparison.Ordinal)).ToList();
            var before = steps.TakeWhile(step => step.Id != $"p53-{kind}-omit-clear").ToList();
            static List<string> Named(ProbeStep step) => step.Request switch
            {
                Api.HighlightObjectsRequest objects => [.. objects.ObjectNames.Select(static name => name.ObjectName)],
                Api.HighlightRelationshipsRequest relationships => [.. relationships.Relationships.Select(static name => name.ItemName)],
                _ => []
            };

            Assert.Equal(2, before.Count);
            Assert.All(before, static step => Assert.Single(Named(step)));
            Assert.NotEqual(Named(before[0]), Named(before[1]));
            Assert.Equal(("highlights-1-first", "highlights-2"), (before[0].RequiredOperatorDetail, before[1].RequiredOperatorDetail));
            Assert.Contains(before[1].Id, Step(plan, $"p53-{kind}-omit-clear").Prerequisites);
        }
    }

    [Fact]
    public async Task AClearThatFailedOrWasRejectedOrHadNothingShownBeforeItMatchesNoHypothesis()
    {
        // The skipped setter fails, and the highlights are gone all the same.
        var failed = await RunHighlights(new HighlightSa { Omitted = "fails-but-clears" });

        // The named clear of one item clears both, so the rejected empty list has nothing to clear.
        var nothingLeft = await RunHighlights(new HighlightSa { NamedClearOfOneClearsBoth = true });

        // The same, with an empty list that is accepted and does nothing.
        var acceptedNoOp = await RunHighlights(new HighlightSa { NamedClearOfOneClearsBoth = true, EmptyList = ProbeOutcomeKind.Succeeded, EmptyListClears = false });

        // An empty list that clears the rest leaves the last named clear nothing to show.
        var emptyClears = await RunHighlights(new HighlightSa { EmptyList = ProbeOutcomeKind.Succeeded });

        Assert.True(failed.Completed && nothingLeft.Completed && acceptedNoOp.Completed && emptyClears.Completed);
        foreach (var kind in HighlightKinds)
        {
            var omit = $"p53-{kind}-omit-clear";
            var empty = $"p53-{kind}-empty-clear";
            var all = $"p53-{kind}-named-clear-all";

            Assert.Equal((ProbeOutcomeKind.MpFailed, "0", "not-evaluated", "step-did-not-succeed"), (Of(failed, omit).Outcome!.Kind,
                Observed(failed, omit, "operator_highlights_shown"), Observed(failed, omit, "clear_effect"), Observed(failed, omit, "clear_not_evaluated_because")));
            Assert.Empty(Of(failed, omit).Hypotheses);

            Assert.Equal((ProbeOutcomeKind.ArgumentRejected, "0", "0", "not-evaluated"), (Of(nothingLeft, empty).Outcome!.Kind,
                Observed(nothingLeft, empty, "highlights_before"), Observed(nothingLeft, empty, "operator_highlights_shown"), Observed(nothingLeft, empty, "clear_effect")));
            Assert.Empty(Of(nothingLeft, empty).Hypotheses);
            Assert.Empty(MatchedLabels(nothingLeft, $"p53-{kind}-named-clear-one"));
            Assert.Equal("cleared-all-shown", Observed(nothingLeft, $"p53-{kind}-named-clear-one", "clear_effect"));

            Assert.Equal((ProbeOutcomeKind.Succeeded, "not-evaluated", "no-visible-before-state"), (Of(acceptedNoOp, empty).Outcome!.Kind,
                Observed(acceptedNoOp, empty, "clear_effect"), Observed(acceptedNoOp, empty, "clear_not_evaluated_because")));
            Assert.Empty(Of(acceptedNoOp, empty).Hypotheses);

            // A rejected empty list with one highlight still shown: no clear is claimed either.
            Assert.Equal((ProbeOutcomeKind.ArgumentRejected, "1-second", "1-second", "not-evaluated"), (Of(failed, empty).Outcome!.Kind,
                Observed(failed, empty, "highlights_before"), Observed(failed, empty, "operator_highlights_shown"), Observed(failed, empty, "clear_effect")));
            Assert.Empty(Of(failed, empty).Hypotheses);

            // The empty list that worked is an answer; the named clear after it is not.
            Assert.Equal(("1-second", "cleared-all-shown"), (Observed(emptyClears, empty, "highlights_before"), Observed(emptyClears, empty, "clear_effect")));
            Assert.Single(MatchedLabels(emptyClears, empty));
            Assert.Equal(("0", "not-evaluated"), (Observed(emptyClears, all, "highlights_before"), Observed(emptyClears, all, "clear_effect")));
            Assert.Empty(Of(emptyClears, all).Hypotheses);
        }
    }

    [Fact]
    public void ACountOfOneSaysWhichItemIsStillHighlighted()
    {
        var step = Step(Select(ProbePhase.Worker, 53), "p53-objects-omit-clear");

        Assert.False(OperatorObservationText.TryNormalize("none highlights-1", step, OperatorCheckpoint.After, out _));
        Assert.True(OperatorObservationText.TryNormalize("none highlights-1-first", step, OperatorCheckpoint.After, out var first));
        Assert.True(OperatorObservationText.TryNormalize("NONE HIGHLIGHTS-1-SECOND", step, OperatorCheckpoint.After, out var second));
        Assert.Equal(("none highlights-1-first", "none highlights-1-second"), (first, second));
        Assert.Equal(("1-first", "1-second", "0", "2"), (OperatorObservationText.HighlightCountOf(first), OperatorObservationText.HighlightCountOf(second),
            OperatorObservationText.HighlightCountOf("none highlights-0"), OperatorObservationText.HighlightCountOf("none highlights-2")));
    }

    // Probe 52: outputs that are absent, angles in radians, a transposed reading, and an inverse
    // that only looks like one

    private static readonly double[] Sent = [33, 47, 112];

    private static readonly double[] Zero = [0, 0, 0];

    private static double Radians(double degrees) => degrees * Math.PI / 180;

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void AnInverseWhoseAnglesDoNotRebuildItVerifiesNoComplement(char middle)
    {
        var values = SessionSixGeometry.EulerTransform(middle, Sent);
        var inverse = SessionSixGeometry.InverseRotationTransform(values);
        var rotation = new EulerSecondRotation(middle);
        Assert.Equal("verified", rotation.Forward(Sent, values, Zero, [Sent[0], Sent[1], Sent[0]])["matrix_candidate"]);

        // The inverse of Rz(33) R(47) Rz(112) is Rz(68) R(47) Rz(147). A first angle of 68 next
        // to a middle angle that is not the inverse's own is not a decomposition of the inverse.
        Assert.Equal(("not-verified", "none"), (rotation.Inverse(inverse, [68, 999, 68])["complement_candidate"], rotation.Inverse(inverse, [68, 999, 68])["complement_rule"]));
        Assert.Equal("not-verified", rotation.Inverse(inverse, [68, 50, 68])["complement_candidate"]);
        Assert.Equal("not-verified", rotation.Inverse(inverse, [68, -47, 68])["complement_candidate"]);
        Assert.Equal("not-verified", rotation.Inverse(inverse, [-112, 47, -33])["complement_candidate"]);

        // The inverse's own first two angles verify it, whatever its second Z rotation repeats.
        Assert.Equal(("verified", "supplement-of-first", "true"), (rotation.Inverse(inverse, [68, 47, 147])["complement_candidate"],
            rotation.Inverse(inverse, [68, 47, 147])["complement_rule"], rotation.Inverse(inverse, [68, 47, 147])["complement_agrees_with_matrix"]));
        var repeated = rotation.Inverse(inverse, [68, 47, 68]);
        Assert.Equal("verified", repeated["complement_candidate"]);
        Assert.Equal("no", repeated["shipped_outputs_rebuild_input"]);
        Assert.Equal("as-sent", rotation.Inverse(inverse, [68, 47, 147])["shipped_outputs_rebuild_input"]);
        Assert.Equal(("verified", "negated-first"), (rotation.Inverse(inverse, [-112, -47, -33])["complement_candidate"], rotation.Inverse(inverse, [-112, -47, -33])["complement_rule"]));
    }

    [Fact]
    public void AnOutputTheResultDoesNotHoldIsNotReadAsZero()
    {
        var plan = Select(ProbePhase.PublicApi, 52);
        var zxzStep = Step(plan, "p52-zxz-first");
        var zyzStep = Step(plan, "p52-zyz-first");
        var zxz = (ProbeOperation<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>)zxzStep.Operation;
        var zyz = (ProbeOperation<Api.DecomposeTransformIntoDoublesEulerZyzRequest, Api.DecomposeTransformIntoDoublesEulerZyzResult>)zyzStep.Operation;
        var zxzRequest = (Api.DecomposeTransformIntoDoublesEulerZxzRequest)zxzStep.Request;
        var zyzRequest = (Api.DecomposeTransformIntoDoublesEulerZyzRequest)zyzStep.Request;

        // Every output present: the comparison is made.
        var complete = zxz.ObservePublic(zxzRequest, new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, Z = 0, FirstRz = 33, Rx = 47, SecondRz = 112 });
        Assert.Equal(("true", "distinct"), (complete["angles_readable"], complete["second_rz_retrieval"]));

        // The second Z rotation, the middle angle or a translation is absent: nothing is compared.
        IReadOnlyDictionary<string, string>[] absent =
        [
            zxz.ObservePublic(zxzRequest, new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, Z = 0, FirstRz = 33, Rx = 47 }),
            zxz.ObservePublic(zxzRequest, new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, FirstRz = 33, Rx = 47, SecondRz = 112 }),
            zxz.ObservePublic(zxzRequest, new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, Z = 0, FirstRz = 33, SecondRz = 112 }),
            zyz.ObservePublic(zyzRequest, new Api.DecomposeTransformIntoDoublesEulerZyzResult { X = 0, Y = 0, Z = 0, FirstRz = 33, Ry = 47 }),
            zyz.ObservePublic(zyzRequest, new Api.DecomposeTransformIntoDoublesEulerZyzResult { Y = 0, Z = 0, FirstRz = 33, Ry = 47, SecondRz = 112 })
        ];
        Assert.All(absent, static observed =>
        {
            Assert.Equal(("false", "inconclusive", "inconclusive"), (observed["angles_readable"], observed["second_rz_retrieval"], observed["matrix_candidate"]));
            Assert.False(observed.ContainsKey("translation_zero"));
        });

        // The inverse step, too, needs its own outputs: after a forward step that verified, an
        // inverse result without its first Z rotation is unreadable, not a first angle of zero.
        Assert.Equal("verified", zxz.ObservePublic(zxzRequest,
            new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, Z = 0, FirstRz = 33, Rx = 47, SecondRz = 112 })["matrix_candidate"]);
        var inverseStep = Step(plan, "p52-zxz-first-inverse");
        var inverse = (ProbeOperation<Api.DecomposeTransformIntoDoublesEulerZxzRequest, Api.DecomposeTransformIntoDoublesEulerZxzResult>)inverseStep.Operation;
        var incomplete = inverse.ObservePublic((Api.DecomposeTransformIntoDoublesEulerZxzRequest)inverseStep.Request,
            new Api.DecomposeTransformIntoDoublesEulerZxzResult { X = 0, Y = 0, Z = 0, Rx = 47, SecondRz = 147 });
        Assert.Equal(("false", "inconclusive"), (incomplete["angles_readable"], incomplete["complement_candidate"]));
    }

    [Theory]
    [InlineData('X')]
    [InlineData('Y')]
    public void AnglesInRadiansAndATransposedReadingAreComparedAsWhatTheyAre(char middle)
    {
        var values = SessionSixGeometry.EulerTransform(middle, Sent);

        // The right three angles, in radians.
        var radians = new EulerSecondRotation(middle).Forward(Sent, values, Zero, [Radians(Sent[0]), Radians(Sent[1]), Radians(Sent[2])]);
        Assert.Equal(("as-sent-radians", "distinct", "true", "true", "true", "false", "true"), (radians["convention"], radians["second_rz_retrieval"],
            radians["first_rz_matches"], radians["middle_matches"], radians["second_rz_matches"], radians["rz_outputs_equal"], radians["matrix_second_matches_sent"]));

        // In radians, a second angle 0.023 degrees from the first is another value, not a repeat.
        var near = new EulerSecondRotation(middle).Forward(Sent, values, Zero, [Radians(Sent[0]), Radians(Sent[1]), Radians(Sent[0]) + 4e-4]);
        Assert.Equal(("as-sent-radians", "false", "other-value"), (near["convention"], near["rz_outputs_equal"], near["second_rz_retrieval"]));
        var repeat = new EulerSecondRotation(middle).Forward(Sent, values, Zero, [Radians(Sent[0]), Radians(Sent[1]), Radians(Sent[0])]);
        Assert.Equal(("true", "repeats-first"), (repeat["rz_outputs_equal"], repeat["second_rz_retrieval"]));

        // The transposed rotation is Rz(68) R(47) Rz(147): its own angles are the right ones for
        // that reading, and the record says which reading it is.
        var transposed = new EulerSecondRotation(middle).Forward(Sent, values, Zero, [68, 47, 147]);
        Assert.Equal(("transposed", "distinct", "true", "true", "true", "true"), (transposed["convention"], transposed["second_rz_retrieval"],
            transposed["first_rz_matches"], transposed["middle_matches"], transposed["second_rz_matches"], transposed["matrix_second_matches_sent"]));
        var asSent = new EulerSecondRotation(middle).Forward(Sent, values, Zero, Sent);
        Assert.Equal(("as-sent", "distinct", "true", "true"), (asSent["convention"], asSent["second_rz_retrieval"], asSent["second_rz_matches"], asSent["matrix_second_matches_sent"]));
        Assert.NotEqual(asSent["convention"], transposed["convention"]);
    }

    // Probes 54 and 55: files and frames that only look right

    // A pretend SpatialAnalyzer for frame sets. A frame layout carries a name, a position and
    // three fixed angles; every other layout carries positions only. An import reads a file only
    // in its own layout's form, unless it is lenient, when any line becomes a frame at the origin.
    private sealed class FrameSa
    {
        private readonly Dictionary<string, List<(string Name, double[] Position, double[] Angles)>> _sets = new(StringComparer.Ordinal);

        // By layout: "real", "garbage", "whitespace", "oversized", "none", "mp-failed" or
        // "fails-leaving-empty-file".
        public Func<int, string> Export { get; init; } = static _ => "real";

        public Func<int, bool> ImportWorks { get; init; } = static _ => true;

        public bool LenientImport { get; init; }

        // File units to job units on import; an export writes job units.
        public double UnitScale { get; init; } = 1;

        public int FirstIndex { get; init; }

        public int? FramesKept { get; init; }

        // The read step that returns a frame at a position no known frame has, unturned.
        public string? StrangerRead { get; init; }
        public string? LostRotationRead { get; init; }

        public List<string> OutOfRangeReads { get; } = [];

        public List<(int Layout, string FrameSet)> Imports { get; } = [];

        public static bool IsFrameLayout(int layout) => layout is >= 36 and <= 43;

        public ProbeOutcome Respond(ProbeStep step) => step.Request switch
        {
            Api.ImportAsciiPredefinedFrameSetFormatsRequest import => Import(import),
            Api.ExportAsciiFrameSetRequest export => ExportFrameSet(export),
            Api.GetNumberOfFramesInFrameSetRequest count => Count(step, count),
            Api.GetTransformForIthFrameInFrameSetRequest read => Read(step, read),
            _ => TestSupport.Succeeding(step)
        };

        private static string Number(double value) => value.ToString("F6", CultureInfo.InvariantCulture);

        private static string Mark(int layout) => layout is 36 or 1 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"L{layout} ");

        private static bool TryNumbers(IEnumerable<string> tokens, out double[] numbers)
        {
            var parsed = new List<double>();
            foreach (var token in tokens)
            {
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    numbers = [];
                    return false;
                }

                parsed.Add(number);
            }

            numbers = [.. parsed];
            return true;
        }

        private ProbeOutcome Import(Api.ImportAsciiPredefinedFrameSetFormatsRequest import)
        {
            var layout = (int)import.FileFormat;
            if (!File.Exists(import.AsciiFilePath.Path) || !ImportWorks(layout))
            {
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var frames = new List<(string, double[], double[])>();
            var mark = Mark(layout).Trim();
            foreach (var line in File.ReadAllLines(import.AsciiFilePath.Path).Where(static line => line.Trim().Length > 0))
            {
                var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                var marked = mark.Length == 0 || (tokens.Count > 0 && tokens[0] == mark);
                var fields = mark.Length == 0 ? tokens : [.. tokens.Skip(1)];
                if (marked && IsFrameLayout(layout) && fields.Count >= 7 && TryNumbers(fields.Skip(1).Take(6), out var frame))
                {
                    frames.Add((fields[0], [frame[0] * UnitScale, frame[1] * UnitScale, frame[2] * UnitScale], [frame[3], frame[4], frame[5]]));
                }
                else if (marked && !IsFrameLayout(layout) && fields.Count == 3 && TryNumbers(fields, out var position))
                {
                    frames.Add(("Frame", [position[0] * UnitScale, position[1] * UnitScale, position[2] * UnitScale], [0, 0, 0]));
                }
                else if (LenientImport)
                {
                    frames.Add(("Frame", [0, 0, 0], [0, 0, 0]));
                }
                else
                {
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                }
            }

            Imports.Add((layout, import.FrameSetContainerName.ObjectName));
            _sets[import.FrameSetContainerName.ObjectName] = FramesKept is { } kept ? [.. frames.Take(kept)] : frames;
            return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
        }

        private ProbeOutcome ExportFrameSet(Api.ExportAsciiFrameSetRequest export)
        {
            var layout = (int)export.FileFormat;
            var path = export.AsciiFilePath.Path;
            if (!_sets.TryGetValue(export.FrameSetContainer.ObjectName, out var frames))
            {
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            switch (Export(layout))
            {
                case "real":
                    File.WriteAllLines(path, frames.Select(frame => Mark(layout) + (IsFrameLayout(layout)
                        ? $"{frame.Name} {string.Join(' ', frame.Position.Concat(frame.Angles).Select(Number))}"
                        : string.Join(' ', frame.Position.Select(Number)))));
                    return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                case "garbage":
                    File.WriteAllLines(path, Enumerable.Range(1, frames.Count).Select(frame =>
                        string.Create(CultureInfo.InvariantCulture, $"layout {layout} frame {frame}")));
                    return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                case "whitespace":
                    File.WriteAllText(path, "  \n\n \t\n");
                    return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                case "oversized":
                    File.WriteAllText(path, new string('7', ProbeDataFile.MaximumCountedBytes) + "\n");
                    return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                case "none":
                    return TestSupport.Outcome(ProbeOutcomeKind.Succeeded);
                case "fails-leaving-empty-file":
                    File.WriteAllText(path, string.Empty);
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
                default:
                    return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }
        }

        private ProbeOutcome Count(ProbeStep step, Api.GetNumberOfFramesInFrameSetRequest count)
        {
            if (!_sets.TryGetValue(count.FrameSetContainer.ObjectName, out var frames))
            {
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var operation = (ProbeOperation<Api.GetNumberOfFramesInFrameSetRequest, Api.GetNumberOfFramesInFrameSetResult>)step.Operation;
            return TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with
            {
                Observations = operation.ObservePublic(count, new Api.GetNumberOfFramesInFrameSetResult { TotalCount = frames.Count })
            };
        }

        // The frame's transform, row by row: the rotation Rz Ry Rx of its fixed angles, and its
        // position in the fourth column.
        private ProbeOutcome Read(ProbeStep step, Api.GetTransformForIthFrameInFrameSetRequest read)
        {
            var index = read.FrameSetIndex - FirstIndex;
            if (!_sets.TryGetValue(read.FrameSet.ObjectName, out var frames) || index < 0 || index >= frames.Count)
            {
                OutOfRangeReads.Add(step.Id);
                return TestSupport.Outcome(ProbeOutcomeKind.MpFailed);
            }

            var (_, position, angles) = step.Id == StrangerRead ? (string.Empty, [5.0, -3.0, 1.0], [0.0, 0.0, 0.0]) : frames[index];
            if (step.Id == LostRotationRead)
            {
                angles = [0.0, 0.0, 0.0];
            }
            var (sx, cx) = Math.SinCos(Radians(angles[0]));
            var (sy, cy) = Math.SinCos(Radians(angles[1]));
            var (sz, cz) = Math.SinCos(Radians(angles[2]));
            var transform = new Api.Transform();
            transform.Values.AddRange(
            [
                cz * cy, (cz * sy * sx) - (sz * cx), (cz * sy * cx) + (sz * sx), position[0],
                sz * cy, (sz * sy * sx) + (cz * cx), (sz * sy * cx) - (cz * sx), position[1],
                -sy, cy * sx, cy * cx, position[2],
                0, 0, 0, 1
            ]);
            var operation = (ProbeOperation<Api.GetTransformForIthFrameInFrameSetRequest, Api.GetTransformForIthFrameInFrameSetResult>)step.Operation;
            return TestSupport.Outcome(ProbeOutcomeKind.Succeeded) with
            {
                Observations = operation.ObservePublic(read, new Api.GetTransformForIthFrameInFrameSetResult { TransformInWorking = transform })
            };
        }
    }

    private static IEnumerable<ProbeStepRecord> FrameReads(ProbeSessionRecord record, string prefix) =>
        record.Steps.Where(step => step.Step.Id.StartsWith(prefix, StringComparison.Ordinal) && step.Step.Id.Contains("-frame-", StringComparison.Ordinal));

    [Theory]
    [InlineData(1.0, 0, "as-sent")]
    [InlineData(25.4, 0, "scaled")]
    [InlineData(1.0, 1, "as-sent")]
    public async Task KnownFramesAreRecognizedInAFileAndInAFrameSet(double unitScale, int firstIndex, string positions)
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var sa = new FrameSa { UnitScale = unitScale, FirstIndex = firstIndex };
        var (record, _) = await Run(plan, sa.Respond);

        Assert.True(record.Completed);
        Assert.Empty(sa.OutOfRangeReads);
        Assert.DoesNotContain(record.Steps, static step => step.Classification == StepClassification.PrerequisiteNotMet);

        Assert.Equal("true", Observed(record, "c54-harness-frame-2", "control_pair_verified"));

        // The control export holds the harness's three frames, field by field.
        Assert.Equal(("true", "as-expected", positions), (Observed(record, "p54-export-frame-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-frame-layout", "data_file_fields"), Observed(record, "p54-export-frame-layout", "data_file_positions")));
        Assert.Single(MatchedLabels(record, "p54-export-frame-layout"));
        Assert.Equal(("true", "as-expected"), (Observed(record, "p54-export-other-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-other-layout", "data_file_fields")));

        // Two frames of every imported frame set are read. Whichever index is the first, the two
        // reads return two different known frames, and one of them is the rotated one.
        foreach (var prefix in new[] { "c54-harness-frame-", "c54-reimport-frame-layout-frame-" })
        {
            var reads = FrameReads(record, prefix).ToList();
            Assert.Equal(2, reads.Count);
            Assert.All(reads, read =>
            {
                Assert.Equal(("true", "as-sent", "true", positions, "as-expected", "as-expected"), (read.Outcome!.Observations["frame_readable"],
                    read.Outcome.Observations["frame_reading"], read.Outcome.Observations["frame_position_known"], read.Outcome.Observations["frame_position"],
                    read.Outcome.Observations["frame_rotation"], read.Outcome.Observations["frame_data"]));
                Assert.All(read.Hypotheses, static hypothesis => Assert.True(hypothesis.Matched));
            });
            Assert.Equal(firstIndex == 0 ? ["second", "third"] : ["first", "second"], reads.Select(static read => read.Outcome!.Observations["frame_is"]));
        }

        // A layout of positions only gives the positions back and not the rotation.
        var positionsOnly = FrameReads(record, "c54-reimport-other-layout-frame-").ToList();
        Assert.Equal(2, positionsOnly.Count);
        Assert.All(positionsOnly, static read => Assert.Equal("true", read.Outcome!.Observations["frame_position_known"]));
        var rotated = positionsOnly.Single(static read => read.Outcome!.Observations["frame_is"] == "second");
        Assert.Equal(("identity-instead", "not-as-expected"), (rotated.Outcome!.Observations["frame_rotation"], rotated.Outcome.Observations["frame_data"]));
        Assert.Contains(rotated.Hypotheses, static hypothesis => !hypothesis.Matched);
    }

    [Fact]
    public async Task ThreeLinesOfAnythingAreNotExportedFieldsAndThreeFramesOfAnythingAreNotTheKnownFrames()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var sa = new FrameSa { Export = static _ => "garbage", LenientImport = true };
        var (record, transport) = await Run(plan, sa.Respond);

        // The control export wrote three lines, which is all a line count can say.
        Assert.Equal(("true", "3", "not-as-expected"), (Observed(record, "p54-export-frame-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-frame-layout", "data_file_content_lines"), Observed(record, "p54-export-frame-layout", "data_file_fields")));
        Assert.Empty(MatchedLabels(record, "p54-export-frame-layout"));

        // Its import made three frames, and none is a known frame.
        Assert.Contains("p54-reimport-frame-layout", transport.Executed);
        Assert.Equal("3", Observed(record, "c54-reimport-frame-layout", "frame_count"));
        var reads = FrameReads(record, "c54-reimport-frame-layout-frame-").ToList();
        Assert.Equal(2, reads.Count);
        Assert.All(reads, static read =>
        {
            Assert.Equal(("false", "not-as-expected"), (read.Outcome!.Observations["frame_position_known"], read.Outcome.Observations["frame_data"]));
            Assert.All(read.Hypotheses, static hypothesis => Assert.False(hypothesis.Matched));
        });
    }

    [Fact]
    public void NoImportReadsAFileWithAnotherLayoutThanTheOneThatWroteIt()
    {
        var plan = Select(ProbePhase.PublicApi, 54, 55);
        var written = plan.Steps.Where(static step => step.Request is Api.ExportAsciiFrameSetRequest)
            .ToDictionary(static step => step.DataFile!.Path, static step => (int)((Api.ExportAsciiFrameSetRequest)step.Request).FileFormat, StringComparer.OrdinalIgnoreCase);
        var readBack = plan.Steps.Where(static step => step.DataFile?.Role == ProbeDataFileRole.ProducedEarlier).ToList();

        Assert.Equal(2 + 44, readBack.Count);
        Assert.All(readBack, step => Assert.Equal(written[step.DataFile!.Path], (int)((Api.ImportAsciiPredefinedFrameSetFormatsRequest)step.Request).FileFormat));
        Assert.Equal(44, plan.Steps.Count(static step => step.Probe == "55" && step.Request is Api.ExportAsciiFrameSetRequest));
        Assert.DoesNotContain(plan.Steps, static step => step.Id.Contains("frames-as", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fails-leaving-empty-file", false, "not-attributed")]
    [InlineData("whitespace", true, "false")]
    [InlineData("none", true, "false")]
    public async Task AnExportThatFailedOrWroteNoContentIsNoControlAndIsNeverImported(string export, bool succeeds, string written)
    {
        var kind = succeeds ? ProbeOutcomeKind.Succeeded : ProbeOutcomeKind.MpFailed;
        var plan = Select(ProbePhase.PublicApi, 55);
        var sa = new FrameSa { Export = layout => layout == 36 ? export : "real" };
        var (record, transport) = await Run(plan, sa.Respond);

        Assert.True(record.Completed);
        Assert.Equal((kind, written), (Of(record, "p55-export-36").Outcome!.Kind, Observed(record, "p55-export-36", "data_file_written_by_step")));
        Assert.Empty(MatchedLabels(record, "p55-export-36"));
        if (kind != ProbeOutcomeKind.Succeeded)
        {
            Assert.Empty(Of(record, "p55-export-36").Hypotheses);
        }

        // Nothing was captured to compare later exports with, and its own file is never read back.
        Assert.Equal("no-control", Observed(record, "p55-export-37", "data_file_equals_control"));
        Assert.Equal("no-control", Observed(record, "p55-export-01", "data_file_equals_control"));
        Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, "p55-import-36").Classification);
        Assert.DoesNotContain("p55-import-36", transport.Executed);
        Assert.DoesNotContain(sa.Imports, static import => import.Layout == 36 && import.FrameSet != SessionSixNames.SweepFrameSet);

        // The other layouts are still answered, each by its own round trip.
        Assert.Equal("true", Observed(record, "p55-export-37", "data_file_written_by_step"));
        Assert.All(FrameReads(record, "c55-frame-").Where(static read => read.Step.Id.EndsWith("-37", StringComparison.Ordinal)),
            static read => Assert.Equal("as-expected", read.Outcome!.Observations["frame_data"]));
        Assert.Empty(sa.OutOfRangeReads);
    }

    [Fact]
    public async Task AnOversizedExportIsNotHashedOrReadAndIsNeverImported()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var sa = new FrameSa { Export = static layout => layout == 1 ? "oversized" : "real" };
        var (record, transport) = await Run(plan, sa.Respond);

        Assert.True(record.Completed);
        Assert.Equal(("true", "over-limit", "unverified", "not-compared"), (Observed(record, "p54-export-other-layout", "data_file_exists_after"),
            Observed(record, "p54-export-other-layout", "data_file_content_lines"), Observed(record, "p54-export-other-layout", "data_file_written_by_step"),
            Observed(record, "p54-export-other-layout", "data_file_equals_control")));
        Assert.Empty(MatchedLabels(record, "p54-export-other-layout"));
        Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, "p54-reimport-other-layout").Classification);
        Assert.DoesNotContain("p54-reimport-other-layout", transport.Executed);
    }

    [Theory]
    [InlineData(54, "p54-reimport-frame-layout")]
    [InlineData(55, "p55-import-36")]
    [InlineData(54, "p54-import-harness-frames")]
    [InlineData(55, "p55-import-harness-frames")]
    public async Task ImportKeepsVerifiedFileReadOnlyThroughTheCall(int number, string consumer)
    {
        var plan = Select(ProbePhase.PublicApi, number);
        var sa = new FrameSa();
        var blocked = false;
        ProbeOutcome Respond(ProbeStep step)
        {
            if (step.Id != consumer)
            {
                return sa.Respond(step);
            }

            var path = step.DataFile!.Path;
            var original = File.ReadAllText(path);
            Assert.Throws<IOException>(() => File.Move(path, path + ".renamed"));
            Assert.Throws<IOException>(() => File.Delete(path));
            var offset = original.IndexOf(' ', StringComparison.Ordinal) + 1;
            var altered = original.ToCharArray();
            Assert.True(offset > 0 && char.IsAsciiDigit(altered[offset]));
            altered[offset] = altered[offset] == '1' ? '2' : '1';
            try
            {
                File.WriteAllText(path, new string(altered));
            }
            catch (IOException)
            {
                blocked = true;
                return sa.Respond(step);
            }

            try
            {
                return sa.Respond(step);
            }
            finally
            {
                File.WriteAllText(path, original);
            }
        }

        var (record, transport) = await Run(plan, Respond);
        Assert.Contains(consumer, transport.Executed);
        Assert.Equal("false", Observed(record, consumer, "data_file_created_or_changed"));
        Assert.True(blocked, "The importer was allowed to replace verified bytes during the call.");
    }

    [Theory]
    [InlineData(54, "c54-reimport-frame-layout-frame-1")]
    [InlineData(55, "c55-frame-1-36")]
    public async Task ImportKeepsDependentReadsOffWhenTheControlReturnsTheSameUnturnedFrameTwice(int number, string child)
    {
        var plan = Select(ProbePhase.PublicApi, number);
        var sa = new FrameSa { FirstIndex = 1 };
        var prefix = "c" + Observations.Count(number) + "-harness-frame-";
        ProbeOutcome Respond(ProbeStep step) =>
            sa.Respond(step.Id == prefix + "2" ? Step(plan, prefix + "1") : step);

        var (record, transport) = await Run(plan, Respond);
        Assert.Equal("first", Observed(record, prefix + "1", "frame_is"));
        Assert.Equal("first", Observed(record, prefix + "2", "frame_is"));
        Assert.Equal("false", Observed(record, prefix + "2", "control_pair_verified"));
        Assert.DoesNotContain(child, transport.Executed);
        Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, child).Classification);
    }

    [Theory]
    [InlineData(54, 0)]
    [InlineData(54, 1)]
    [InlineData(55, 0)]
    [InlineData(55, 1)]
    public async Task ReversedControlFramesDoNotEnableLaterReads(int number, int firstIndex)
    {
        var plan = Select(ProbePhase.PublicApi, number);
        var sa = new FrameSa { FirstIndex = firstIndex };
        var prefix = "c" + Observations.Count(number) + "-harness-frame-";
        ProbeOutcome Respond(ProbeStep step) => sa.Respond(step.Id == prefix + "1" ? Step(plan, prefix + "2")
            : step.Id == prefix + "2" ? Step(plan, prefix + "1") : step);

        var (record, transport) = await Run(plan, Respond);
        Assert.Equal("as-expected", Observed(record, prefix + "1", "frame_data"));
        Assert.Equal("as-expected", Observed(record, prefix + "2", "frame_data"));
        Assert.Equal("false", Observed(record, prefix + "2", "control_pair_verified"));
        Assert.DoesNotContain(number == 54 ? "c54-reimport-frame-layout-frame-1" : "c55-frame-1-36", transport.Executed);
    }

    [Theory]
    [InlineData(54, 0)]
    [InlineData(54, 1)]
    [InlineData(55, 0)]
    [InlineData(55, 1)]
    public async Task OrderedPositionsWithoutTheTurnedFrameDoNotEnableLaterReads(int number, int firstIndex)
    {
        var plan = Select(ProbePhase.PublicApi, number);
        var prefix = "c" + Observations.Count(number) + "-harness-frame-";
        var turned = prefix + (firstIndex == 1 ? "2" : "1");
        var sa = new FrameSa { FirstIndex = firstIndex, LostRotationRead = turned };
        var (record, transport) = await Run(plan, sa.Respond);
        Assert.Equal("second", Observed(record, turned, "frame_is"));
        Assert.Equal("not-as-expected", Observed(record, turned, "frame_data"));
        Assert.Equal("false", Observed(record, prefix + "2", "control_pair_verified"));
        Assert.DoesNotContain(number == 54 ? "c54-reimport-frame-layout-frame-1" : "c55-frame-1-36", transport.Executed);
    }

    // What happens to an export's file between the step that wrote it and the import that reads it.
    [Theory]
    [InlineData("changed")]
    [InlineData("truncated")]
    [InlineData("grown-past-the-limit")]
    [InlineData("deleted")]
    [InlineData("created-after-none-was-written")]
    public async Task AFileThatChangedSinceItsExportWasObservedIsNeverSentToAnImport(string mutation)
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var appears = mutation == "created-after-none-was-written";
        var sa = new FrameSa { Export = layout => appears && layout == 1 ? "none" : "real" };
        var producer = appears ? "p54-export-other-layout" : "p54-export-frame-layout";
        var consumer = appears ? "p54-reimport-other-layout" : "p54-reimport-frame-layout";
        var path = Step(plan, producer).DataFile!.Path;

        // The file is touched while a later step runs: after its export was observed, and before
        // the import that names it is prepared.
        var between = appears ? "p54-import-harness-other" : "p54-export-other-layout";
        ProbeOutcome Respond(ProbeStep step)
        {
            if (step.Id == between)
            {
                switch (mutation)
                {
                    case "changed":
                        File.WriteAllText(path, File.ReadAllText(path).Replace('1', '2'));
                        break;
                    case "truncated":
                        File.WriteAllLines(path, File.ReadAllLines(path).Take(1));
                        break;
                    case "grown-past-the-limit":
                        File.AppendAllText(path, new string('7', ProbeDataFile.MaximumCountedBytes) + "\n");
                        break;
                    case "deleted":
                        File.Delete(path);
                        break;
                    default:
                        File.WriteAllLines(path, ["10.000000 20.000000 30.000000", "40.000000 50.000000 60.000000", "70.000000 80.000000 90.000000"]);
                        break;
                }
            }

            return sa.Respond(step);
        }

        var (record, transport) = await Run(plan, Respond);

        Assert.Contains(producer, transport.Executed);
        Assert.Contains(between, transport.Executed);
        Assert.DoesNotContain(consumer, transport.Executed);
        Assert.Equal((ChangedFileStop, consumer), (record.StopReason, record.StoppedAt));
        Assert.Equal((StepClassification.Refused, ChangedFileStop), (Of(record, consumer).Classification, Of(record, consumer).Outcome!.DiagnosticCode));
        Assert.DoesNotContain(sa.Imports, import => import.FrameSet == (appears ? SessionSixNames.ReimportedOtherFrameSet : SessionSixNames.ReimportedFrameSet));
    }

    // The export's file cannot be opened while it is observed: the record says unreadable, and
    // bytes nobody could hash are never sent to an import.
    [Fact]
    public async Task AFileThatCannotBeReadWhenItIsObservedIsRecordedAsUnreadableAndNeverImported()
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var sa = new FrameSa();
        var path = Step(plan, "p54-export-other-layout").DataFile!.Path;
        FileStream? held = null;
        ProbeOutcome Respond(ProbeStep step)
        {
            // Released when the next step is sent, after the export was observed.
            held?.Dispose();
            held = null;
            var outcome = sa.Respond(step);
            if (step.Id == "p54-export-other-layout")
            {
                held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            }

            return outcome;
        }

        try
        {
            var (record, transport) = await Run(plan, Respond);

            Assert.True(record.Completed);
            Assert.Equal(("true", "unreadable", "unreadable", "unverified"), (Observed(record, "p54-export-other-layout", "data_file_exists_after"),
                Observed(record, "p54-export-other-layout", "data_file_content_lines"), Observed(record, "p54-export-other-layout", "data_file_equals_control"),
                Observed(record, "p54-export-other-layout", "data_file_written_by_step")));
            Assert.Empty(MatchedLabels(record, "p54-export-other-layout"));
            Assert.Equal(StepClassification.PrerequisiteNotMet, Of(record, "p54-reimport-other-layout").Classification);
            Assert.DoesNotContain("p54-reimport-other-layout", transport.Executed);
        }
        finally
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }
        }
    }

    // A frame set that does not hold three frames has no second and third frame to read: the two
    // reads are never sent, whichever index is the first.
    [Fact]
    public async Task FramesAreReadOnlyFromAFrameSetThatHoldsAllThree()
    {
        var plan = Select(ProbePhase.PublicApi, 55);
        var sa = new FrameSa { FramesKept = 2 };
        var (record, transport) = await Run(plan, sa.Respond);

        // The harness's own frame set must hold its three frames, or the run stops there.
        Assert.Equal((ProbeSession.RequirementStop, "c55-harness-frames"), (record.StopReason, record.StoppedAt));
        Assert.DoesNotContain(transport.Executed, static id => id.Contains("-frame-", StringComparison.Ordinal));
        Assert.Empty(sa.OutOfRangeReads);

        // A later import that made two frames: counted, and neither read is sent.
        var keepsTwoLater = new FrameSa();
        var shortened = Select(ProbePhase.PublicApi, 54);
        var reimported = SessionSixNames.ReimportedFrameSet;
        ProbeOutcome Respond(ProbeStep step) => step.Request is Api.GetNumberOfFramesInFrameSetRequest count && count.FrameSetContainer.ObjectName == reimported
            ? keepsTwoLater.Respond(step) with { Observations = Observations.Of(("frame_count", "2")) }
            : keepsTwoLater.Respond(step);
        var (second, sent) = await Run(shortened, Respond);

        Assert.True(second.Completed);
        Assert.Equal("2", Observed(second, "c54-reimport-frame-layout", "frame_count"));
        Assert.All(FrameReads(second, "c54-reimport-frame-layout-frame-"), static read => Assert.Equal(StepClassification.PrerequisiteNotMet, read.Classification));
        Assert.Equal(2, FrameReads(second, "c54-reimport-frame-layout-frame-").Count());
        Assert.DoesNotContain(sent.Executed, static id => id.StartsWith("c54-reimport-frame-layout-frame-", StringComparison.Ordinal));
        Assert.Empty(keepsTwoLater.OutOfRangeReads);
    }

    // The two reads of the harness's own frame set are the control of every later read. When
    // one of them does not give a known frame, no later frame is read: a later read would have
    // nothing to be compared with, and a getter that failed once is not called again and again.
    [Theory]
    [InlineData("mp-failed")]
    [InlineData("not-a-known-frame")]
    public async Task NoLaterFrameIsReadWhenAControlReadDidNotGiveAKnownFrame(string control)
    {
        var plan = Select(ProbePhase.PublicApi, 54);
        var sa = new FrameSa { StrangerRead = control == "mp-failed" ? null : "c54-harness-frame-2" };
        ProbeOutcome Respond(ProbeStep step) =>
            step.Id == "c54-harness-frame-2" && control == "mp-failed" ? TestSupport.Outcome(ProbeOutcomeKind.MpFailed) : sa.Respond(step);
        var (record, transport) = await Run(plan, Respond);

        Assert.True(record.Completed);
        Assert.Contains("c54-harness-frame-2", transport.Executed);
        Assert.Equal(control == "mp-failed" ? null : "not-as-expected", Observed(record, "c54-harness-frame-2", "frame_data"));

        // The imports and their counts still run; no frame of theirs is read.
        Assert.Equal("3", Observed(record, "c54-reimport-frame-layout", "frame_count"));
        var later = record.Steps.Where(static step => step.Step.Request is Api.GetTransformForIthFrameInFrameSetRequest &&
            !step.Step.Id.StartsWith("c54-harness-frame-", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, later.Count);
        Assert.All(later, read =>
        {
            Assert.Equal(StepClassification.PrerequisiteNotMet, read.Classification);
            Assert.Null(read.Outcome);
            Assert.DoesNotContain(read.Step.Id, transport.Executed);
        });
    }

    // The runbook, the evidence template and the usage text

    private static string Runbook() => File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "licensed-probe-session.md"));

    private static string SessionSixSection()
    {
        var runbook = Runbook();
        var start = runbook.IndexOf("## Licensed session 6 (#573)", StringComparison.Ordinal);
        var end = runbook.IndexOf("\n## Recording", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return runbook[start..end];
    }

    [Fact]
    public void TheRunbookTellsTheOperatorToSignalAndNeverToDismiss()
    {
        var section = SessionSixSection();
        var flat = string.Join(' ', section.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        // No session 6 rule has a dialog dismissed, and no cleanup names a folder by wildcard.
        Assert.DoesNotContain("dismissed with OK", flat, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("dismiss it with OK", flat, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ProbeFileArea.FrameSetDirectoryPrefix + "*", flat, StringComparison.Ordinal);

        // How to signal, exactly, and what the harness then does.
        Assert.Contains($"{FileOperatorConsole.DirectoryName}\\{StopSignalFile}", flat, StringComparison.Ordinal);
        Assert.Contains("New-Item -ItemType File", flat, StringComparison.Ordinal);
        Assert.Contains(StopReason, flat, StringComparison.Ordinal);
        Assert.Contains("operator-stop-while-pending", flat, StringComparison.Ordinal);
        Assert.Contains(ChangedFileStop, flat, StringComparison.Ordinal);

        // Probe 51: a radial projection whose point cannot be read.
        Assert.Contains("made no point or made one under another name", flat, StringComparison.Ordinal);
    }

    [Fact]
    public void TheEvidenceTemplateRecordsTheSdkRegistrationAndNoLocalPath()
    {
        var template = File.ReadAllText(Path.Combine(TestSupport.TargetRoot(), "docs", "testing", "evidence", "probe-session-6-template.md"));
        var flat = string.Join(' ', template.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("SDK registration", flat, StringComparison.Ordinal);
        Assert.Contains("unchanged", flat, StringComparison.Ordinal);
        Assert.Contains("restored and verified", flat, StringComparison.Ordinal);
        Assert.Contains("unresolved", flat, StringComparison.Ordinal);
        Assert.Contains(StopReason, flat, StringComparison.Ordinal);
        Assert.DoesNotContain(ProbeFileArea.FrameSetDirectoryPrefix + "*", flat, StringComparison.Ordinal);
        Assert.DoesNotContain("highlights-1`", flat, StringComparison.Ordinal);
    }

    [Fact]
    public void TheUsageAndTheSelectionTextNameSessionSix()
    {
        var runbook = string.Join(' ', Runbook().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("opt-in probes 26 to 29 and 34 to 60 need it; ", LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("--phase worker --probe 56", LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("50 is not prepared", LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("For a license prompt, create checkpoints\\" + FileOperatorConsole.LicenseAbortFileName, LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("For other unexpected prompts, dialogs or hangs, create checkpoints\\" + StopSignalFile, LicensedProbeProgram.Usage, StringComparison.Ordinal);
        Assert.Contains("`s-plane-PS51` and `s-surface-S51`", runbook, StringComparison.Ordinal);
    }
}
