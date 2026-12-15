using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

public sealed class OperatorCheckpointTests : IDisposable
{
    private static readonly FixedClock Clock = new();

    private readonly string _root = Path.Combine(Path.GetTempPath(), "briosa-probe-checkpoints-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static ProbePlan Plan(ProbePhase phase) => ProbePlan.Create(phase, TestSupport.SentinelManifest());

    // Since probe 11 (#309) was retired, no catalog step asks before dispatch or sets its
    // own client deadline, so these tests give both to the first public probe.
    private const string Watched = "p02-value";

    private static ProbePlan WatchedPlan() => ProbePlan.FromSteps(ProbePhase.PublicApi,
        [.. Plan(ProbePhase.PublicApi).Steps.Select(static step => step.Id == Watched
            ? step with { Checkpoints = OperatorCheckpoint.Before | OperatorCheckpoint.After, ClientTimeout = TimeSpan.FromSeconds(630) }
            : step)]);

    private static Task<ProbeSessionRecord> Run(ProbePlan plan, FakeTransport transport, IOperatorConsole console) =>
        ProbeSession.RunAsync(plan, transport, Clock, SessionIdentity.None, console, CancellationToken.None);

    // Session

    [Fact]
    public async Task CheckpointsAreAskedInPlanOrderAroundTheirSteps()
    {
        var plan = WatchedPlan();
        var console = new FakeOperator();

        var record = await Run(plan, new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding), console);

        Assert.True(record.Completed);
        var expected = plan.Steps.SelectMany(static step => new[]
        {
            step.Checkpoints.HasFlag(OperatorCheckpoint.Before) ? $"{step.Id}:before" : null,
            step.Checkpoints.HasFlag(OperatorCheckpoint.After) ? $"{step.Id}:after" : null
        }).OfType<string>();
        Assert.Equal(expected, console.Checkpoints);
        Assert.Equal([$"{Watched}:before", $"{Watched}:after"], console.Checkpoints.Take(2));
        Assert.Equal(plan.Steps.Select(static step => step.Id), console.Dispatched);
    }

    [Fact]
    public async Task AnUnansweredBeforeCheckpointSendsNothing()
    {
        var plan = WatchedPlan();
        var transport = new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding);

        var record = await Run(plan, transport, new FakeOperator((step, timing) => timing == OperatorCheckpoint.Before ? null : "none"));

