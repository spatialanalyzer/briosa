using Google.Protobuf;
using Grpc.Core;
using Api = global::Briosa;

namespace Briosa.LicensedProbes.Tests;

/// <summary>
/// How the Silent regression sweep (#619) ends when a call fails, when a reply is incomplete or when
/// the caller stops it. Each ending has one decision, and nothing is sent after it.
/// </summary>
public sealed class SilentRegressionOutcomeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    // The call that constructs the first scratch collection: step 4, the first one that changes the job.
    private const int FirstChange = 4;

    private static IReadOnlyList<SilentRegressionStep> StepOfEachCall => SilentRegressionSweepTests.StepOfEachCall;

    [Fact]
    public async Task SendsNothingAfterAnyCallWhoseOutcomeIsUnknown()
    {
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            var failing = index;
            var fake = Failing(index, static _ => SilentRegressionFailures.Untyped(StatusCode.DeadlineExceeded));

            var report = await SilentRegressionSweepTests.RunAsync(fake);

            Assert.Equal(failing + 1, fake.Calls.Count);
            Assert.Equal(SilentRegressionStatus.Uncertain, report.Status);
            SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[failing].Position, SilentRegressionDecision.OutcomeUnknown);
        }
    }

    [Theory]
    [InlineData(StatusCode.Cancelled)]
    [InlineData(StatusCode.Unavailable)]
    [InlineData(StatusCode.Internal)]
    [InlineData(StatusCode.InvalidArgument)]
    [InlineData(StatusCode.PermissionDenied)]
    public async Task TreatsAnyUntypedStatusAsUnknown(StatusCode status) =>
        await AssertEndsAsync(_ => SilentRegressionFailures.Untyped(status), SilentRegressionDecision.OutcomeUnknown);

    [Fact]
    public async Task TreatsAnExceptionFromTheInvokerAsUnknown()
    {
        await AssertEndsAsync(static _ => new OperationCanceledException(SilentRegressionFailures.PrivateText), SilentRegressionDecision.OutcomeUnknown);
        await AssertEndsAsync(static _ => new InvalidOperationException(SilentRegressionFailures.PrivateText), SilentRegressionDecision.OutcomeUnknown);
    }

    /// <summary>Kind, disposition, execution state (none is 0), MP code (none is 0) and the decision.</summary>
    public static TheoryData<OperationFailureKind, ExecutionDisposition, MpExecutionState, int, string> TypedFailures { get; } = new()
    {
        // What the server reports.
        { OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.Overloaded, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.Validation, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.SdkCallFaulted, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.SdkArgumentRejected, ExecutionDisposition.NotStarted, MpExecutionState.ArgumentRejected, 0, nameof(SilentRegressionDecision.ArgumentRejected) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.MpFailed) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, -1, nameof(SilentRegressionDecision.MpFailed) },
        { OperationFailureKind.OutputRetrievalFailure, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutputNotRetrieved) },
        { OperationFailureKind.SdkCallFaulted, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutputNotRetrieved) },
        { OperationFailureKind.ExecuteStepRejected, ExecutionDisposition.StartedOutcomeUnknown, MpExecutionState.ExecuteStepRejected, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpResultRetrievalFailure, ExecutionDisposition.StartedOutcomeUnknown, MpExecutionState.ResultUnavailable, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.WorkerWatchdogTimeout, ExecutionDisposition.StartedOutcomeUnknown, 0, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.CallerCancelled, ExecutionDisposition.StartedOutcomeUnknown, 0, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },

        // Contradictions, and values this build does not know.
        { OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.SdkArgumentRejected, ExecutionDisposition.NotStarted, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.SdkArgumentRejected, ExecutionDisposition.Completed, MpExecutionState.ArgumentRejected, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, 0, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, 2, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 3, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.OutputRetrievalFailure, ExecutionDisposition.Completed, 0, 0, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.OutputRetrievalFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.Internal, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Unspecified, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.MpFailure, (ExecutionDisposition)99, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.OutcomeUnknown) }
    };

    [Theory]
    [MemberData(nameof(TypedFailures))]
    public async Task KeepsATypedFailureApartFromAnUnknownOutcome(
        OperationFailureKind kind, ExecutionDisposition disposition, MpExecutionState state, int code, string decision)
    {
        var execution = state == 0 ? null : new MpExecutionDetails { State = state };
        if (execution is not null && code != 0)
        {
            execution.MpResultCode = code;
        }

        await AssertEndsAsync(call => SilentRegressionFailures.Typed(call.OperationId, kind, disposition, execution),
            Enum.Parse<SilentRegressionDecision>(decision));
    }

    [Fact]
    public async Task TreatsAnUnreadableTrailerAsUnknown()
    {
        var typed = new OperationError
        {
            OperationId = "construction_operations.construct_collection",
            Kind = OperationFailureKind.PolicyDenied,
            ExecutionDisposition = ExecutionDisposition.NotStarted
        }.ToByteArray();

        // The control: this trailer alone proves that nothing started.
        await AssertEndsAsync(_ => SilentRegressionFailures.Trailer(StatusCode.PermissionDenied, typed), SilentRegressionDecision.NotStarted);
        await AssertEndsAsync(_ => SilentRegressionFailures.Trailer(StatusCode.PermissionDenied, typed, typed), SilentRegressionDecision.OutcomeUnknown);
        await AssertEndsAsync(static _ => SilentRegressionFailures.Trailer(StatusCode.PermissionDenied, [0x0A, 0xFF]), SilentRegressionDecision.OutcomeUnknown);
        await AssertEndsAsync(static _ => SilentRegressionFailures.Trailer(StatusCode.PermissionDenied, []), SilentRegressionDecision.OutcomeUnknown);
        await AssertEndsAsync(static _ => SilentRegressionFailures.Typed("variables.set_boolean_variable",
            OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted), SilentRegressionDecision.OutcomeUnknown);
    }

    [Theory]
    [InlineData(MpExecutionState.PartialSuccess, 4, nameof(SilentRegressionDecision.PartialSuccess))]
    [InlineData(MpExecutionState.PartialSuccess, 2, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.PartialSuccess, null, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Succeeded, 4, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Succeeded, 3, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Succeeded, 0, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Succeeded, null, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Failed, 2, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.ResultUnavailable, 2, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData(MpExecutionState.Unspecified, 2, nameof(SilentRegressionDecision.ExecutionContradictory))]
    [InlineData((MpExecutionState)99, 2, nameof(SilentRegressionDecision.ExecutionContradictory))]
    public async Task AcceptsOnlyASucceededExecutionWithCodeTwo(MpExecutionState state, int? code, string decision)
    {
        var expected = Enum.Parse<SilentRegressionDecision>(decision);
        await AssertEveryReplyEndsAsync(reply =>
        {
            var execution = Execution(reply);
            execution.State = state;
            execution.ClearMpResultCode();
            if (code is { } value)
            {
                execution.MpResultCode = value;
            }
        }, expected);
    }

    [Fact]
    public async Task DoesNotAcceptAReplyWithoutExecutionDetails() =>
        await AssertEveryReplyEndsAsync(static reply => reply.Descriptor.FindFieldByName("execution").Accessor.Clear(reply),
            SilentRegressionDecision.ExecutionContradictory);

    [Fact]
    public async Task DoesNotAcceptAnOutputTheOperationDoesNotHave() =>
        await AssertEveryReplyEndsAsync(static reply => Execution(reply).OutputRetrievals.Add(
            new OutputRetrievalDetails { FieldName = SilentRegressionFailures.PrivateText, State = OutputRetrievalState.Retrieved }),
            SilentRegressionDecision.OutputContradictory);

    /// <summary>The ways in which one output of an otherwise successful reply can be missing.</summary>
    public static TheoryData<string> OutputGaps => ["unreported", "reported twice", "renamed", "failed", "not attempted", "unspecified", "absent value"];

    [Theory]
    [MemberData(nameof(OutputGaps))]
    public async Task DoesNotAcceptAReplyThatLacksAnyOneOutput(string gap)
    {
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            foreach (var output in SilentRegressionShipped.Outputs(StepOfEachCall[index].FullyQualifiedMethod))
            {
                await AssertReplyEndsAsync(index, reply =>
                {
                    var retrievals = Execution(reply).OutputRetrievals;
                    var retrieval = retrievals.Single(item => item.FieldName == output);
                    switch (gap)
                    {
                        case "unreported": retrievals.Remove(retrieval); break;
                        case "reported twice": retrievals.Add(retrieval.Clone()); break;
                        case "renamed": retrieval.FieldName += "_2"; break;
                        case "failed": retrieval.State = OutputRetrievalState.Failed; break;
                        case "not attempted": retrieval.State = OutputRetrievalState.NotAttempted; break;
                        case "unspecified": retrieval.State = OutputRetrievalState.Unspecified; break;
                        default: reply.Descriptor.FindFieldByName(output).Accessor.Clear(reply); break;
                    }
                }, SilentRegressionDecision.OutputContradictory);
            }
        }
    }

    [Fact]
    public async Task SendsNothingOnceTheCallersStopCheckIsRaised()
    {
        // At the last index every call was sent, so only the check after the last call can see the stop.
        for (var index = 0; index <= StepOfEachCall.Count; index++)
        {
            var allowed = index;
            var fake = new SilentRegressionFakeServer();

            var report = await SilentRegressionSweep.RunAsync(fake, Timeout, () => fake.Calls.Count >= allowed);

            Assert.Equal(allowed, fake.Calls.Count);
            Assert.Equal(SilentRegressionStatus.Stopped, report.Status);
            if (allowed < StepOfEachCall.Count)
            {
                SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[allowed].Position, SilentRegressionDecision.StopRequested);
            }
            else
            {
                Assert.Equal(SilentRegressionDecision.StopRequested, report.Decision);
                Assert.All(report.Records, static record => Assert.Equal(SilentRegressionStatus.Passed, record.Status));
            }
        }
    }

    [Fact]
    public async Task TreatsAStopCheckThatThrowsAsRaised()
    {
        var fake = new SilentRegressionFakeServer();

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout,
            () => fake.Calls.Count < FirstChange ? false : throw new InvalidOperationException(SilentRegressionFailures.PrivateText));

        Assert.Equal(FirstChange, fake.Calls.Count);
        Assert.Equal(SilentRegressionStatus.Stopped, report.Status);
        SilentRegressionSweepTests.AssertStoppedAt(report, 4, SilentRegressionDecision.StopCheckFailed);
    }

    [Fact]
    public async Task SendsNothingWithACancelledToken()
    {
        var fake = new SilentRegressionFakeServer();

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, cancellationToken: new CancellationToken(canceled: true));

        Assert.Empty(fake.Calls);
        Assert.Equal(SilentRegressionStatus.Stopped, report.Status);
        SilentRegressionSweepTests.AssertStoppedAt(report, 1, SilentRegressionDecision.CancelledBeforeCall);
    }

    [Fact]
    public async Task KeepsACancellationDuringACallApartFromOneBeforeIt()
    {
        // The call ends as cancelled: whether its MP ran is not known.
        using var duringCall = new CancellationTokenSource();
        var cancelled = Failing(FirstChange, _ =>
        {
            duringCall.Cancel();
            return SilentRegressionFailures.Untyped(StatusCode.Cancelled);
        });
        var unknown = await SilentRegressionSweep.RunAsync(cancelled, Timeout, cancellationToken: duringCall.Token);
        Assert.Equal(FirstChange + 1, cancelled.Calls.Count);
        SilentRegressionSweepTests.AssertStoppedAt(unknown, 4, SilentRegressionDecision.OutcomeUnknown);

        // The call still delivers its result: it counts, and the next one is not sent.
        using var late = new CancellationTokenSource();
        var answered = new SilentRegressionFakeServer { During = call => { if (call.Index == FirstChange) { late.Cancel(); } } };
        var stopped = await SilentRegressionSweep.RunAsync(answered, Timeout, cancellationToken: late.Token);
        Assert.Equal(FirstChange + 1, answered.Calls.Count);
        SilentRegressionSweepTests.AssertStoppedAt(stopped, 5, SilentRegressionDecision.CancelledBeforeCall);
    }

    [Fact]
    public async Task TellsEachStepBeforeItsFirstCallAndAfterItsLast()
    {
        var fake = new SilentRegressionFakeServer();
        var told = new List<(SilentRegressionRecord Record, int Calls)>();

        await SilentRegressionSweep.RunAsync(fake, Timeout, progress: record => told.Add((record, fake.Calls.Count)));

        Assert.Equal(SilentRegressionSweep.Steps.SelectMany(static step => new[]
        {
            (new SilentRegressionRecord(step, SilentRegressionDecision.Started), StepOfEachCall.Count(item => item.Position < step.Position)),
            (new SilentRegressionRecord(step, SilentRegressionDecision.Accepted), StepOfEachCall.Count(item => item.Position <= step.Position))
        }), told);
    }

    [Theory]
    [InlineData(nameof(SilentRegressionDecision.Started), 0)]
    [InlineData(nameof(SilentRegressionDecision.Accepted), 1)]
    public async Task SendsNothingOnceTheProgressSinkFails(string failing, int callsOfTheStep)
    {
        var fake = new SilentRegressionFakeServer();
        var told = 0;

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, progress: record =>
        {
            told++;
            if (record.Step.Position == 4 && record.Decision.ToString() == failing)
            {
                throw new InvalidOperationException(SilentRegressionFailures.PrivateText);
            }
        });

        Assert.Equal(FirstChange + callsOfTheStep, fake.Calls.Count);
        Assert.Equal(SilentRegressionStatus.Stopped, report.Status);
        Assert.Equal(SilentRegressionDecision.ProgressSinkFailed, report.Decision);
        // The outcome of a call that was sent is kept, and a failed sink is not told again.
        Assert.Equal(callsOfTheStep == 0 ? SilentRegressionDecision.ProgressSinkFailed : SilentRegressionDecision.Accepted, report.Records[3].Decision);
        Assert.Equal(SilentRegressionDecision.NotReached, report.Records[4].Decision);
        Assert.Equal(7 + callsOfTheStep, told);
    }

    [Fact]
    public async Task AFailedSinkDoesNotHideAnUnknownOutcome()
    {
        var fake = Failing(FirstChange, static _ => SilentRegressionFailures.Untyped(StatusCode.Unavailable));

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, progress: static record =>
        {
            if (record.Status == SilentRegressionStatus.Uncertain)
            {
                throw new InvalidOperationException(SilentRegressionFailures.PrivateText);
            }
        });

        SilentRegressionSweepTests.AssertStoppedAt(report, 4, SilentRegressionDecision.OutcomeUnknown);
    }

    [Fact]
    public async Task RejectsAnUnboundedCallBeforeSendingAnything()
    {
        var fake = new SilentRegressionFakeServer();

        await Assert.ThrowsAsync<ArgumentNullException>(static () => SilentRegressionSweep.RunAsync(null!, Timeout));
        foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromTicks(-1), System.Threading.Timeout.InfiniteTimeSpan, TimeSpan.FromMinutes(2) + TimeSpan.FromTicks(1) })
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => SilentRegressionSweep.RunAsync(fake, timeout));
        }

        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void GivesEveryDecisionOneStatusAndOnlyAcceptancePasses()
    {
        var statuses = Enum.GetValues<SilentRegressionDecision>().ToLookup(SilentRegressionDecisions.StatusOf);

        Assert.Equal([SilentRegressionDecision.Accepted], statuses[SilentRegressionStatus.Passed]);
        Assert.Equal([SilentRegressionDecision.ExecutionContradictory, SilentRegressionDecision.OutcomeUnknown], statuses[SilentRegressionStatus.Uncertain]);
        Assert.Equal([SilentRegressionDecision.NotReached], statuses[SilentRegressionStatus.NotRun]);
        Assert.Equal([SilentRegressionDecision.Started], statuses[SilentRegressionStatus.Running]);
        Assert.Equal(SilentRegressionStatus.Uncertain, SilentRegressionDecisions.StatusOf((SilentRegressionDecision)99));
    }

    // Fails the first call that changes the job. The failure's private text must not reach a record.
    private static async Task AssertEndsAsync(Func<SilentRegressionCall, Exception> failure, SilentRegressionDecision expected)
    {
        var fake = Failing(FirstChange, failure);
        var told = new List<SilentRegressionRecord>();

        var report = await SilentRegressionSweep.RunAsync(fake, Timeout, progress: told.Add);

        Assert.Equal(FirstChange + 1, fake.Calls.Count);
        SilentRegressionSweepTests.AssertStoppedAt(report, 4, expected);
        Assert.DoesNotContain("Private", report + string.Concat(report.Records) + string.Concat(told), StringComparison.Ordinal);
    }

    private static async Task AssertEveryReplyEndsAsync(Action<IMessage> alter, SilentRegressionDecision expected)
    {
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            await AssertReplyEndsAsync(index, alter, expected);
        }
    }

    private static async Task AssertReplyEndsAsync(int index, Action<IMessage> alter, SilentRegressionDecision expected)
    {
        var fake = new SilentRegressionFakeServer
        {
            Alter = (call, reply) =>
            {
                if (call.Index == index)
                {
                    alter(reply);
                }
            }
        };

        var report = await SilentRegressionSweepTests.RunAsync(fake);

        Assert.Equal(index + 1, fake.Calls.Count);
        SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[index].Position, expected);
    }

    private static SilentRegressionFakeServer Failing(int index, Func<SilentRegressionCall, Exception> failure) =>
        new() { Fail = call => call.Index == index ? failure(call) : null };

    private static MpExecutionDetails Execution(IMessage reply) =>
        (MpExecutionDetails)reply.Descriptor.FindFieldByName("execution").Accessor.GetValue(reply);
}
