using System.Text.Json.Nodes;
using Briosa.Cli.Engine;
using Google.Protobuf;
using Grpc.Core;
using static Briosa.Cli.Tests.SdkLifecycleCommandTests;
using Application = Briosa.Cli.Tests.ApplicationLifecycleCommandTests;

namespace Briosa.Cli.Tests;

/// <summary>
/// A caller's cancellation of a lifecycle command is reported from the caller's token,
/// not from whichever status the gRPC client reported. Every cancellation here happens
/// at a fixed point: after the changing request returned and before the CLI reads its
/// outcome (the engine's after-send hook), or while the server holds a state read, which
/// it never answers.
/// </summary>
public sealed class LifecycleCallerCancellationTests
{
    private const string Recover = Sdk + "RecoverSpatialAnalyzerSdk";
    private const string CancelledBeforeSendGuidance = "The lifecycle request was cancelled before transport hand-off.";

    /// <summary>Every changing command, the bare status its request ends with, and whether the caller cancelled.</summary>
    public static TheoryData<string, StatusCode, bool> BareStatuses()
    {
        var data = new TheoryData<string, StatusCode, bool>();
        foreach (var command in Changes.Keys)
        {
            foreach (var status in new[] { StatusCode.Cancelled, StatusCode.Internal, StatusCode.Unavailable })
            {
                data.Add(command, status, true);
                data.Add(command, status, false);
            }
        }

        return data;
    }

    // The changing method of each command, and the arguments that reach it.
    private static readonly Dictionary<string, (string Method, Func<FakeBriosaServer, string[]> Arguments)> Changes = new()
    {
        ["start-spatial-analyzer-sdk"] = (Start, server => Arguments("start-spatial-analyzer-sdk", server)),
        ["connect-to-spatial-analyzer"] = (Connect, server => Arguments("connect-to-spatial-analyzer", server, 7)),
        ["reconnect-to-spatial-analyzer"] = (Reconnect, server => Arguments("reconnect-to-spatial-analyzer", server, 7)),
        ["recover-spatial-analyzer-sdk"] = (Recover, server => Arguments("recover-spatial-analyzer-sdk", server, 7)),
        ["stop-spatial-analyzer-sdk"] = (Stop, server => Arguments("stop-spatial-analyzer-sdk", server, 7)),
        [Application.LaunchCommand] = (Application.Launch, server => Application.Arguments(Application.LaunchCommand, server)),
        [Application.CloseCommand] = (Application.Close, server => Application.Arguments(Application.CloseCommand, server,
            "--expected-application-generation", "7"))
    };

    [Theory]
    [MemberData(nameof(BareStatuses))]
    public async Task ABareStatusAfterHandOffIsReportedAsTheCallersCancellation(string command, StatusCode status,
        bool cancelled)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var (method, arguments) = Changes[command];
        server.Reply = call => call.Path == method ? FakeReply.Status(status) : PrerequisiteRead(call, command);
        using var caller = new CancellationTokenSource();
        var environment = TestEnvironment.Shared.Environment with
        {
            AfterSend = token =>
            {
                Assert.False(token.IsCancellationRequested);
                if (cancelled)
                {
                    caller.Cancel();
                }
            }
        };

        var run = await CliRun.RunAsync(arguments(server), environment, caller.Token);

