using System.Net;
using System.Net.Http;
using Briosa.Cli.Engine;

namespace Briosa.Cli.Tests;

/// <summary>
/// A permit to open one HTTP/2 stream belongs to one request and never outlives it. A
/// request that ends without a response, because it was cancelled before its stream
/// opened, cancelled between the grant and the send, or failed otherwise, leaves no
/// permit behind that a later request's resend could use.
/// </summary>
public sealed class SubmissionGuardTests
{
    private const string CancelledBeforeTheStreamOpens = "cancelled before the stream opens";
    private const string CancelledBetweenGrantAndSend = "cancelled between the grant and the send";
    private const string Failed = "failed";

    [Theory]
    [InlineData(CancelledBeforeTheStreamOpens, false)]
    [InlineData(CancelledBetweenGrantAndSend, false)]
    [InlineData(Failed, false)]
    [InlineData(CancelledBeforeTheStreamOpens, true)]
    [InlineData(CancelledBetweenGrantAndSend, true)]
    [InlineData(Failed, true)]
    public async Task ARequestThatEndsWithoutAStreamLeavesNoPermitForTheNextRequest(string ending, bool synchronous)
    {
        var guard = new SubmissionGuard();
        using var inner = new ScriptedHandler();
        using var handler = new SubmissionHandler(guard, inner);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        using var cancellation = new CancellationTokenSource();
        var granted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        inner.Behaviour = token =>
        {
            granted.TrySetResult();
            switch (ending)
            {
                case CancelledBeforeTheStreamOpens:
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("The token was not cancelled.");
                case CancelledBetweenGrantAndSend:
                    // The grant was made; the request waits for its connection and is cancelled.
                    Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)));
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("The token was not cancelled.");
                default:
                    throw new HttpRequestException("The connection failed before the stream opened.");
            }
        };
        if (ending == CancelledBeforeTheStreamOpens)
        {
            await cancellation.CancelAsync();
        }

        // Each task is awaited before the invoker is disposed.
#pragma warning disable CA2025
        var first = Task.Run(() => Send(invoker, synchronous, cancellation.Token));
#pragma warning restore CA2025
        if (ending == CancelledBetweenGrantAndSend)
        {
            await granted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await cancellation.CancelAsync();
        }

        await Assert.ThrowsAnyAsync<Exception>(() => first.WaitAsync(TimeSpan.FromSeconds(30)));

        // The next request opens its stream; a resend of it must find no permit.
        List<bool> opened = [];
        inner.Behaviour = _ =>
        {
            opened.Add(guard.TryOpenStream());
            opened.Add(guard.TryOpenStream());
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
#pragma warning disable CA2025
        using var response = await Task.Run(() => Send(invoker, synchronous, CancellationToken.None))
            .WaitAsync(TimeSpan.FromSeconds(30));
#pragma warning restore CA2025

        Assert.Equal([true, false], opened);
        Assert.True(guard.ResendBlocked);
    }

    [Fact]
    public async Task ARequestWhoseStreamOpenedKeepsItWhenItFailsLater()
    {
        var guard = new SubmissionGuard();
        using var inner = new ScriptedHandler();
        using var handler = new SubmissionHandler(guard, inner);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        inner.Behaviour = _ =>
        {
            Assert.True(guard.TryOpenStream());
            throw new HttpRequestException("The response never came.");
        };
        await Assert.ThrowsAsync<HttpRequestException>(() => Send(invoker, synchronous: false, CancellationToken.None));

        List<bool> opened = [];
        inner.Behaviour = _ =>
        {
            opened.Add(guard.TryOpenStream());
            opened.Add(guard.TryOpenStream());
            return new HttpResponseMessage(HttpStatusCode.OK);
        };
        using var response = await Send(invoker, synchronous: false, CancellationToken.None);

        Assert.Equal([true, false], opened);
    }

    [Fact]
    public void EachRequestThatGetsAResponseUsesExactlyItsOwnPermit()
    {
        var guard = new SubmissionGuard();
        using var inner = new ScriptedHandler();
        using var handler = new SubmissionHandler(guard, inner);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        List<bool> opened = [];
        inner.Behaviour = _ =>
        {
            opened.Add(guard.TryOpenStream());
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        for (var request = 0; request < 3; request++)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:1/");
            using var response = invoker.Send(message, CancellationToken.None);
        }

        Assert.Equal([true, true, true], opened);
        Assert.False(guard.TryOpenStream());
    }

    private static async Task<HttpResponseMessage> Send(HttpMessageInvoker invoker, bool synchronous,
        CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:1/");
        // The synchronous path is under test too.
#pragma warning disable CA1849
        return synchronous
            ? invoker.Send(message, cancellationToken)
            : await invoker.SendAsync(message, cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1849
    }

    // Stands in for SocketsHttpHandler: whatever the test scripts it to do with a request.
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public Func<CancellationToken, HttpResponseMessage> Behaviour { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(Behaviour(cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Behaviour(cancellationToken);
    }
}
