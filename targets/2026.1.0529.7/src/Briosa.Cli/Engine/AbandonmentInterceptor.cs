using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Briosa.Cli.Engine;

/// <summary>
/// Every RPC on a <see cref="BriosaConnection"/> passes through here, discovery and MP
/// calls alike, so no call site can forget to report an abandoned call. When a call
/// fails, the guard decides whether it was abandoned: its stream was opened and its
/// response was not read to the end. The decision is made before the failure reaches
/// the caller, so whoever sees the failure also sees the connection marked. Only unary
/// calls exist on this channel; any other kind is refused rather than left unobserved.
/// This also records the client-observed status and duration for lifecycle results.
/// </summary>
internal sealed class AbandonmentInterceptor(SubmissionGuard guard) : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context, AsyncUnaryCallContinuation<TRequest, TResponse> continuation)
    {
        ArgumentNullException.ThrowIfNull(continuation);
        var startedBefore = guard.Started;
        var method = context.Method.FullName;
        var timing = LifecycleRequestTimings.Begin(method);
        AsyncUnaryCall<TResponse> call;
        try
        {
            call = continuation(request, context);
        }
        catch (Exception failure) when (timing is not null)
        {
            timing.Complete(failure);
            throw;
        }

        return new AsyncUnaryCall<TResponse>(ObserveAsync(call.ResponseAsync, startedBefore, method, timing),
            call.ResponseHeadersAsync, call.GetStatus, call.GetTrailers, call.Dispose);
    }

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context, BlockingUnaryCallContinuation<TRequest, TResponse> continuation) =>
        throw new NotSupportedException("Only asynchronous unary calls are observed on this channel.");

    public override AsyncServerStreamingCall<TResponse> AsyncServerStreamingCall<TRequest, TResponse>(TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncServerStreamingCallContinuation<TRequest, TResponse> continuation) =>
        throw new NotSupportedException("Only asynchronous unary calls are observed on this channel.");

    public override AsyncClientStreamingCall<TRequest, TResponse> AsyncClientStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncClientStreamingCallContinuation<TRequest, TResponse> continuation) =>
        throw new NotSupportedException("Only asynchronous unary calls are observed on this channel.");

    public override AsyncDuplexStreamingCall<TRequest, TResponse> AsyncDuplexStreamingCall<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncDuplexStreamingCallContinuation<TRequest, TResponse> continuation) =>
        throw new NotSupportedException("Only asynchronous unary calls are observed on this channel.");

    // The method name is recorded only as evidence of which call was abandoned, for the
    // texts that report it; it is the client's own method name, never server text.
    private async Task<TResponse> ObserveAsync<TResponse>(Task<TResponse> response, int startedBefore, string method,
        LifecycleRequestTimings.Request? timing)
    {
        try
        {
            var result = await response.ConfigureAwait(false);
            timing?.Complete();
            return result;
        }
        catch (Exception failure)
        {
            timing?.Complete(failure);
            guard.CallFailed(startedBefore);
            guard.NameAbandoned(method);
            throw;
        }
    }
}