        var observed = ProtocolJson.StatusName(status);
        Assert.Equal(16, run.ExitCode);
        Assert.Equal("lifecycle_outcome_unknown", run.Outcome);
        Assert.Equal("transport", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal(cancelled ? "transport-cancelled" : ProtocolJson.TransportCode(status), run.DiagnosticCode);
        Assert.Contains("(" + run.DiagnosticCode + ")", run.StandardError, StringComparison.Ordinal);
        // The status the client observed is recorded as it was.
        Assert.Equal(method, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Equal(observed, run.Envelope["transport"]!["status"]!.GetValue<string>());
        var change = Assert.Single(run.Data["grpc_requests"]!.AsArray(),
            request => request!["method"]!.GetValue<string>() == method)!;
        Assert.Equal(observed, change["status"]!.GetValue<string>());
        AssertUnknownFacts(run);
        Assert.Single(server.Calls, call => call.Path == method);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("typed-refusal")]
    [InlineData("typed-withdrawal")]
    [InlineData("malformed")]
    public async Task AnSdkReplyThatArrivedKeepsItsOutcomeWhenTheCallerCancelsAfterIt(string reply)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var refused = new SpatialAnalyzerSdkLifecycleError
        {
            Rpc = "StopSpatialAnalyzerSdk", DiagnosticCode = "sdk-generation-stale",
            Kind = SpatialAnalyzerSdkLifecycleFailureKind.StateConflict,
            RecoveryGuidance = LifecycleRecoveryGuidance.RefreshState, State = State()
        };
        var withdrawn = new SpatialAnalyzerSdkLifecycleError
        {
            Rpc = "StopSpatialAnalyzerSdk", DiagnosticCode = SdkLifecycleResult.RequestWithdrawnCode,
            Kind = SpatialAnalyzerSdkLifecycleFailureKind.CallerCancelled,
            RecoveryGuidance = LifecycleRecoveryGuidance.None, State = State()
        };
        var stopped = State(SpatialAnalyzerSdkState.Stopped);
        stopped.StateRevision = 18;
        var answer = reply switch
        {
            "ok" => FakeReply.Ok(new StopSpatialAnalyzerSdkResponse { State = stopped }),
            "typed-refusal" => SdkError(StatusCode.Aborted, refused),
            "typed-withdrawal" => SdkError(StatusCode.Cancelled, withdrawn),
            _ => FakeReply.WithTrailers(StatusCode.Internal, (SdkLifecycleResult.ErrorTrailer, "/w=="))
        };
        server.Reply = call => call.Path == Stop ? answer : SdkRead(State());

        var run = await RunCancelledAfterSendAsync(Arguments("stop-spatial-analyzer-sdk", server, 7));

        var (exitCode, source, code) = reply switch
        {
            "ok" => (0, null, null),
            "typed-refusal" => (13, "server", "sdk-generation-stale"),
            "typed-withdrawal" => (16, "server", SdkLifecycleResult.RequestWithdrawnCode),
            _ => (16, "cli", "lifecycle-evidence-conflict")
        };
        Assert.Equal(exitCode, run.ExitCode);
        Assert.Equal(source, run.Envelope["failure"]?["source"]?.GetValue<string>());
        Assert.Equal(code, run.DiagnosticCode);
        Assert.Equal(reply == "ok" ? "OK" : reply == "typed-refusal" ? "ABORTED" : reply == "malformed" ? "INTERNAL" : "CANCELLED",
            run.Envelope["transport"]!["status"]!.GetValue<string>());
        Assert.True(RequestSent(run));
        Assert.Single(server.Calls, call => call.Path == Stop);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("typed-withdrawal")]
    [InlineData("malformed")]
    public async Task AnApplicationReplyThatArrivedKeepsItsOutcomeWhenTheCallerCancelsAfterIt(string reply)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var withdrawn = new SpatialAnalyzerLifecycleError
        {
            Rpc = "LaunchSpatialAnalyzer", DiagnosticCode = "application-lifecycle-request-withdrawn",
            Kind = SpatialAnalyzerLifecycleFailureKind.CallerCancelled,
            RecoveryGuidance = LifecycleRecoveryGuidance.None, State = Application.NotRunning()
        };
        var answer = reply switch
        {
            "ok" => FakeReply.Ok(new LaunchSpatialAnalyzerResponse { State = Application.Running() }),
            "typed-withdrawal" => FakeReply.WithTrailers(StatusCode.Cancelled,
                (ApplicationLifecycleResult.ErrorTrailer, Convert.ToBase64String(withdrawn.ToByteArray()))),
            _ => FakeReply.WithTrailers(StatusCode.Internal, (ApplicationLifecycleResult.ErrorTrailer, "/w=="))
        };
        server.Reply = call => call.Path == Application.Launch ? answer : SdkRead(State());

        var run = await RunCancelledAfterSendAsync(Application.Arguments(Application.LaunchCommand, server));

