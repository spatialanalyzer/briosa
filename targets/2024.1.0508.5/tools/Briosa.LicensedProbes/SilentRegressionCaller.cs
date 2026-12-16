using System.Diagnostics.CodeAnalysis;
using Briosa.Server.Security;
using Google.Protobuf;
using Grpc.Core;

namespace Briosa.LicensedProbes;

/// <summary>One generated public RPC, its shipped identity and the typed outputs its result must hold.</summary>
internal sealed class SilentRegressionOperation<TRequest, TResult>(
    OperationDescriptor descriptor,
    Func<CallInvoker, TRequest, CallOptions, AsyncUnaryCall<TResult>> call,
    Func<TResult, MpExecutionDetails?> execution,
    params string[] outputs)
    where TRequest : class, IMessage<TRequest>
    where TResult : class, IMessage<TResult>
{
    public string OperationId => descriptor.OperationId;

    public string FullyQualifiedMethod => descriptor.FullyQualifiedMethod;

    // Written out here instead of read from the server's own output contract, so that a changed
    // contract contradicts the sweep instead of moving it.
    public IReadOnlyList<string> Outputs => outputs;

    public AsyncUnaryCall<TResult> Call(CallInvoker invoker, TRequest request, CallOptions options) =>
        call(invoker, request, options);

    public MpExecutionDetails? Execution(TResult result) => execution(result);
}