        Assert.Equal(Watched, record.StoppedAt);
        Assert.Equal(ProbeSession.CheckpointStop, record.StopReason);
        Assert.DoesNotContain(Watched, transport.Executed);
        var watched = record.Steps.Single(static step => step.Step.Id == Watched);
        Assert.Equal(StepClassification.Refused, watched.Classification);
        Assert.Equal("operator-checkpoint-not-confirmed", watched.Outcome!.DiagnosticCode);
        Assert.All(record.Steps.SkipWhile(static step => step.Step.Id != Watched).Skip(1),
            static step => Assert.Equal(StepClassification.NotRun, step.Classification));
    }

    [Fact]
    public async Task AnUnansweredAfterCheckpointKeepsTheResultAndSendsNothingMore()
    {
        var plan = Plan(ProbePhase.PublicApi);
        var transport = new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding);

        var record = await Run(plan, transport,
            new FakeOperator((step, timing) => step.Id == "p24-r0" && timing == OperatorCheckpoint.After ? null : "none"));

        Assert.Equal("p24-r0", record.StoppedAt);
        Assert.Equal(ProbeSession.CheckpointStop, record.StopReason);
        Assert.False(record.Completed);
        Assert.Equal("p24-r0", transport.Executed[^1]);
        Assert.Equal(StepClassification.Observed, record.Steps.Single(static step => step.Step.Id == "p24-r0").Classification);
        Assert.Equal(StepClassification.NotRun, record.Steps.Single(static step => step.Step.Id == "c24-r0-after").Classification);
    }

    [Fact]
    public async Task TheOperatorIsAskedAfterAnUnknownOutcomeAndTheStopStaysUnknown()
    {
        var plan = WatchedPlan();
        var console = new FakeOperator((_, _) => OperatorObservationText.DialogDismissed);
        var transport = new FakeTransport(ProbePhase.PublicApi, step => step.Id == Watched
            ? ProbeOutcome.Unknown("grpc:DeadlineExceeded", "untyped-rpc-failure")
            : TestSupport.Succeeding(step));

        var record = await Run(plan, transport, console);

        Assert.Equal(ProbeSession.UnknownOutcomeStop, record.StopReason);
        Assert.Equal([$"{Watched}:before", $"{Watched}:after"], console.Checkpoints);
        Assert.Equal(2, record.Steps.Single(static step => step.Step.Id == Watched).OperatorObservations.Count);
    }

    [Fact]
    public async Task ObservationsAndElapsedTimeReachBothRecords()
    {
        var plan = WatchedPlan();
        var record = await Run(plan, new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding),
            new FakeOperator((step, timing) => step.Id == "p25-chart-missing-silent"
                ? OperatorObservationText.DialogDismissed
                : "none"));

        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(record));
        var steps = document.RootElement.GetProperty("steps").EnumerateArray()
            .ToDictionary(static step => step.GetProperty("id").GetString()!);
        var chart = steps["p25-chart-missing-silent"];
        var watched = steps[Watched];
        var markdown = ProbeRecorder.ToMarkdown(record);

        Assert.Equal(ProbeRecorder.SchemaVersion, document.RootElement.GetProperty("schema_version").GetInt32());
        Assert.Equal(["before", "after"], watched.GetProperty("operator_checkpoints").EnumerateArray().Select(static t => t.GetString()));
        Assert.Equal(630, watched.GetProperty("client_timeout_seconds").GetInt64());
        Assert.Equal(0, watched.GetProperty("elapsed_ms").GetInt64());
        var observation = Assert.Single(chart.GetProperty("operator_observations").EnumerateArray());
        Assert.Equal("after", observation.GetProperty("timing").GetString());
        Assert.Equal(OperatorObservationText.DialogDismissed, observation.GetProperty("text").GetString());
        Assert.Empty(steps["s-collection"].GetProperty("operator_checkpoints").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, steps["s-collection"].GetProperty("client_timeout_seconds").ValueKind);
        Assert.Contains("Operator after the result: `dialog-dismissed`.", markdown, StringComparison.Ordinal);
        Assert.Contains("Operator before dispatch: `none`.", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRecordStatesTheInteractionModeOnlyWhenThePlanChangesIt()
    {
        var supplied = new InteractionModeSettings(Api.SaInteractionMode.Manual, Supplied: true);
        var withMode = await Run(ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest(), [], supplied),
            new FakeTransport(ProbePhase.Worker, TestSupport.Succeeding), new FakeOperator());
        var without = await Run(ProbePlan.Create(ProbePhase.Worker, TestSupport.SentinelManifest(), [25], supplied),
            new FakeTransport(ProbePhase.Worker, TestSupport.Succeeding), new FakeOperator());

        using var document = JsonDocument.Parse(ProbeRecorder.ToJson(withMode));
        var mode = document.RootElement.GetProperty("interaction_mode");
        Assert.Equal("Manual", mode.GetProperty("restore_sa_interaction_mode").GetString());
        Assert.True(mode.GetProperty("restore_supplied_by_operator").GetBoolean());
        Assert.Equal("Allow Application Interaction", mode.GetProperty("mp_dialog_interaction_mode").GetString());
        Assert.Contains("**Interaction mode.**", ProbeRecorder.ToMarkdown(withMode), StringComparison.Ordinal);

        using var none = JsonDocument.Parse(ProbeRecorder.ToJson(without));
        Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty("interaction_mode").ValueKind);
        Assert.DoesNotContain("**Interaction mode.**", ProbeRecorder.ToMarkdown(without), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(60, false)]
    [InlineData(61, true)]
    [InlineData(61, false)]
    public async Task ScratchJobCheckAcceptsOnlyAFreshConfirmationOrALicenseStop(int probe, bool before)
    {
        var phase = probe == 60 ? ProbePhase.PublicApi : ProbePhase.Worker;
        var plan = ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [probe]);
        var timing = before ? OperatorCheckpoint.Before : OperatorCheckpoint.After;
        foreach (var step in plan.Steps)
        {
            foreach (var invalid in new[] { "dialog-seen", "dialog-dismissed", "none registry-2", "none highlights-0", "none\nnone" })
                Assert.False(OperatorObservationText.TryNormalize(invalid, step, timing, out _));
            Assert.True(OperatorObservationText.TryNormalize("license-prompt-abort", step, timing, out var abort));
            Assert.Equal("license-prompt-abort", abort);
        }

        var first = plan.Steps[0];
        var prefix = Path.Combine(_root, $"001-{first.Id}-{FileOperatorConsole.TimingName(timing)}");
        var request = prefix + FileOperatorConsole.RequestSuffix;
        using var output = new StringWriter();
        var clock = new BetweenPolls(() =>
        {
            var instruction = File.ReadAllText(request);
            Assert.Contains("active scratch job", instruction, StringComparison.Ordinal);
            Assert.Contains("responsive", instruction, StringComparison.Ordinal);
            Assert.DoesNotContain("dialog-dismissed", instruction, StringComparison.Ordinal);
            File.WriteAllText(RequestedResponse(prefix), "none");
            return true;
        });
        var console = NewConsole(output, TimeSpan.FromSeconds(2), clock);
        Assert.Equal("none", await console.CheckpointAsync(first, timing, CancellationToken.None));
        clock.AssertAllActionsCompleted();
        Assert.DoesNotContain("dialog-dismissed", output.ToString(), StringComparison.Ordinal);

        var stale = Path.Combine(_root, $"002-{first.Id}-{FileOperatorConsole.TimingName(timing)}");
        await File.WriteAllTextAsync(stale + FileOperatorConsole.ResponseSuffix, "none");
        Assert.Null(await console.CheckpointAsync(first, timing, CancellationToken.None));
        Assert.False(File.Exists(stale + FileOperatorConsole.RequestSuffix));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public async Task WrongScratchJobAnswerStopsWithoutASecondAttempt(int probe)
    {
        var phase = probe == 60 ? ProbePhase.PublicApi : ProbePhase.Worker;
        var step = ProbePlan.Create(phase, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [probe]).Steps[^1];
        using var output = new StringWriter();
        var clock = new BetweenPolls(() =>
        {
            var response = RequestedResponse(Path.Combine(_root, $"001-{step.Id}-after"));
            File.WriteAllText(response, "dialog-dismissed");
            return true;
        }, () => throw new InvalidOperationException("A refused scratch-job answer must end the wait."));
        var console = NewConsole(output, TimeSpan.FromSeconds(2), clock);
        Assert.Null(await console.CheckpointAsync(step, OperatorCheckpoint.After, CancellationToken.None));
        Assert.Contains("scratch job not confirmed", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("dialog-dismissed", output.ToString(), StringComparison.Ordinal);
    }

    private static ProbePlan ScratchPlan(int probe) =>
        ProbePlan.Create(probe == 60 ? ProbePhase.PublicApi : ProbePhase.Worker, TestSupport.SentinelManifest(),
            [], InteractionModeSettings.Placeholder, [probe]);

    private static string RequestedResponse(string prefix)
    {
        const string label = "Response file: ";
        var request = File.ReadAllLines(prefix + FileOperatorConsole.RequestSuffix);
        var line = request.Single(static line => line.StartsWith(label, StringComparison.Ordinal));
        return Path.Combine(Path.GetDirectoryName(prefix)!, line[label.Length..]);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public async Task ScratchJobConfirmationIsSpecificToTheRequestEvenAcrossRuns(int probe)
    {
        var plan = ScratchPlan(probe);
        var seen = new HashSet<Guid>();
        foreach (var folder in new[] { "first", "second" })
        {
            var directory = Path.Combine(_root, folder);
            using var output = new StringWriter();
            var sequence = plan.Steps.SelectMany(static step =>
                new[] { (step, timing: OperatorCheckpoint.Before), (step, timing: OperatorCheckpoint.After) }).ToArray();
            var actions = sequence.Select((item, index) => (Func<bool>)(() =>
            {
                var prefix = FormattableString.Invariant($"{index + 1:D3}-{item.step.Id}-{FileOperatorConsole.TimingName(item.timing)}");
                var response = RequestedResponse(Path.Combine(directory, prefix));
                var name = Path.GetFileName(response);
                Assert.Equal(directory, Path.GetDirectoryName(response));
                Assert.StartsWith(prefix + "-", name, StringComparison.Ordinal);
                Assert.EndsWith(FileOperatorConsole.ResponseSuffix, name, StringComparison.Ordinal);
                Assert.True(Guid.TryParseExact(name[(prefix.Length + 1)..^FileOperatorConsole.ResponseSuffix.Length], "N", out var id));
                Assert.NotEqual(Guid.Empty, id);
                Assert.Contains(name, output.ToString(), StringComparison.Ordinal);
                var temporary = Path.Combine(directory, "response.tmp");
                File.WriteAllText(temporary, "NONE\r\n");
                File.Move(temporary, response);
                Assert.True(seen.Add(id));
                return true;
            })).ToArray();
            var clock = new BetweenPolls(actions);
            var console = new FileOperatorConsole(directory, output, TimeSpan.FromSeconds(2), clock, TimeSpan.FromMilliseconds(10));
            foreach (var (step, timing) in sequence)
                Assert.Equal("none", await console.CheckpointAsync(step, timing, CancellationToken.None));
            clock.AssertAllActionsCompleted();
            Assert.Contains("close the temporary file", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("Write one line to ", output.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public async Task AGuessAtTheOldAnswerNameCannotReleaseACall(int probe)
    {
        var plan = ScratchPlan(probe);
        var first = plan.Steps[0];
        using var output = new StringWriter();
        var clock = new BetweenPolls(() =>
        {
            File.WriteAllText(Path.Combine(_root, $"001-{first.Id}-before{FileOperatorConsole.ResponseSuffix}"), "none");
            return true;
        }, () =>
        {
            File.WriteAllText(Path.Combine(_root, FileOperatorConsole.OperatorStopFileName), string.Empty);
            return true;
        });
        var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding);
        var record = await Run(plan, transport, NewConsole(output, TimeSpan.FromSeconds(2), clock));
        Assert.Empty(transport.Executed);
        Assert.False(record.Completed);
        clock.AssertAllActionsCompleted();
    }

    [Theory]
    [InlineData(60, false)]
    [InlineData(61, false)]
    [InlineData(60, true)]
    [InlineData(61, true)]
    public async Task LateConfirmationCannotReleaseACallEvenWhenTheWallClockStandsStill(int probe, bool duringRead)
    {
        var plan = ScratchPlan(probe);
        var first = plan.Steps[0];
        using var output = new StringWriter();
        BetweenPolls? clock = null;
        clock = new BetweenPolls(() =>
        {
            File.WriteAllText(RequestedResponse(Path.Combine(_root, $"001-{first.Id}-before")), "none");
            clock!.ExpireOnPoll(duringRead);
            return true;
        }, () => throw new InvalidOperationException("The deadline has already elapsed."));
        var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding);
        var record = await Run(plan, transport, NewConsole(output, TimeSpan.FromSeconds(30), clock));
        Assert.Empty(transport.Executed);
        Assert.Equal(ProbeSession.CheckpointStop, record.StopReason);
        Assert.Contains("not answered in time", output.ToString(), StringComparison.Ordinal);
        clock.AssertStoppedBeforeLastAction();
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public async Task AClosedAnswerFileMayReportALicensePrompt(int probe)
    {
        var plan = ScratchPlan(probe);
        var first = plan.Steps[0];
        var temporary = Path.Combine(_root, "operator.tmp");
        using var output = new StringWriter();
        var clock = new BetweenPolls(() =>
        {
            var response = RequestedResponse(Path.Combine(_root, $"001-{first.Id}-before"));
            File.WriteAllText(temporary, "license-prompt-abort\r\n", System.Text.Encoding.UTF8);
            File.Move(temporary, response);
            return true;
        });
        var transport = new FakeTransport(plan.Phase, TestSupport.Succeeding);
        var record = await Run(plan, transport, NewConsole(output, TimeSpan.FromSeconds(2), clock));
        Assert.Empty(transport.Executed);
        Assert.Equal(ProbeSession.LicensePromptStop, record.StopReason);
        clock.AssertAllActionsCompleted();
    }

    private sealed class LockedAnswer : IDisposable
    {
        private SafeFileHandle? _handle;

        public void Hold(string path)
        {
            _handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            RandomAccess.Write(_handle, "none"u8, 0);
        }

        public void Dispose() => _handle?.Dispose();
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, true)]
    [InlineData(60, false)]
    [InlineData(61, false)]
    public async Task AnUnreadableConfirmationKeepsTheReceivedResultAndStops(int probe, bool directory)
    {
        var plan = ScratchPlan(probe);
        var first = plan.Steps[0];
        using var output = new StringWriter();
        using var locked = new LockedAnswer();
        var clock = new BetweenPolls(() =>
        {
            File.WriteAllText(RequestedResponse(Path.Combine(_root, $"001-{first.Id}-before")), "none\n");
            return true;
        }, () =>
        {
            var response = RequestedResponse(Path.Combine(_root, $"002-{first.Id}-after"));
            if (directory)
            {
                Directory.CreateDirectory(response);
            }
            else
            {
                locked.Hold(response);
            }

            return true;
        }, () => throw new InvalidOperationException("A read error must end this checkpoint."));
        var transport = new FakeTransport(plan.Phase, _ =>
            TestSupport.Outcome(ProbeOutcomeKind.Succeeded, ("collection_count", "3")) with
            {
                Outputs = [new OutputObservation(probe == 60 ? "total_count" : "Total Count", true)]
            });
        var record = await Run(plan, transport, NewConsole(output, TimeSpan.FromSeconds(2), clock));
        clock.AssertStoppedBeforeLastAction();
        Assert.Equal([first.Id], transport.Executed);
        Assert.False(record.Completed);
        Assert.Equal(ProbeSession.CheckpointStop, record.StopReason);
        Assert.Equal(first.Id, record.StoppedAt);
        var received = record.Steps[0];
        Assert.Equal(StepClassification.Observed, received.Classification);
        Assert.Equal(2, received.Outcome!.MpResultCode);
        Assert.Null(received.Outcome.Fact("collection_count"));
        Assert.Equal([new OperatorObservation(OperatorCheckpoint.Before, "none")], received.OperatorObservations);
        Assert.All(record.Steps.Skip(1), static step => Assert.Equal(StepClassification.NotRun, step.Classification));
        if (probe == 61)
            Assert.True(transport.Abandoned);
        Assert.DoesNotContain(_root, output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public async Task ScratchJobConfirmationMustBeOneCompleteLine(int probe)
    {
        var step = ScratchPlan(probe).Steps[0];
        var invalid = new[]
        {
            "no\rne", "none\r", "\nnone", "none\n\n", "none\r\n\r\n", " none", "none ", "none\0", "none\u0085", "", new string(' ', 4096) + "none"
        };
        foreach (var answer in invalid)
        {
            Assert.False(OperatorObservationText.TryNormalize(answer, step, OperatorCheckpoint.After, out _));
            var directory = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            using var output = new StringWriter();
            var clock = new BetweenPolls(() =>
            {
                File.WriteAllText(RequestedResponse(Path.Combine(directory, $"001-{step.Id}-after")), answer);
                return true;
            }, () => throw new InvalidOperationException("A malformed answer must end the wait."));
            var console = new FileOperatorConsole(directory, output, TimeSpan.FromSeconds(2), clock, TimeSpan.FromMilliseconds(10));
            Assert.Null(await console.CheckpointAsync(step, OperatorCheckpoint.After, CancellationToken.None));
            clock.AssertStoppedBeforeLastAction();
        }
    }

    // File console

    private const string ReplacementAnswer = "dialog-seen registry-2";

    private static ProbeStep AnyStep() => ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest()).Steps.Single(static step => step.Id == "p24-r0");

    private FileOperatorConsole NewConsole(StringWriter output, TimeSpan timeout, TimeProvider? clock = null) =>
        new(_root, output, timeout, clock ?? TimeProvider.System, TimeSpan.FromMilliseconds(10));

    [Fact]
    public async Task ScriptedPollsMeasureOnlyRequestedDelays()
    {
        var clock = new BetweenPolls(() => true);
        var start = clock.GetTimestamp();
        Assert.Equal(TimeSpan.Zero, clock.GetElapsedTime(start));
        var interval = TimeSpan.FromMilliseconds(10);
        await Task.Delay(interval, clock);
        clock.AssertAllActionsCompleted();
        Assert.Equal(interval, clock.GetElapsedTime(start));
    }

    // The file console requests a delay after each unsuccessful poll. Apply the next
    // operator action here, after the file operations have returned and before the next poll.
    private sealed class BetweenPolls(params Func<bool>[] actions) : TimeProvider
    {
        private const int SharingViolation = unchecked((int)0x80070020);
        private int _next;
        private long _elapsed;
        private int _expireAt;

        // Advance only by the scripted poll intervals. A slow file operation or
        // a delayed continuation on a busy runner is not operator time.
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        // Start the next poll at the deadline or cross it between the
        // samples bracketing the read. Leave the UTC clock unchanged.
        public void ExpireOnPoll(bool duringRead) => _expireAt = duringRead ? 2 : 1;

        public override long GetTimestamp()
        {
            if (_expireAt > 0 && --_expireAt == 0)
                _elapsed += 30 * TimestampFrequency;
            return _elapsed;
        }

        public void AssertAllActionsCompleted() => Assert.Equal(actions.Length, _next);

        public void AssertStoppedBeforeLastAction() => Assert.Equal(actions.Length - 1, _next);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            try
            {
                if (_next < actions.Length && actions[_next]())
                {
                    _next++;
                }
            }
            catch (IOException exception) when (exception.HResult == SharingViolation)
            {
                // Retry the operator's action on a Windows sharing violation.
                // The console's checkpoint deadline bounds both this wait and its own retries.
            }

            _elapsed += dueTime.Ticks;
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private static bool AnswerAfterRefusal(string path, string setAside, string refused, string replacement = ReplacementAnswer)
    {
        string text;
        try
        {
            text = File.ReadAllText(setAside);
        }
        catch (FileNotFoundException)
        {
            // The console may need another poll to move the refused answer.
            return false;
        }

        Assert.Equal(refused, text);
        Assert.False(File.Exists(path));
        File.WriteAllText(path, replacement);
        return true;
    }

    private sealed class ReadableResponse(string path) : IDisposable
    {
        private SafeFileHandle? _reader;

        public bool HoldForNextPoll()
        {
            // Sharing delete lets the console's move reach the occupied destination. Without it
            // the move would fail on this handle, and an overwriting move would go unnoticed.
            _reader = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return true;
        }

        public void Dispose() => _reader?.Dispose();
    }

    private async Task AnswerAsync(string fileName, string text)
    {
        await WaitForRequestAsync(fileName);
        await File.WriteAllTextAsync(Path.Combine(_root, fileName), text);
    }

    // The console writes the request file before it starts polling for the response.
    private async Task WaitForRequestAsync(string responseFileName)
    {
        var request = Path.Combine(_root,
            responseFileName.Replace(FileOperatorConsole.ResponseSuffix, FileOperatorConsole.RequestSuffix, StringComparison.Ordinal));
        for (var attempt = 0; attempt < 1000 && !File.Exists(request); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(File.Exists(request));
    }

    [Fact]
    public async Task TheLicenseAbortSignalEndsAPendingCheckpointAndIsSeenOutsideOne()
    {
        using var output = new StringWriter();
        var console = NewConsole(output, TimeSpan.FromSeconds(60));
        Assert.False(console.LicenseAbort.Raised);
        Assert.Contains(FileOperatorConsole.LicenseAbortFileName, output.ToString(), StringComparison.Ordinal);

        var pending = console.CheckpointAsync(AnyStep(), OperatorCheckpoint.After, CancellationToken.None);
        await WaitForRequestAsync("001-p24-r0-after.response.txt");

        // Only the signal's existence is read; its content never reaches a record.
        await File.WriteAllTextAsync(Path.Combine(_root, FileOperatorConsole.LicenseAbortFileName), TestSupport.Sentinel);
        Assert.Equal(OperatorObservationText.LicensePromptAbort, await pending);
        Assert.True(console.LicenseAbort.Raised);

        // Latched: removing the file does not lower it again.
        File.Delete(Path.Combine(_root, FileOperatorConsole.LicenseAbortFileName));
        Assert.True(console.LicenseAbort.Raised);
        Assert.DoesNotContain(TestSupport.Sentinel, output.ToString(), StringComparison.Ordinal);
        Assert.Equal(Path.Combine("out", FileOperatorConsole.DirectoryName, FileOperatorConsole.LicenseAbortFileName),
            FileOperatorConsole.LicenseAbortPath("out"));
    }

    [Fact]
    public async Task ACheckpointWhoseRequestFileCannotBeWrittenStopsWithoutAPathAndKeepsTheOutcome()
    {
        // The review's case: a request file of the same name already exists. The checkpoint is
        // unanswered, the session stops, and the step's own outcome stays in the record.
        using var output = new StringWriter();
        var console = NewConsole(output, TimeSpan.FromSeconds(60));
        await File.WriteAllTextAsync(Path.Combine(_root, "001-p02-value-after.request.txt"), "collision");
        var plan = WatchedPlan();

        var record = await ProbeSession.RunAsync(plan, new FakeTransport(plan.Phase, TestSupport.Succeeding), Clock, SessionIdentity.None,
            new BeforeAnswered(console), CancellationToken.None);

        Assert.Equal((ProbeSession.CheckpointStop, Watched), (record.StopReason, record.StoppedAt));
        Assert.Equal(ProbeOutcomeKind.Succeeded, record.Steps.Single(static step => step.Step.Id == Watched).Outcome!.Kind);
        Assert.Contains("its request file could not be written", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_root, output.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // Answers the before-dispatch checkpoint at once and hands the after-checkpoint to the file console.
    private sealed class BeforeAnswered(FileOperatorConsole files) : IOperatorConsole
    {
        public LicenseAbortSignal LicenseAbort => files.LicenseAbort;

        public OperatorStopSignal OperatorStop => files.OperatorStop;

        public void Dispatching(ProbeStep step, int ordinal, int count) => files.Dispatching(step, ordinal, count);

        public void Completed(ProbeStep step, int ordinal, int count, ProbeOutcome outcome, long elapsedMilliseconds) =>
            files.Completed(step, ordinal, count, outcome, elapsedMilliseconds);

        public Task<string?> CheckpointAsync(ProbeStep step, OperatorCheckpoint timing, CancellationToken cancellationToken) =>
            timing == OperatorCheckpoint.Before ? Task.FromResult<string?>(OperatorObservationText.None) : files.CheckpointAsync(step, timing, cancellationToken);
    }

    [Fact]
    public async Task TheFileConsoleWaitsForTheResponseFileAndNormalizesIt()
    {
        using var output = new StringWriter();
        var console = NewConsole(output, TimeSpan.FromSeconds(60));

        var pending = console.CheckpointAsync(AnyStep(), OperatorCheckpoint.Before, CancellationToken.None);
        await AnswerAsync("001-p24-r0-before.response.txt", "  Dialog-Dismissed   registry-0  \r\n");
        var answer = await pending;

        Assert.Equal("dialog-dismissed registry-0", answer);
        Assert.Contains("p24-r0 (probe 24)", await File.ReadAllTextAsync(Path.Combine(_root, "001-p24-r0-before.request.txt")), StringComparison.Ordinal);
        var text = output.ToString();
        Assert.Contains("OPERATOR CHECKPOINT 001-p24-r0-before: before dispatch of p24-r0.", text, StringComparison.Ordinal);
        Assert.Contains("001-p24-r0-before.response.txt", text, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TheFileConsoleTellsTheOperatorToLeaveAPlannedStallsDialogOpen()
    {
        using var output = new StringWriter();
        var console = NewConsole(output, TimeSpan.FromSeconds(60));
        var stall = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [],
            new InteractionModeSettings(Api.SaInteractionMode.Manual, Supplied: true), [26]).Steps[^1];

        console.Dispatching(AnyStep(), 1, 2);
        Assert.DoesNotContain("PLANNED STALL", output.ToString(), StringComparison.Ordinal);
        console.Dispatching(stall, 2, 2);
        var before = console.CheckpointAsync(stall, OperatorCheckpoint.Before, CancellationToken.None);
        await AnswerAsync("001-p26-zero-match-stall-before.response.txt", "none");
        await before;
        var after = console.CheckpointAsync(stall, OperatorCheckpoint.After, CancellationToken.None);
        await AnswerAsync("002-p26-zero-match-stall-after.response.txt", OperatorObservationText.DialogDismissed);

        Assert.Equal(OperatorObservationText.DialogDismissed, await after);
        Assert.Contains("PLANNED STALL p26-zero-match-stall: do not dismiss the SpatialAnalyzer dialog", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("do not dismiss that one until the step has returned",
            await File.ReadAllTextAsync(Path.Combine(_root, "001-p26-zero-match-stall-before.request.txt")), StringComparison.Ordinal);
        Assert.Contains("This planned stall has returned. The dialog it opened should still be open",
            await File.ReadAllTextAsync(Path.Combine(_root, "002-p26-zero-match-stall-after.request.txt")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedResponseIsSetAsideAndTheConsoleKeepsWaiting()
    {
        using var output = new StringWriter();
        var path = Path.Combine(_root, "001-p24-r0-after.response.txt");
        var setAside = Path.Combine(_root, "001-p24-r0-after.refused-1.txt");
        const string refused = @"dialog: saved to C:\Users\someone\file";
        var clock = new BetweenPolls(
            () =>
            {
                File.WriteAllText(path, refused);
                return true;
            },
            () => AnswerAfterRefusal(path, setAside, refused));
        var console = NewConsole(output, TimeSpan.FromSeconds(60), clock);

        var answer = await console.CheckpointAsync(AnyStep(), OperatorCheckpoint.After, CancellationToken.None);

        clock.AssertAllActionsCompleted();
        Assert.Equal(ReplacementAnswer, answer);
        Assert.Contains("response refused", output.ToString(), StringComparison.Ordinal);
    }

    // A probe 44 after-checkpoint answer must name exactly one highlight word; one that does not
    // is refused and set aside like any other refused answer.
    [Fact]
    public async Task AHighlightAnswerWithoutAHighlightWordIsSetAsideAndTheConsoleKeepsWaiting()
    {
        using var output = new StringWriter();
        var step = ProbePlan.Create(ProbePhase.PublicApi, TestSupport.SentinelManifest(), [], InteractionModeSettings.Placeholder, [44]).Steps
            .Single(static step => step.Id == "p44-objects-clear");
        var path = Path.Combine(_root, "001-p44-objects-clear-after.response.txt");
        var setAside = Path.Combine(_root, "001-p44-objects-clear-after.refused-1.txt");
        const string refused = "none";
        const string answer = "none highlight-not-shown";
        var clock = new BetweenPolls(
            () =>
            {
                File.WriteAllText(path, refused);
                return true;
            },
            () => AnswerAfterRefusal(path, setAside, refused, answer));
        var console = NewConsole(output, TimeSpan.FromSeconds(60), clock);

        var recorded = await console.CheckpointAsync(step, OperatorCheckpoint.After, CancellationToken.None);

        clock.AssertAllActionsCompleted();
        Assert.Equal(answer, recorded);
        Assert.Contains("response refused", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AResponseIsReadOnlyAfterItsWriterClosesIt()
    {
        using var output = new StringWriter();
        var path = Path.Combine(_root, "001-p24-r0-after.response.txt");
        Directory.CreateDirectory(_root);
        using var writer = new StreamWriter(new FileStream(path,
            FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
        // The prefix is itself a valid answer. Recording it on the first poll would end the checkpoint.
        await writer.WriteAsync(OperatorObservationText.DialogDismissed);
        await writer.FlushAsync();
        var clock = new BetweenPolls(() =>
        {
            writer.Write(" registry-0");
            writer.Close();
            return true;
        });
        var console = NewConsole(output, TimeSpan.FromSeconds(60), clock);

        var answer = await console.CheckpointAsync(AnyStep(), OperatorCheckpoint.After, CancellationToken.None);

        clock.AssertAllActionsCompleted();
        Assert.Equal("dialog-dismissed registry-0", answer);
    }

    [Fact]
    public async Task ARefusedResponseThatCannotBeSetAsideYetDoesNotFaultTheCheckpoint()
    {
        using var output = new StringWriter();
        var path = Path.Combine(_root, "001-p24-r0-after.response.txt");
        var setAside = Path.Combine(_root, "001-p24-r0-after.refused-1.txt");
        using var readableSource = new ReadableResponse(path);
        var clock = new BetweenPolls(
            () =>
            {
                File.WriteAllText(setAside, "taken");
                File.WriteAllText(path, "not an answer");
                return true;
            },
            // The first poll may have missed a locked answer. Keep the source readable
            // throughout the next poll while the destination is still occupied.
            readableSource.HoldForNextPoll,
            () =>
            {
                Assert.True(File.Exists(path));
                Assert.Equal("taken", File.ReadAllText(setAside));
                File.Delete(setAside);
                readableSource.Dispose();
                return true;
            },
            () => AnswerAfterRefusal(path, setAside, "not an answer"));
        var console = NewConsole(output, TimeSpan.FromSeconds(60), clock);

        var answer = await console.CheckpointAsync(AnyStep(), OperatorCheckpoint.After, CancellationToken.None);

        clock.AssertAllActionsCompleted();
        Assert.Equal(ReplacementAnswer, answer);
    }

    [Fact]
    public async Task AnUnansweredCheckpointTimesOutWithoutAnObservation()
    {
        using var output = new StringWriter();

        var answer = await NewConsole(output, TimeSpan.FromMilliseconds(100)).CheckpointAsync(AnyStep(), OperatorCheckpoint.After, CancellationToken.None);

        Assert.Null(answer);
        Assert.Contains("not answered in time", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancelledCheckpointReturnsWithoutAnObservation()
    {
        using var output = new StringWriter();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var answer = await NewConsole(output, TimeSpan.FromSeconds(30)).CheckpointAsync(AnyStep(), OperatorCheckpoint.After, cancellation.Token);

        Assert.Null(answer);
    }

    [Fact]
    public void ProgressLinesCarryIdentifiersKindsAndCodesOnly()
    {
        using var output = new StringWriter();
        var console = NewConsole(output, TimeSpan.FromSeconds(1));

        console.Dispatching(AnyStep(), 40, 70);
        console.Completed(AnyStep(), 40, 70, TestSupport.Outcome(ProbeOutcomeKind.MpFailed), 1234);

        // The first two lines, written when the console starts, say how to signal a license
        // prompt and how to stop the run without touching SpatialAnalyzer.
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("LICENSE PROMPT: ", lines[0], StringComparison.Ordinal);
        Assert.Contains(FileOperatorConsole.LicenseAbortFileName, lines[0], StringComparison.Ordinal);
        Assert.StartsWith("OPERATOR STOP: for other unexpected prompts, dialogs or hangs", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain("license prompt", lines[1], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not click, type or dismiss anything and copy no text: create checkpoints\\operator-stop.signal", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("[040/070] p24-r0 (probe 24): dispatched at ", lines[2], StringComparison.Ordinal);
        Assert.Equal("[040/070] p24-r0: MpFailed, MP code 3, 1234 ms.", lines[3]);
    }

    [Theory]
    [InlineData("none", "none")]
    [InlineData("NONE", "none")]
    [InlineData("none registry-2", "none registry-2")]
    [InlineData("dialog-seen", "dialog-seen")]
    [InlineData("Dialog-Dismissed  lines-shown", "dialog-dismissed lines-shown")]
    [InlineData("dialog-dismissed lines-not-shown registry-0", "dialog-dismissed lines-not-shown registry-0")]
    [InlineData("license-prompt-abort", "license-prompt-abort")]
    public void ValidObservationsAreNormalized(string raw, string expected)
    {
        Assert.True(OperatorObservationText.TryNormalize(raw, out var observation));
        Assert.Equal(expected, observation);
    }

    // Only the closed vocabulary is accepted, so no dialog text, machine or account name,
    // process id, license text or path can be recorded through a checkpoint.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonexistent")]
    [InlineData("ok")]
    [InlineData("dialog:")]
    [InlineData("dialog: Template Chart Not found")]
    [InlineData("none; seen on DESKTOP-SENTINEL by someone")]
    [InlineData("dialog-seen pid-4242")]
    [InlineData("license-prompt-abort lines-shown")]
    [InlineData("none lines-shown lines-shown")]
    [InlineData("dialog-seen registry-10")]
    [InlineData("dialog-dismissed lines-shown registry-1 registry-2")]
    [InlineData("license key ABCD-1234-EFGH")]
    [InlineData(@"none C:\Users\someone")]
    [InlineData("none\nlines-shown")]
    public void InvalidObservationsAreRefused(string raw)
    {
        Assert.False(OperatorObservationText.TryNormalize(raw, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALicensePromptAnswerStopsTheSessionAndNothingMoreIsSent(bool before)
    {
        var plan = WatchedPlan();
        var transport = new FakeTransport(ProbePhase.PublicApi, TestSupport.Succeeding);
        var console = new FakeOperator((step, timing) => step.Id == Watched &&
            timing == (before ? OperatorCheckpoint.Before : OperatorCheckpoint.After)
                ? OperatorObservationText.LicensePromptAbort
                : "none");

        var record = await Run(plan, transport, console);
        var step = record.Steps.Single(static step => step.Step.Id == Watched);

        Assert.Equal(ProbeSession.LicensePromptStop, record.StopReason);
        Assert.Equal(Watched, record.StoppedAt);
        Assert.Equal(before, !transport.Executed.Contains(Watched));
        Assert.Equal(before ? StepClassification.Refused : StepClassification.Observed, step.Classification);
        Assert.All(record.Steps.SkipWhile(static item => item.Step.Id != Watched).Skip(1),
            static item => Assert.Equal(StepClassification.NotRun, item.Classification));
    }
}
