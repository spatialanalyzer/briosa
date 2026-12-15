using System.Buffers.Binary;
using System.Net;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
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

    [Fact]
    public async Task KeepsTheResultOfEachPointConstructedBeforeAStop()
    {
        var points = 0;
        var fake = new SilentRegressionFakeServer
        {
            Fail = call => call.Request is Api.ConstructPointInWorkingCoordinatesRequest && ++points == 3
                ? SilentRegressionFailures.Untyped(StatusCode.DeadlineExceeded) : null
        };

        var report = await SilentRegressionSweepTests.RunAsync(fake);

        Assert.Equal(3, points);
        Assert.Equal(
            [
                SilentRegressionDecision.Accepted, SilentRegressionDecision.Accepted, SilentRegressionDecision.OutcomeUnknown,
                SilentRegressionDecision.NotReached, SilentRegressionDecision.NotReached, SilentRegressionDecision.NotReached
            ],
            report.Records.Where(static record => record.Step.Category == SilentRegressionCategory.PointConstruction).Select(static record => record.Decision));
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
        // Synthetic combinations of server fields. Test complete producer envelopes separately.
        { OperationFailureKind.PolicyDenied, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.Overloaded, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.Validation, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.SdkCallFaulted, ExecutionDisposition.NotStarted, 0, 0, nameof(SilentRegressionDecision.NotStarted) },
        { OperationFailureKind.SdkArgumentRejected, ExecutionDisposition.NotStarted, MpExecutionState.ArgumentRejected, 0, nameof(SilentRegressionDecision.ArgumentRejected) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, 3, nameof(SilentRegressionDecision.MpFailed) },
        { OperationFailureKind.MpFailure, ExecutionDisposition.Completed, MpExecutionState.Failed, -1, nameof(SilentRegressionDecision.MpFailed) },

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
        // Construct Collection has no output whose retrieval could fail.
        { OperationFailureKind.OutputRetrievalFailure, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutcomeUnknown) },
        { OperationFailureKind.SdkCallFaulted, ExecutionDisposition.Completed, MpExecutionState.Succeeded, 2, nameof(SilentRegressionDecision.OutcomeUnknown) },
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

    // The first call with several outputs, so that the rows of its record have an order.
    private static int FirstPointRead { get; } =
        StepOfEachCall.TakeWhile(static step => step.Category != SilentRegressionCategory.PointCoordinates).Count();

    [Theory]
    [InlineData("getter", 2)]
    [InlineData("getter", 4)]
    [InlineData("fault", 2)]
    [InlineData("fault", 4)]
    [InlineData("encoding", 2)]
    [InlineData("encoding", 4)]
    [InlineData("wrong status", 2)]
    [InlineData("wrong code", 3)]
    [InlineData("wrong order", 2)]
    [InlineData("missing row", 2)]
    [InlineData("diagnostic on retrieved row", 2)]
    [InlineData("failed row without diagnostic", 2)]
    [InlineData("all retrieved", 2)]
    public async Task AGetterFailureNeedsEvidenceOnTheExpectedOutput(string example, int code)
    {
        var report = await StopAtAsync(FirstPointRead, call =>
        {
            var diagnostic = example switch
            {
                "fault" => "sdk-output-getter-faulted",
                "encoding" => "worker-output-encoding-rejected",
                _ => "sdk-output-retrieval-failed"
            };
            var execution = SilentRegressionShipped.Succeeded(call.Method);
            execution.State = code == 4 ? MpExecutionState.PartialSuccess : MpExecutionState.Succeeded;
            execution.MpResultCode = code;
            var rows = execution.OutputRetrievals;
            Assert.Equal(4, rows.Count);
            if (example == "encoding")
            {
                foreach (var row in rows)
                    row.State = OutputRetrievalState.Failed;
            }
            else if (example != "all retrieved")
            {
                rows[1].State = OutputRetrievalState.Failed;
                rows[1].DiagnosticCode = diagnostic;
            }
            switch (example)
            {
                case "wrong order": SilentRegressionFaults.Replace(rows, rows.Reverse()); break;
                case "missing row": rows.RemoveAt(3); break;
                case "diagnostic on retrieved row": rows[0].DiagnosticCode = diagnostic; break;
                case "failed row without diagnostic": rows[1].ClearDiagnosticCode(); break;
            }
            return SilentRegressionFailures.Trailer(example == "wrong status" ? StatusCode.FailedPrecondition : StatusCode.DataLoss,
                new OperationError
                {
                    Kind = example == "fault" ? OperationFailureKind.SdkCallFaulted : OperationFailureKind.OutputRetrievalFailure,
                    OperationId = call.OperationId,
                    DiagnosticCode = diagnostic,
                    ExecutionDisposition = ExecutionDisposition.Completed,
                    MpExecution = execution
                }.ToByteArray());
        });

        SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[FirstPointRead].Position,
            example is "getter" or "fault" or "encoding" ? SilentRegressionDecision.OutputNotRetrieved : SilentRegressionDecision.OutcomeUnknown);
    }

    /// <summary>MP state and code that the server can report with a result it could not map.</summary>
    [Theory]
    [InlineData(MpExecutionState.Succeeded, 2)]
    [InlineData(MpExecutionState.PartialSuccess, 4)]
    public async Task KeepsAResultTheServerCouldNotMapApartFromAnUnknownOutcome(MpExecutionState state, int code)
    {
        foreach (var index in Enumerable.Range(0, StepOfEachCall.Count).Where(static index =>
            SilentRegressionShipped.Outputs(StepOfEachCall[index].FullyQualifiedMethod).Count > 0))
        {
            var report = await StopAtAsync(index, call =>
            {
                var execution = SilentRegressionShipped.Succeeded(call.Method);
                (execution.State, execution.MpResultCode) = (state, code);
                return SilentRegressionShipped.ResultMappingFailure(call.Method, execution);
            });

            SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[index].Position, SilentRegressionDecision.ResultNotMapped);
            Assert.Equal(SilentRegressionStatus.Failed, report.Status);
        }
    }

    /// <summary>One difference from the failure that the server reports for a result it could not map.</summary>
    public static TheoryData<string> MappingContradictions =>
    [
        "another status", "another diagnostic code", "another kind", "no failed retrieval", "another operation", "not started", "outcome unknown", "unspecified disposition",
        "no execution", "failed", "another MP code", "no MP code", "code of a partial success", "row missing", "row twice", "rows reordered",
        "row not retrieved", "row with a diagnostic code", "another output"
    ];

    [Theory]
    [MemberData(nameof(MappingContradictions))]
    public async Task DoesNotTrustAMappingFailureThatContradictsItself(string contradiction)
    {
        var report = await StopAtAsync(FirstPointRead, call =>
        {
            var shipped = SilentRegressionShipped.ResultMappingFailure(call.Method, SilentRegressionShipped.Succeeded(call.Method));
            var error = OperationError.Parser.ParseFrom(Assert.Single(shipped.Trailers).ValueBytes);
            var rows = error.MpExecution.OutputRetrievals;
            var status = shipped.StatusCode;
            switch (contradiction)
            {
                case "another status": status = StatusCode.Internal; break;
                case "another diagnostic code": error.DiagnosticCode = "worker-output-shape-invalid"; break;
                case "another kind": error.Kind = OperationFailureKind.WorkerFailure; break;
                case "no failed retrieval": error.Kind = OperationFailureKind.OutputRetrievalFailure; break;
                case "another operation": error.OperationId = "analysis_operations.get_number_of_collections"; break;
                case "not started": error.ExecutionDisposition = ExecutionDisposition.NotStarted; break;
                case "outcome unknown": error.ExecutionDisposition = ExecutionDisposition.StartedOutcomeUnknown; break;
                case "unspecified disposition": error.ExecutionDisposition = ExecutionDisposition.Unspecified; break;
                case "no execution": error.MpExecution = null; break;
                case "failed": error.MpExecution.State = MpExecutionState.Failed; break;
                case "another MP code": error.MpExecution.MpResultCode = 3; break;
                case "no MP code": error.MpExecution.ClearMpResultCode(); break;
                case "code of a partial success": error.MpExecution.MpResultCode = 4; break;
                case "row missing": rows.RemoveAt(3); break;
                case "row twice": rows.Add(rows[3].Clone()); break;
                case "rows reordered": SilentRegressionFaults.Replace(rows, rows.Reverse()); break;
                case "row not retrieved": rows[1].State = OutputRetrievalState.Failed; break;
                case "row with a diagnostic code": rows[1].DiagnosticCode = "sdk-output-retrieval-failed"; break;
                default: rows[1].FieldName = "total_count"; break;
            }

            return SilentRegressionFailures.Trailer(status, error.ToByteArray());
        });

        SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[FirstPointRead].Position, SilentRegressionDecision.OutcomeUnknown);
    }

    [Theory]
    [InlineData(StatusCode.Unknown)]
    [InlineData(StatusCode.Cancelled)]
    [InlineData(StatusCode.DataLoss)]
    public async Task DoesNotAcceptAReplyWhoseCallDidNotEndWithOk(StatusCode status)
    {
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            await AssertFinishEndsAsync(index, new Status(status, SilentRegressionFailures.PrivateText));
        }
    }

    // The server adds this trailer only to a call that it fails.
    [Fact]
    public async Task DoesNotAcceptAReplyWithAnErrorTrailer()
    {
        byte[][] trailers =
        [
            [], [0x0A, 0xFF],
            new OperationError { Kind = OperationFailureKind.MpFailure, ExecutionDisposition = ExecutionDisposition.Completed }.ToByteArray()
        ];
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            await AssertFinishEndsAsync(index, Status.DefaultSuccess, trailers[index % trailers.Length]);
        }

        await AssertFinishEndsAsync(FirstChange, Status.DefaultSuccess, trailers);
    }

    [Fact]
    public async Task AcceptsATrailerThatReportsNoError()
    {
        var fake = new SilentRegressionFakeServer { Finish = static _ => (Status.DefaultSuccess, [new("other-bin", new byte[] { 1 })]) };

        Assert.Equal(SilentRegressionStatus.Passed, (await SilentRegressionSweepTests.RunAsync(fake)).Status);
    }

    // The fake has its status and trailers ready at any time. This is the client library itself, with a
    // handler that answers in memory.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadsTheTrailersOfTheClientLibrary(bool hasError)
    {
        using var handler = new ReplyHandler(hasError);
        using var channel = GrpcChannel.ForAddress("http://127.0.0.1", new GrpcChannelOptions { HttpHandler = handler });
        var caller = new SilentRegressionCaller(channel.CreateCallInvoker(), Timeout, null, CancellationToken.None);

        var call = caller.CallAsync(SilentRegressionOperations.GetNumberOfCollections, new Api.GetNumberOfCollectionsRequest());

        if (hasError)
        {
            var stop = await Assert.ThrowsAsync<SilentRegressionStopException>(() => call);
            Assert.Equal(SilentRegressionDecision.ExecutionContradictory, stop.Decision);
        }
        else
        {
            Assert.Equal(2, (await call).TotalCount);
        }

        Assert.Equal(1, handler.Requests);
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
    public static TheoryData<string> OutputGaps =>
        ["unreported", "reported twice", "renamed", "failed", "not attempted", "unspecified", "with a diagnostic code", "absent value"];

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
                        case "with a diagnostic code": retrieval.DiagnosticCode = "sdk-output-retrieval-failed"; break;
                        default: reply.Descriptor.FindFieldByName(output).Accessor.Clear(reply); break;
                    }
                }, SilentRegressionDecision.OutputContradictory);
            }
        }
    }

    [Fact]
    public async Task DoesNotAcceptOutputsInAnotherOrder()
    {
        for (var index = 0; index < StepOfEachCall.Count; index++)
        {
            if (SilentRegressionShipped.Outputs(StepOfEachCall[index].FullyQualifiedMethod).Count > 1)
            {
                await AssertReplyEndsAsync(index, static reply =>
                {
                    var rows = Execution(reply).OutputRetrievals;
                    (rows[0], rows[1]) = (rows[1], rows[0]);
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

    private static async Task<SilentRegressionReport> StopAtAsync(int index, Func<SilentRegressionCall, Exception> failure)
    {
        var fake = Failing(index, failure);

        var report = await SilentRegressionSweepTests.RunAsync(fake);

        Assert.Equal(index + 1, fake.Calls.Count);
        return report;
    }

    private static async Task AssertFinishEndsAsync(int index, Status status, params byte[][] trailers)
    {
        var metadata = SilentRegressionFailures.Trailer(status.StatusCode, trailers).Trailers;
        var fake = new SilentRegressionFakeServer { Finish = call => call.Index == index ? (status, metadata) : (Status.DefaultSuccess, []) };

        var report = await SilentRegressionSweepTests.RunAsync(fake);

        Assert.Equal(index + 1, fake.Calls.Count);
        Assert.Equal(SilentRegressionStatus.Uncertain, report.Status);
        SilentRegressionSweepTests.AssertStoppedAt(report, StepOfEachCall[index].Position, SilentRegressionDecision.ExecutionContradictory);
    }

    private static SilentRegressionFakeServer Failing(int index, Func<SilentRegressionCall, Exception> failure) =>
        new() { Fail = call => call.Index == index ? failure(call) : null };

    private static MpExecutionDetails Execution(IMessage reply) =>
        (MpExecutionDetails)reply.Descriptor.FindFieldByName("execution").Accessor.GetValue(reply);

    /// <summary>Answers one call with a complete result, and with or without an error trailer.</summary>
    private sealed class ReplyHandler(bool hasError) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var message = new Api.GetNumberOfCollectionsResult
            {
                TotalCount = 2,
                Execution = SilentRegressionShipped.Succeeded(request.RequestUri!.AbsolutePath)
            }.ToByteArray();
            var frame = new byte[5 + message.Length];
            BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), message.Length);
            message.CopyTo(frame, 5);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20, Content = new ByteArrayContent(frame) };
            response.Content.Headers.ContentType = new("application/grpc");
            response.TrailingHeaders.Add("grpc-status", "0");
            if (hasError)
            {
                response.TrailingHeaders.Add("briosa-operation-error-bin", Convert.ToBase64String([0x10, 0x0A]));
            }

            return Task.FromResult(response);
        }
    }
}