/// <summary>
/// Sends one public call at a time. Each call has its own deadline, is sent once, and either returns a
/// complete result or ends the sweep with one fixed decision. It never retries, falls back or reads a
/// message text.
/// </summary>
internal sealed class SilentRegressionCaller(
    CallInvoker invoker,
    TimeSpan callTimeout,
    Func<bool>? stopRequested,
    CancellationToken cancellationToken)
{
    private const int MpSuccess = 2;
    private const int MpPartialSuccess = 4;

    /// <summary>The reason not to send anything more, or null while the sweep may go on.</summary>
    public SilentRegressionDecision? StopDecision()
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return SilentRegressionDecision.CancelledBeforeCall;
        }

        return RequestedStop();
    }

    public async Task<TResult> CallAsync<TRequest, TResult>(
        SilentRegressionOperation<TRequest, TResult> operation, TRequest request)
        where TRequest : class, IMessage<TRequest>
        where TResult : class, IMessage<TResult>
    {
        if (StopDecision() is { } stop)
        {
            throw new SilentRegressionStopException(stop);
        }

        TResult result;
        Status status;
        Metadata trailers;
        try
        {
            var options = new CallOptions(deadline: DateTime.UtcNow.Add(callTimeout), cancellationToken: cancellationToken);
            using var call = operation.Call(invoker, request, options);
            result = await call.ResponseAsync.ConfigureAwait(false);
            status = call.GetStatus();
            trailers = call.GetTrailers();
        }
        catch (RpcException exception)
        {
            throw new SilentRegressionStopException(ClassifyFailure(exception, operation.OperationId, operation.Outputs));
        }

        // The server never delivers a result together with a failed status or its error trailer. Where
        // both arrive, neither one is trusted.
        if (status.StatusCode != StatusCode.OK || trailers.Get(PublicOutcomes.ErrorTrailerName) is not null)
        {
            throw new SilentRegressionStopException(SilentRegressionDecision.ExecutionContradictory);
        }

        if (ClassifyReply(operation.Execution(result), result, operation.Outputs) is { } contradiction)
        {
            throw new SilentRegressionStopException(contradiction);
        }

        return result;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "A stop check that cannot answer counts as raised, and its message is never kept.")]
    private SilentRegressionDecision? RequestedStop()
    {
        try
        {
            return stopRequested?.Invoke() == true ? SilentRegressionDecision.StopRequested : null;
        }
        catch (Exception)
        {
            return SilentRegressionDecision.StopCheckFailed;
        }
    }

    // A gRPC OK alone proves nothing: the execution record must show MP code 2 and every expected
    // output as retrieved, and the typed result must hold each of them.
    private static SilentRegressionDecision? ClassifyReply(
        MpExecutionDetails? execution, IMessage result, IReadOnlyList<string> outputs)
    {
        if (execution is { State: MpExecutionState.PartialSuccess, HasMpResultCode: true, MpResultCode: MpPartialSuccess })
        {
            return SilentRegressionDecision.PartialSuccess;
        }

        if (execution is not { State: MpExecutionState.Succeeded, HasMpResultCode: true, MpResultCode: MpSuccess })
        {
            return SilentRegressionDecision.ExecutionContradictory;
        }

        return RetrievedAll(execution, outputs) && outputs.All(output => Holds(result, output))
            ? null
            : SilentRegressionDecision.OutputContradictory;
    }

    // The server writes one row for each output, in the order of the operation's outputs, and gives a
    // diagnostic code only to a row whose output was not retrieved.
    private static bool RetrievedAll(MpExecutionDetails execution, IReadOnlyList<string> outputs) =>
        execution.OutputRetrievals.Select(static row => row.FieldName).SequenceEqual(outputs, StringComparer.Ordinal) &&
        execution.OutputRetrievals.All(static row => row is { State: OutputRetrievalState.Retrieved, HasDiagnosticCode: false });

    // Every list this sweep reads was filled by the sweep, so an empty one is a missing output.
    private static bool Holds(IMessage result, string output)
    {
        var field = result.Descriptor.FindFieldByName(output);
        return field is not null && (field.IsRepeated
            ? ((System.Collections.IList)field.Accessor.GetValue(result)).Count > 0
            : field.Accessor.HasValue(result));
    }

    private static SilentRegressionDecision ClassifyFailure(RpcException exception, string operationId, IReadOnlyList<string> outputs)
    {
        var trailers = exception.Trailers.GetAll(PublicOutcomes.ErrorTrailerName).ToArray();
        if (trailers.Length != 1)
        {
            return SilentRegressionDecision.OutcomeUnknown;
        }

        try
        {
            return Classify(exception.StatusCode, OperationError.Parser.ParseFrom(trailers[0].ValueBytes), operationId, outputs);
        }
        catch (InvalidProtocolBufferException)
        {
            return SilentRegressionDecision.OutcomeUnknown;
        }
    }

    // The shared classification reads the kind and the disposition. A claim that the MP did not start,
    // or that it completed, is kept only when the error names this operation and its execution record
    // agrees. Anything else leaves the outcome unknown.
    private static SilentRegressionDecision Classify(
        StatusCode status, OperationError error, string operationId, IReadOnlyList<string> outputs)
    {
        var execution = error.MpExecution;
        var (decision, agrees) = PublicOutcomes.Classify(error) switch
        {
            ProbeOutcomeKind.NotStarted => (SilentRegressionDecision.NotStarted, execution is null),
            ProbeOutcomeKind.ArgumentRejected => (SilentRegressionDecision.ArgumentRejected,
                error.ExecutionDisposition == ExecutionDisposition.NotStarted &&
                execution is null or { State: MpExecutionState.ArgumentRejected }),
            ProbeOutcomeKind.MpFailed => (SilentRegressionDecision.MpFailed,
                execution is { State: MpExecutionState.Failed, HasMpResultCode: true } and not { MpResultCode: MpSuccess }),
            ProbeOutcomeKind.OutputRetrievalFailed => (SilentRegressionDecision.OutputNotRetrieved,
                status == StatusCode.DataLoss && ConfirmsMissingOutput(error, outputs)),
            // The shared classification leaves every internal failure unknown. For this one the server
            // reports the complete record of the MP, so it is no longer unknown whether the MP ran.
            ProbeOutcomeKind.Indeterminate when IsResultMappingFailure(error) => (SilentRegressionDecision.ResultNotMapped,
                status == StatusCode.DataLoss && IsCompletedMp(execution) && RetrievedAll(execution, outputs)),
            _ => (SilentRegressionDecision.OutcomeUnknown, true)
        };
        return agrees && error.OperationId == operationId ? decision : SilentRegressionDecision.OutcomeUnknown;
    }

    private static bool ConfirmsMissingOutput(OperationError error, IReadOnlyList<string> outputs)
    {
        var execution = error.MpExecution;
        if (outputs.Count == 0 || !IsCompletedMp(execution) || string.IsNullOrWhiteSpace(error.DiagnosticCode) ||
            !execution.OutputRetrievals.Select(static row => row.FieldName).SequenceEqual(outputs, StringComparer.Ordinal))
        {
            return false;
        }

        var rows = execution.OutputRetrievals;
        // A rejected response frame retains the MP code but no per-getter diagnostic.
        if (error is { Kind: OperationFailureKind.OutputRetrievalFailure, DiagnosticCode: "worker-output-encoding-rejected" } &&
            rows.All(static row => row is { State: OutputRetrievalState.Failed, HasDiagnosticCode: false }))
        {
            return true;
        }

        var fault = error.Kind == OperationFailureKind.SdkCallFaulted;
        if (fault && error.DiagnosticCode != "sdk-output-getter-faulted")
        {
            return false;
        }

        return rows.Any(static row => row.State == OutputRetrievalState.Failed) && rows.All(row => row.State switch
        {
            OutputRetrievalState.Retrieved => !row.HasDiagnosticCode,
            OutputRetrievalState.Failed when fault => row.DiagnosticCode is
                "sdk-output-getter-faulted" or "sdk-output-retrieval-failed" or "worker-output-encoding-rejected",
            OutputRetrievalState.Failed => row.DiagnosticCode == error.DiagnosticCode,
            _ => false
        });
    }

    private static bool IsCompletedMp([NotNullWhen(true)] MpExecutionDetails? execution) => execution
        is { State: MpExecutionState.Succeeded, MpResultCode: MpSuccess }
        or { State: MpExecutionState.PartialSuccess, MpResultCode: MpPartialSuccess };

    private static bool IsResultMappingFailure(OperationError error) => error is
    {
        Kind: OperationFailureKind.Internal,
        DiagnosticCode: "result-mapping-failed",
        ExecutionDisposition: ExecutionDisposition.Completed
    };
}