        var (exitCode, source, code) = reply switch
        {
            "ok" => (0, null, null),
            "typed-withdrawal" => (16, "server", "application-lifecycle-request-withdrawn"),
            _ => (16, "cli", "lifecycle-evidence-conflict")
        };
        Assert.Equal(exitCode, run.ExitCode);
        Assert.Equal(source, run.Envelope["failure"]?["source"]?.GetValue<string>());
        Assert.Equal(code, run.DiagnosticCode);
        Assert.True(RequestSent(run));
        Assert.Single(server.Calls, call => call.Path == Application.Launch);
    }

    [Theory]
    [InlineData("start-spatial-analyzer-sdk", Read, true)]
    [InlineData("start-spatial-analyzer-sdk", Read, false)]
    [InlineData("connect-to-spatial-analyzer", App, true)]
    [InlineData("connect-to-spatial-analyzer", App, false)]
    [InlineData("connect-to-spatial-analyzer", Read, true)]
    [InlineData("connect-to-spatial-analyzer", Read, false)]
    [InlineData("reconnect-to-spatial-analyzer", App, true)]
    [InlineData("reconnect-to-spatial-analyzer", App, false)]
    [InlineData("reconnect-to-spatial-analyzer", Read, true)]
    [InlineData("reconnect-to-spatial-analyzer", Read, false)]
    [InlineData("recover-spatial-analyzer-sdk", Read, true)]
    [InlineData("recover-spatial-analyzer-sdk", Read, false)]
    [InlineData("stop-spatial-analyzer-sdk", Read, true)]
    [InlineData("stop-spatial-analyzer-sdk", Read, false)]
    public async Task AStateReadTheCallerCancelsBeforeAChangeIsACancellationBeforeSend(string command, string read,
        bool cancelled)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var (method, arguments) = Changes[command];
        using var caller = new CancellationTokenSource();
        var held = HoldOrFail(server, read, cancelled, call => PrerequisiteRead(call, command));

        var pending = CliRun.RunAsync(arguments(server), cancellationToken: caller.Token);
        if (cancelled)
        {
            await held.WaitAsync(TimeSpan.FromSeconds(30));
            await caller.CancelAsync();
        }

        var run = await pending;
        if (cancelled)
        {
            AssertCancelledRead(run, read);
            Assert.Equal([CancelledBeforeSendGuidance], Guidance(run));
        }
        else
        {
            AssertFailedRead(run, read);
        }

        Assert.False(RequestSent(run));
        Assert.Equal("not_accepted", run.Data["request"]!["acceptance"]!.GetValue<string>());
        Assert.DoesNotContain(server.Calls, call => call.Path == method);
    }

    [Theory]
    [InlineData(Read, true)]
    [InlineData(Read, false)]
    [InlineData(App, true)]
    [InlineData(App, false)]
    public async Task ALifecycleStatusReadTheCallerCancelsIsACancellationBeforeSend(string read, bool cancelled)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        using var caller = new CancellationTokenSource();
        var held = HoldOrFail(server, read, cancelled, call => call.Path == App ? ApplicationRead() : SdkRead(State()));

        var pending = CliRun.RunAsync(["lifecycle", "status", "--endpoint", server.Endpoint], cancellationToken: caller.Token);
        if (cancelled)
        {
            await held.WaitAsync(TimeSpan.FromSeconds(30));
            await caller.CancelAsync();
        }

        var run = await pending;
        if (cancelled)
        {
            // As a cancelled discovery read reports it: no guidance.
            AssertCancelledRead(run, read);
            Assert.Empty(Guidance(run));
        }
        else
        {
            AssertFailedRead(run, read);
        }

        Assert.Null(run.Data["request"]);
        // A completed SDK read stays in the result when the application read that follows it fails.
        Assert.Equal(read == App, run.Data["sdk_state"] is not null);
    }

    /// <summary>Every state read before a change, and a status other than CANCELLED for it.</summary>
    public static TheoryData<string, string, StatusCode> PrerequisiteReadStatuses()
    {
        var data = new TheoryData<string, string, StatusCode>();
        foreach (var (command, read) in new[]
        {
            ("start-spatial-analyzer-sdk", Read), ("connect-to-spatial-analyzer", App), ("connect-to-spatial-analyzer", Read),
            ("reconnect-to-spatial-analyzer", App), ("reconnect-to-spatial-analyzer", Read),
            ("recover-spatial-analyzer-sdk", Read), ("stop-spatial-analyzer-sdk", Read)
        })
        {
            data.Add(command, read, StatusCode.Internal);
            data.Add(command, read, StatusCode.Unavailable);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PrerequisiteReadStatuses))]
    public async Task AStateReadBeforeAChangeIsACancellationWhateverStatusTheClientRecorded(string command, string read,
        StatusCode status)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var (method, arguments) = Changes[command];
        using var caller = new CancellationTokenSource();
        var clock = new CancelOnCompletionClock();
        ArmAtRead(server, clock, caller, read, status, call => PrerequisiteRead(call, command));

        var run = await CliRun.RunAsync(arguments(server), TestEnvironment.Shared.Environment with { Time = clock },
            caller.Token);

        AssertCancelledRead(run, read, ProtocolJson.StatusName(status));
        Assert.Equal([CancelledBeforeSendGuidance], Guidance(run));
        Assert.False(RequestSent(run));
        Assert.DoesNotContain(server.Calls, call => call.Path == method);
    }

    [Theory]
    [InlineData(Read, StatusCode.Internal)]
    [InlineData(Read, StatusCode.Unavailable)]
    [InlineData(App, StatusCode.Internal)]
    [InlineData(App, StatusCode.Unavailable)]
    public async Task ALifecycleStatusReadIsACancellationWhateverStatusTheClientRecorded(string read, StatusCode status)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        using var caller = new CancellationTokenSource();
        var clock = new CancelOnCompletionClock();
        ArmAtRead(server, clock, caller, read, status, call => call.Path == App ? ApplicationRead() : SdkRead(State()));

        var run = await CliRun.RunAsync(["lifecycle", "status", "--endpoint", server.Endpoint],
            TestEnvironment.Shared.Environment with { Time = clock }, caller.Token);

        AssertCancelledRead(run, read, ProtocolJson.StatusName(status));
        Assert.Empty(Guidance(run));
        Assert.Null(run.Data["request"]);
    }

    [Theory]
    [InlineData("start-spatial-analyzer-sdk")]
    [InlineData(Application.LaunchCommand)]
    public async Task ABlockedResendKeepsItsCodeWhenTheCallerAlsoCancelled(string command)
    {
        await using var server = await FakeBriosaServer.StartAsync();
        var (method, arguments) = Changes[command];
        var attempts = 0;
        // The fake reads and records the first request, then refuses its stream; the HTTP
        // stack's second submission on the same connection is blocked by the CLI and never arrives.
        server.Reply = call => call.Path == method
            ? Interlocked.Increment(ref attempts) == 1 ? FakeReply.RefuseStream() : FakeReply.Status(StatusCode.Internal)
            : PrerequisiteRead(call, command);

        var run = await RunCancelledAfterSendAsync(arguments(server));

        Assert.Equal(1, Volatile.Read(ref attempts));
        Assert.Single(server.Calls, call => call.Path == method);
        Assert.Equal(16, run.ExitCode);
        Assert.Equal("lifecycle_outcome_unknown", run.Outcome);
        Assert.Equal("transport", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal("request-resend-blocked", run.DiagnosticCode);
        Assert.Equal(method, run.Envelope["transport"]!["method"]!.GetValue<string>());
        AssertUnknownFacts(run);
    }

    private static FakeReply PrerequisiteRead(ReceivedCall call, string command) => call.Path switch
    {
        App => ApplicationRead(),
        Read => SdkRead(command == "start-spatial-analyzer-sdk" ? State(SpatialAnalyzerSdkState.Stopped) : State()),
        _ => throw new InvalidOperationException("Unexpected method.")
    };

    // The read is held until the caller cancels, or fails with UNAVAILABLE when the caller does not.
    private static Task HoldOrFail(FakeBriosaServer server, string read, bool cancelled,
        Func<ReceivedCall, FakeReply> otherwise)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.Reply = call =>
        {
            if (call.Path != read)
            {
                return otherwise(call);
            }

            if (!cancelled)
            {
                return FakeReply.Status(StatusCode.Unavailable);
            }

            held.TrySetResult();
            return FakeReply.Hang();
        };
        return held.Task;
    }

    // The read ends with the given status, and the caller cancels once the client has
    // recorded it: when the connection's call observer takes the call's end time, after
    // the status is fixed and before the failure reaches the command.
    private static void ArmAtRead(FakeBriosaServer server, CancelOnCompletionClock clock, CancellationTokenSource caller,
        string read, StatusCode status, Func<ReceivedCall, FakeReply> otherwise) =>
        server.Reply = call =>
        {
            if (call.Path != read)
            {
                return otherwise(call);
            }

            clock.CancelAtNextReading(caller);
            return FakeReply.Status(status);
        };

    /// <summary>
    /// The system clock, except that the first reading after it is armed cancels a caller.
    /// A lifecycle command reads it only to time its calls, one at a time, so once the
    /// server has armed it while answering a call, its next reading is that call's end.
    /// </summary>
    private sealed class CancelOnCompletionClock : TimeProvider
    {
        private CancellationTokenSource? _caller;

        public void CancelAtNextReading(CancellationTokenSource caller) => Volatile.Write(ref _caller, caller);

        public override long GetTimestamp()
        {
            Interlocked.Exchange(ref _caller, null)?.Cancel();
            return base.GetTimestamp();
        }
    }

    private static async Task<CliRun> RunCancelledAfterSendAsync(string[] arguments)
    {
        using var caller = new CancellationTokenSource();
        var environment = TestEnvironment.Shared.Environment with { AfterSend = _ => caller.Cancel() };
        return await CliRun.RunAsync(arguments, environment, caller.Token);
    }

    private static FakeReply SdkError(StatusCode status, SpatialAnalyzerSdkLifecycleError error) =>
        FakeReply.WithTrailers(status, (SdkLifecycleResult.ErrorTrailer, Convert.ToBase64String(error.ToByteArray())));

    private static void AssertCancelledRead(CliRun run, string read, string status = "CANCELLED")
    {
        Assert.Equal(3, run.ExitCode);
        Assert.Equal("rejected_locally", run.Outcome);
        Assert.Equal("cli", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal("client-cancelled-before-send", run.DiagnosticCode);
        AssertReadTransport(run, read, status);
    }

    private static void AssertFailedRead(CliRun run, string read)
    {
        Assert.Equal(4, run.ExitCode);
        Assert.Equal("server_unreachable", run.Outcome);
        Assert.Equal("transport", run.Envelope["failure"]!["source"]!.GetValue<string>());
        Assert.Equal("lifecycle-read-failed", run.DiagnosticCode);
        Assert.Equal(["Read the lifecycle state again when the Briosa server is reachable."], Guidance(run));
        AssertReadTransport(run, read, "UNAVAILABLE");
    }

    // transport names the read with the status the client observed, as grpc_requests does.
    private static void AssertReadTransport(CliRun run, string read, string status)
    {
        Assert.Equal(read, run.Envelope["transport"]!["method"]!.GetValue<string>());
        Assert.Equal(status, run.Envelope["transport"]!["status"]!.GetValue<string>());
        var last = run.Data["grpc_requests"]!.AsArray()[^1]!;
        Assert.Equal(read, last["method"]!.GetValue<string>());
        Assert.Equal(status, last["status"]!.GetValue<string>());
    }

    private static void AssertUnknownFacts(CliRun run)
    {
        var facts = run.Data["request"]!.AsObject();
        Assert.True(facts["request_sent"]!.GetValue<bool>());
        Assert.Equal("unknown", facts["acceptance"]!.GetValue<string>());
        Assert.Equal("unknown", facts["completion"]!.GetValue<string>());
        Assert.Equal("unknown", facts["effect"]!.GetValue<string>());
        Assert.Null(facts["evidence"]);
        Assert.Equal(LifecycleResult.ReadStateGuidance, Guidance(run)[0]);
    }

    private static string[] Guidance(CliRun run) =>
        run.Envelope["guidance"]!.AsArray().Select(line => line!.GetValue<string>()).ToArray();
}
