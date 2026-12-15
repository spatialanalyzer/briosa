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
        try
        {
            var options = new CallOptions(deadline: DateTime.UtcNow.Add(callTimeout), cancellationToken: cancellationToken);
            using var call = operation.Call(invoker, request, options);
            result = await call.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException exception)
        {
            throw new SilentRegressionStopException(ClassifyFailure(exception, operation.OperationId));
        }

        if (ClassifyReply(operation.Execution(result), result, operation.Outputs) is { } contradiction)
        {
            throw new SilentRegressionStopException(contradiction);
        }

        return result;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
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

    // A gRPC OK alone proves nothing: the execution record must show MP code 2, with every expected
    // output retrieved exactly once and no other, and the typed result must hold each of them.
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

        var complete = execution.OutputRetrievals.Count == outputs.Count &&
            outputs.All(output =>
                execution.OutputRetrievals.Count(item =>
                    item.FieldName == output && item.State == OutputRetrievalState.Retrieved) == 1 &&
                Holds(result, output));
        return complete ? null : SilentRegressionDecision.OutputContradictory;
    }

    // Every list this sweep reads was filled by the sweep, so an empty one is a missing output.
    private static bool Holds(IMessage result, string output)
    {
        var field = result.Descriptor.FindFieldByName(output);
        return field is not null && (field.IsRepeated
            ? ((System.Collections.IList)field.Accessor.GetValue(result)).Count > 0
            : field.Accessor.HasValue(result));
    }

    private static SilentRegressionDecision ClassifyFailure(RpcException exception, string operationId)
    {
        var trailers = exception.Trailers.GetAll(PublicOutcomes.ErrorTrailerName).ToArray();
        if (trailers.Length != 1)
        {
            return SilentRegressionDecision.OutcomeUnknown;
        }

        try
        {
            return Classify(OperationError.Parser.ParseFrom(trailers[0].ValueBytes), operationId);
        }
        catch (InvalidProtocolBufferException)
        {
            return SilentRegressionDecision.OutcomeUnknown;
        }
    }

    // The shared classification reads the kind and the disposition. A claim that the MP did not start,
    // or that it completed, is kept only when the error names this operation and its execution record
    // agrees. Anything else leaves the outcome unknown.
    private static SilentRegressionDecision Classify(OperationError error, string operationId)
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
                execution is { State: MpExecutionState.Succeeded or MpExecutionState.PartialSuccess }),
            _ => (SilentRegressionDecision.OutcomeUnknown, true)
        };
        return agrees && error.OperationId == operationId ? decision : SilentRegressionDecision.OutcomeUnknown;
    }
}
