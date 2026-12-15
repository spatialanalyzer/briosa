using System.Globalization;
using System.Text.Json;
using Checks = Briosa.LicensedProbes.Tests.SilentReleasePackageTests;
using Command = Briosa.LicensedProbes.SilentReleaseCommand;

namespace Briosa.LicensedProbes.Tests;

/// <summary>No live transport, application window or process enumeration in these tests.</summary>
public sealed class SilentReleaseCommandTests
{
    private const string Private = "example-private-job";
    private const string Another = "2025.1.0101.0";
    private static string Confirm => "--confirm-licensed-sa" + ProbeTarget.SpatialAnalyzerTarget[..4];
    private static string[] Arguments(string archive, string output, string digest) =>
    [
        "--silent-regression", Confirm, "--confirm-exclusive-use", "--confirm-blank-job",
        "--zip", archive, "--sha256", digest, "--output-directory", output, "--application-generation", "2",
        "--sdk-generation", "3", "--restore-sa-interaction-mode", "automatic"
    ];

    [Fact]
    public async Task DryRunShowsOnlyThisTargetsStepsAndRestorePrecondition()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await Command.RunAsync(["--silent-regression", "--dry-run"], output, error, CancellationToken.None));
        Assert.Empty(error.ToString());
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(ProbeTarget.SpatialAnalyzerTarget, lines[0], StringComparison.Ordinal);
        Assert.Contains("Dry run only", lines[0], StringComparison.Ordinal);
        Assert.Equal(SilentRegressionSweep.Steps.Count + 3, lines.Length);
        Assert.Equal(SilentRegressionSweep.Steps.Select(static step =>
            FormattableString.Invariant($"{step.Position} {step.OperationId}")), lines[1..^2]);
        Assert.Contains("override", lines[^2], StringComparison.Ordinal);
        Assert.Contains("restore", lines[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(Private, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NeverTreatsAnIncompleteOrCombinedCommandAsLicensed()
    {
        var args = Arguments(Path.GetFullPath(Private), Path.GetFullPath("."), new string('F', 64));
        Assert.Equal(new Command.Launch(args[5], args[7], args[9], 2, 3, false, SaInteractionMode.Automatic), Command.Parse(args));
        var manual = args.ToArray();
        manual[15] = "manual";
        Assert.Equal(new Command.Launch(args[5], args[7], args[9], 2, 3, true, SaInteractionMode.Manual),
            Command.Parse([.. manual, "--allow-attested-sdk"]));
        for (var index = 0; index < args.Length; index++)
        {
            Assert.Null(Command.Parse([.. args[..index], .. args[(index + 1)..]]));
            var mutation = args.ToArray();
            mutation[index] = index == 1 ? "--confirm-licensed-sa2025" : "invalid";
            Assert.Null(Command.Parse(mutation));
        }

        foreach (var value in new[] { "0", "-1", "+3", "2147483648", "4 ", " 7", "٢" })
        {
            foreach (var index in new[] { 11, 13 })
            {
                var mutation = args.ToArray();
                mutation[index] = value;
                Assert.Null(Command.Parse(mutation));
            }
        }
        foreach (var tail in new[] { "--dry-run", "--phase", "--probe", "--confirm-exclusive-use", "silent" })
        {
            Assert.Null(Command.Parse([.. args, tail]));
            Assert.Null(Command.Parse([.. args, "--allow-attested-sdk", tail]));
        }

        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await Command.RunAsync([.. args, "--dry-run"], TextWriter.Null, errors, CancellationToken.None));
        Assert.Equal(2, await Command.RunAsync([Command.Option, "--dry-run", "--probe", "60"], TextWriter.Null, errors,
            CancellationToken.None));
        Assert.DoesNotContain(Private, errors.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"\\host\share\entry")]
    [InlineData("//host/share/entry")]
    [InlineData(@"\\?\UNC\host\share\entry")]
    [InlineData(@"\\?\C:\entry")]
    [InlineData(@"\\.\pipe\device")]
    public void RefusesNonDrivePathsWithoutOpeningThem(string path)
    {
        var local = Path.GetFullPath(".");
        var digest = new string('A', 64);
        Assert.Null(Command.Parse(Arguments(path, local, digest)));
        Assert.Null(Command.Parse(Arguments(local, path, digest)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisplayAfterRecordingCannotReverseTheFinalDecision(bool cancelOnDisplay)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        using var output = new FailedDisplay(cancellation, cancelOnDisplay);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await Command.RunReservedAsync(fixture.Options, output, error,
            (_, _, _, _) => Task.FromResult(Complete()), new Counts("", 1), cancellationToken: cancellation.Token);

        Assert.True(output.Attempted);
        Assert.Equal(cancelOnDisplay, cancellation.IsCancellationRequested);
        Assert.Equal(0, code);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.True(saved.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("Accepted", saved.RootElement.GetProperty("restore").GetString());
        Assert.Contains("saved", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Private, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("interrupted", error.ToString(), StringComparison.Ordinal);
    }

    private sealed class FailedDisplay(CancellationTokenSource cancellation, bool cancelOnDisplay)
        : StringWriter(CultureInfo.InvariantCulture)
    {
        public bool Attempted { get; private set; }

        public override async Task WriteLineAsync(string? value)
        {
            Attempted = true;
            if (cancelOnDisplay) await cancellation.CancelAsync();
            throw new IOException(Private);
        }
    }

    [Fact]
    public void RejectsMappedDrivesAndReparsePointsBeforeProbingAnyChild()
    {
        const string path = @"Q:\scratch\release\file.zip";
        var visited = new List<string>();
        FileAttributes Visit(string item)
        {
            visited.Add(item);
            return FileAttributes.Normal;
        }

        Assert.False(Command.LocalPath(path, static _ => DriveType.Network, Visit));
        Assert.Empty(visited);
        Assert.True(Command.LocalPath(path, static _ => DriveType.Fixed, Visit));
        Assert.Equal([@"Q:\", @"Q:\scratch", @"Q:\scratch\release", path], visited);
        for (var i = 0; i < visited.Count; i++)
        {
            var reads = new List<string>();
            Assert.False(Command.LocalPath(path, static _ => DriveType.Fixed, item =>
            {
                reads.Add(item);
                return item == visited[i] ? FileAttributes.ReparsePoint : FileAttributes.Normal;
            }));
            Assert.Equal(visited.Take(i + 1), reads);
        }
    }

    [Fact]
    public void CountsDistinguishAMissingOrDuplicateProcessFromAnOperatorStop()
    {
        (string Process, SilentReleaseStop Reason)[] checks =
        [
            ("Spatial Analyzer64", SilentReleaseStop.ApplicationCount),
            ("Briosa.Server", SilentReleaseStop.ServerCount),
            ("Briosa.Worker", SilentReleaseStop.WorkerCount),
            ("SpatialAnalyzerSDK", SilentReleaseStop.SdkCount)
        ];
        foreach (var (name, reason) in checks)
        {
            Assert.Null(Command.ProcessIssue(new Counts(name, 1)));
            foreach (var count in new[] { 0, 2 })
            {
                var issue = Command.ProcessIssue(new Counts(name, count));
                Assert.Equal(reason, issue);
                var result = Complete() with { Reason = issue };
                Assert.False(result.Passed);
                using var json = JsonDocument.Parse(Command.Serialize(new(Private, Private), result));
                Assert.Equal(reason.ToString(), json.RootElement.GetProperty("stop_reason").GetString());
            }
        }
    }

    private sealed class Counts(string process, int count) : IProcessCensus
    {
        public int Count(string processName) => processName == process ? count : 1;
    }

    private sealed class FinalCensus : IProcessCensus
    {
        public Action<string>? OnRead { get; set; }
        public string? Missing { get; set; }
        public bool Unreadable { get; set; }
        public List<string> Observed { get; } = [];

        public int Count(string processName)
        {
            Observed.Add(processName);
            OnRead?.Invoke(processName);
            if (Unreadable) throw new InvalidOperationException(Private);
            return processName == Missing ? 0 : 1;
        }
    }

    private sealed class SessionClock : TimeProvider
    {
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public TimeSpan Elapsed { get; set; }
        public override long GetTimestamp() => Elapsed.Ticks;

        private Action? _trigger;
        public void Expire()
        {
            Elapsed = TimeSpan.FromMinutes(15);
            _trigger?.Invoke();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromMinutes(15) || period != Timeout.InfiniteTimeSpan || _trigger is not null)
                throw new InvalidOperationException();
            _trigger = () => callback(state);
            return new ManualTimer();
        }

        private sealed class ManualTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData("directory", false)]
    [InlineData("directory", true)]
    [InlineData("listing", false)]
    [InlineData("listing", true)]
    [InlineData("worker", false)]
    [InlineData("worker", true)]
    [InlineData("census", false)]
    [InlineData("census", true)]
    [InlineData("last-count", false)]
    [InlineData("last-count", true)]
    public async Task InterruptionDuringTheFinalObservationPrecedesItsResult(string when, bool timeout)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        var clock = new SessionClock();
        var census = new FinalCensus();
        var peer = new SilentReleaseSessionPeer();
        var finished = false;
        var signals = 0;
        void Interrupt()
        {
            signals++;
            if (timeout) clock.Expire();
            else cancellation.Cancel();
        }
        IEnumerable<string> List(string folder)
        {
            if (!finished || when is not ("listing" or "directory")) return Directory.EnumerateFileSystemEntries(folder);
            Interrupt();
            if (when == "listing") throw new IOException(Private);
            return [];
        }
        peer.Alter = (call, _) =>
        {
            if (call.Method != SilentReleaseSessionPeer.Restore) return;
            finished = true;
            if (when == "worker") census.Missing = "Briosa.Worker";
            census.OnRead = name =>
            {
                if (name == "SpatialAnalyzerSDK" && when == "last-count") Interrupt();
                if (name != "Briosa.Worker" || when is not ("worker" or "census")) return;
                Interrupt();
                if (when == "census") throw new InvalidOperationException(Private);
            };
        };
        Task<SilentReleaseResult> Run(SilentReleaseConnection expected, Func<bool> stop,
            Action<SilentRegressionRecord> progress, CancellationToken token) =>
            new SilentReleaseSession(peer,
                expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, progress, token).RunAsync();

        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null,
            Run, census, List, clock, cancellation.Token);
        Assert.Equal(1, signals);
        Assert.Equal(1, peer.RestoreCalls);
        Assert.Equal(3, exit);
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.False(record.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("Accepted", record.RootElement.GetProperty("restore").GetString());
        Assert.Equal(timeout ? "SessionDeadline" : "Cancelled", record.RootElement.GetProperty("stop_reason").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailureBeforeProgressOutputPrecedesAnInterruptionWhileWriting(bool timeout)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        var clock = new SessionClock();
        var peer = new SilentReleaseSessionPeer
        {
            Fail = call => call.Index != SilentReleaseSessionPeer.IdentityReads.Count ? null :
                SilentRegressionFailures.Typed(SilentRegressionShipped.OperationId(call.Method),
                    OperationFailureKind.MpFailure, ExecutionDisposition.Completed,
                    new MpExecutionDetails { State = MpExecutionState.Failed, MpResultCode = 3 })
        };
        var reported = 0;
        Task<SilentReleaseResult> Run(SilentReleaseConnection expected, Func<bool> stop,
            Action<SilentRegressionRecord> progress, CancellationToken token) =>
            new SilentReleaseSession(peer,
                expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, record =>
                {
                    if (record.Decision == SilentRegressionDecision.MpFailed)
                    {
                        reported++;
                        if (timeout) clock.Expire();
                        else cancellation.Cancel();
                    }
                    progress(record);
                }, token).RunAsync();

        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null,
            Run, new Counts("", 1), clock: clock, cancellationToken: cancellation.Token);
        Assert.Equal(3, exit);
        Assert.Equal(1, reported);
        Assert.Equal(SilentReleaseSessionPeer.IdentityReads.Count + 1, peer.Calls.Count);
        Assert.Equal(0, peer.RestoreCalls);
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.False(record.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("MpFailed", record.RootElement.GetProperty("sweep").GetString());
        Assert.Equal("NotReached", record.RootElement.GetProperty("restore").GetString());
        Assert.Equal("Sweep", record.RootElement.GetProperty("stop_reason").GetString());
    }

    [Fact]
    public async Task OneObservationAfterTheRestoreReplyChecksEveryProcessExactlyOnce()
    {
        using var fixture = new Folder();
        var census = new FinalCensus();
        var peer = new SilentReleaseSessionPeer();
        var observations = 0;
        var afterReply = false;
        peer.Alter = (call, _) =>
        {
            if (call.Method != SilentReleaseSessionPeer.Restore) return;
            afterReply = true;
            census.Observed.Clear();
        };
        IEnumerable<string> List(string folder)
        {
            if (afterReply) observations++;
            return Directory.EnumerateFileSystemEntries(folder);
        }
        Task<SilentReleaseResult> Run(SilentReleaseConnection expected, Func<bool> stop,
            Action<SilentRegressionRecord> progress, CancellationToken token) =>
            new SilentReleaseSession(peer,
                expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, progress, token).RunAsync();

        Assert.Equal(0, await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null,
            Run, census, List));
        Assert.True(afterReply);
        Assert.Equal(1, peer.RestoreCalls);
        Assert.Equal(1, observations);
        Assert.Equal(["Spatial Analyzer64", "Briosa.Server", "Briosa.Worker", "SpatialAnalyzerSDK"], census.Observed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnInterruptionKeepsItsCauseAtEveryCall(bool timedOut, bool answered)
    {
        // Take the actual call sequence, including every read within each fixed step.
        var control = new SilentReleaseSessionPeer();
        using (var healthy = new Folder())
        {
            Assert.Equal(0, await healthy.LaunchAsync(healthy.Options, (expected, stop, progress, token) =>
                new SilentReleaseSession(control,
                    expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                    stop, progress, token).RunAsync()));
        }
        Assert.Equal(1, control.RestoreCalls);

        foreach (var interrupted in control.Calls)
        {
            using var fixture = new Folder();
            using var cancellation = new CancellationTokenSource();
            var clock = new SessionClock();
            var peer = new SilentReleaseSessionPeer
            {
                Fail = call =>
                {
                    if (call.Index != interrupted.Index) return null;
                    if (timedOut) clock.Expire();
                    else cancellation.Cancel();
                    return answered ? null : SilentRegressionFailures.Untyped(Grpc.Core.StatusCode.Cancelled);
                }
            };
            async Task<SilentReleaseResult> Run(SilentReleaseConnection expected, Func<bool> stop,
                Action<SilentRegressionRecord> progress, CancellationToken token)
            {
                var result = await new SilentReleaseSession(peer,
                    expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                    stop, progress, token).RunAsync();
                if (timedOut) await cancellation.CancelAsync();
                else clock.Expire();
                return result;
            }

            var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null, Run,
                new Counts("", 1), clock: clock, cancellationToken: cancellation.Token);
            Assert.Equal(3, exit);
            Assert.Equal(interrupted.Index + 1, peer.Calls.Count);
            Assert.Equal(interrupted.Method, peer.Calls[^1].Method);
            Assert.True(peer.Calls[^1].Options.CancellationToken.IsCancellationRequested);
            using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
            Assert.False(saved.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal(timedOut ? "SessionDeadline" : "Cancelled", saved.RootElement.GetProperty("stop_reason").GetString());
            var restore = interrupted.Method == SilentReleaseSessionPeer.Restore
                ? answered ? "Accepted" : "OutcomeUnknown" : "NotReached";
            Assert.Equal(restore, saved.RootElement.GetProperty("restore").GetString());
        }
    }

    [Theory]
    [InlineData("denied", "EvidenceDirectoryChanged")]
    [InlineData("busy", "EvidenceDirectoryChanged")]
    [InlineData("census", "ProcessCheckFailed")]
    [InlineData("Spatial Analyzer64", "ApplicationCount")]
    [InlineData("Briosa.Server", "ServerCount")]
    [InlineData("Briosa.Worker", "WorkerCount")]
    [InlineData("SpatialAnalyzerSDK", "SdkCount")]
    [InlineData("deadline", "SessionDeadline")]
    [InlineData("during-observation", "SessionDeadline")]
    [InlineData("during-restore", "Cancelled")]
    [InlineData("operator", "EvidenceDirectoryChanged")]
    [InlineData("cancel", "Cancelled")]
    public async Task FinalObservationCannotLoseAnAcceptedRestore(string fault, string expectedReason)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var clock = new SessionClock();
        var census = new FinalCensus();
        var peer = new SilentReleaseSessionPeer();
        var returned = false;
        var errors = 0;
        IEnumerable<string> List(string folder)
        {
            if (returned && fault == "during-observation") clock.Elapsed = TimeSpan.FromMinutes(15);
            if (returned && fault is "denied" or "busy")
            {
                errors++;
                if (fault == "denied") throw new UnauthorizedAccessException(Private);
                throw new IOException(Private);
            }
            return Directory.EnumerateFileSystemEntries(folder);
        }
        async Task<SilentReleaseResult> Run(SilentReleaseConnection expected, Func<bool> stop,
            Action<SilentRegressionRecord> progress, CancellationToken token)
        {
            if (fault == "during-restore")
                peer.Fail = call =>
                {
                    if (call.Method == SilentReleaseSessionPeer.Restore) cancellation.Cancel();
                    return null;
                };
            var result = await new SilentReleaseSession(peer,
                expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, progress, token).RunAsync();
            returned = result.Passed || (fault == "during-restore" && result.Stopped &&
                result.Restore == SilentRegressionDecision.Accepted);
            census.Missing = fault;
            census.Unreadable = fault == "census";
            if (fault == "deadline") clock.Elapsed = TimeSpan.FromMinutes(15);
            if (fault is "operator" or "cancel")
            {
                census.Missing = "Briosa.Worker";
                await File.WriteAllTextAsync(Path.Combine(fixture.Options.Directory, "stop"), Private, CancellationToken.None);
                if (fault == "cancel") await cancellation.CancelAsync();
            }
            return result;
        }

        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, error, Run,
            census, List, clock, cancellation.Token);

        Assert.True(returned);
        Assert.Equal(1, peer.RestoreCalls);
        Assert.Equal(3, exit);
        Assert.Equal(fault is "denied" or "busy" ? 1 : 0, errors);
        var json = await File.ReadAllTextAsync(fixture.Record);
        using var record = JsonDocument.Parse(json);
        Assert.False(record.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("Accepted", record.RootElement.GetProperty("restore").GetString());
        Assert.Equal(expectedReason, record.RootElement.GetProperty("stop_reason").GetString());
        Assert.Equal(SilentRegressionSweep.Steps.Count, record.RootElement.GetProperty("steps").GetArrayLength());
        fixture.CheckPrivacy(json + error);
    }

    [Theory]
    [InlineData("process", "WorkerCount")]
    [InlineData("directory", "EvidenceDirectoryChanged")]
    [InlineData("clock", "SessionDeadline")]
    public async Task StopDuringTheSweepStaysFirstWhenTheOperatorAlsoStops(string fault, string expectedReason)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        var clock = new SessionClock();
        var census = new FinalCensus();
        var peer = new SilentReleaseSessionPeer();
        var submitted = 0;
        var returned = false;
        IEnumerable<string> List(string folder) =>
            submitted > 0 && fault == "directory" ? throw new IOException(Private) : Directory.EnumerateFileSystemEntries(folder);
        async Task<SilentReleaseResult> Run(SilentReleaseConnection connection, Func<bool> stop,
            Action<SilentRegressionRecord> _, CancellationToken token)
        {
            var result = await new SilentReleaseSession(peer,
                connection with { Package = connection.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, record =>
                {
                    if (record.Step.Position != 1 || record.Decision != SilentRegressionDecision.Started || submitted != 0)
                        return;
                    submitted = peer.Calls.Count;
                    if (fault == "process") census.Missing = "Briosa.Worker";
                    if (fault == "clock") clock.Elapsed = TimeSpan.FromMinutes(15);
                }, token).RunAsync();
            returned = true;
            await cancellation.CancelAsync();
            return result;
        }

        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null, Run,
            census, List, clock, cancellation.Token);
        Assert.True(returned);
        Assert.Equal(SilentReleaseSessionPeer.IdentityReads.Count, submitted);
        Assert.Equal(submitted, peer.Calls.Count);
        Assert.Equal(0, peer.RestoreCalls);
        Assert.Equal(3, exit);
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.False(record.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("NotReached", record.RootElement.GetProperty("restore").GetString());
        Assert.Equal(expectedReason, record.RootElement.GetProperty("stop_reason").GetString());
    }

    [Theory]
    [InlineData("before", "WorkerCount")]
    [InlineData("unreadable", "ProcessCheckFailed")]
    public async Task InitialFailureSavesARefusalWithoutConnecting(string fault, string expectedReason)
    {
        using var fixture = new Folder();
        var census = new FinalCensus { Missing = "Briosa.Worker", Unreadable = fault == "unreadable" };
        var attempts = 0;
        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, TextWriter.Null,
            (_, _, _, _) => { attempts++; return Task.FromResult(Complete()); }, census);

        Assert.Equal(0, attempts);
        Assert.Equal(3, exit);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.Equal("preflight", saved.RootElement.GetProperty("phase").GetString());
        Assert.Equal("NotReached", saved.RootElement.GetProperty("restore").GetString());
        Assert.Equal(expectedReason, saved.RootElement.GetProperty("stop_reason").GetString());
    }

    [Theory]
    [InlineData("WorkerCount")]
    [InlineData("SessionChanged")]
    [InlineData("WorkerState")]
    public async Task ASubsequentStopDoesNotReplaceTheSessionFailure(string earlier)
    {
        using var fixture = new Folder();
        async Task<SilentReleaseResult> Fail(SilentReleaseConnection _, Func<bool> __,
            Action<SilentRegressionRecord> ___, CancellationToken ____)
        {
            await File.WriteAllTextAsync(Path.Combine(fixture.Options.Directory, "stop"), Private, CancellationToken.None);
            return new("before-restore", null, null, SilentRegressionDecision.NotReached, true,
                Enum.Parse<SilentReleaseStop>(earlier));
        }
        Assert.Equal(3, await fixture.LaunchAsync(fixture.Options, Fail));
        using var record = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.False(record.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal(earlier, record.RootElement.GetProperty("stop_reason").GetString());
        Assert.Equal("NotReached", record.RootElement.GetProperty("restore").GetString());
    }

    [Fact]
    public async Task UnavailableErrorStreamCannotChangeAStoppedExitAfterRestore()
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        using var error = new FailedDisplay(cancellation, false);
        var exit = await Command.RunReservedAsync(fixture.Options, TextWriter.Null, error,
            (_, _, _, _) => Task.FromResult(Complete() with { Stopped = true, Reason = SilentReleaseStop.WorkerCount }),
            new Counts("", 1), cancellationToken: cancellation.Token);
        Assert.True(error.Attempted);
        Assert.Equal(3, exit);
        using var saved = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Record));
        Assert.False(saved.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal("Accepted", saved.RootElement.GetProperty("restore").GetString());
        Assert.Equal("WorkerCount", saved.RootElement.GetProperty("stop_reason").GetString());
    }

    [Fact]
    public async Task ConsumesTheDirectoryOnceAndRecordsOnlyFixedDecisions()
    {
        using var fixture = new Folder();
        var options = fixture.Options;
        var sends = 0;
        var peer = new SilentReleaseSessionPeer();
        async Task<SilentReleaseResult> Submit(SilentReleaseConnection expected, Func<bool> stop,
            Action<SilentRegressionRecord> progress, CancellationToken token)
        {
            sends++;
            Assert.False(stop());
            Assert.True(token.CanBeCanceled);
            Assert.False(expected.AllowAttestedSdk);
            Assert.Equal(SaInteractionMode.Automatic, expected.RestoreMode);
            Assert.Equal(fixture.Options.Digest, expected.Package.Sha256);
            Assert.Equal(SilentReleasePackage.HarnessRevision, expected.Package.Revision);
            Assert.True(File.Exists(fixture.Marker));
            Assert.False(File.Exists(fixture.Record));
            Assert.Equal(3, await fixture.LaunchAsync(options, Never, token));
            // Replace the release identity with the checked-in peer's simulated build coordinates.
            return await new SilentReleaseSession(peer,
                expected with { Package = expected.Package with { Revision = SilentReleaseShipped.ReleaseRevision } },
                stop, progress, token).RunAsync();
        }

        Assert.Equal(0, await fixture.LaunchAsync(options with { Directory = options.Directory.Replace('\\', '/') + "/" }, Submit));
        Assert.Equal(1, peer.RestoreCalls);
        Assert.Equal(3, await fixture.LaunchAsync(options, Submit));
        Assert.Equal(1, sends);

        var content = await File.ReadAllTextAsync(fixture.Record);
        using var document = JsonDocument.Parse(content);
        var record = document.RootElement;
        Assert.True(record.GetProperty("passed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, record.GetProperty("stop_reason").ValueKind);
        Assert.Equal(SilentReleasePackage.HarnessRevision, record.GetProperty("revision").GetString());
        Assert.Equal(SilentReleasePackage.Target, record.GetProperty("target").GetString());
        Assert.Equal(options.Digest, record.GetProperty("zip_sha256").GetString());
        Assert.Equal("Accepted", record.GetProperty("restore").GetString());
        Assert.Equal("RuntimeVerification", record.GetProperty("activated_sdk").GetString());
        Assert.Equal("RuntimeVerification", record.GetProperty("connected_sa").GetString());
        Assert.Equal("Silent", record.GetProperty("configured_mode").GetString());
        var steps = record.GetProperty("steps").EnumerateArray().ToArray();
        Assert.Equal(SilentRegressionSweep.Steps.Select(static s => s.OperationId),
            steps.Select(static step => step.GetProperty("operation").GetString()));
        Assert.All(steps, static step => Assert.Equal(3, step.EnumerateObject().Count()));
        fixture.CheckPrivacy(content);
    }

    [Fact]
    public async Task NoConnectionBeforeValidPackageAndUnusedOutput()
    {
        using var fixture = new Folder();
        var options = fixture.Options;
        var attempts = 0;
        Task<SilentReleaseResult> Refuse(SilentReleaseConnection _, Func<bool> __,
            Action<SilentRegressionRecord> ___, CancellationToken ____)
        {
            attempts++;
            return Task.FromResult(Complete());
        }

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.Equal(3, await fixture.LaunchAsync(options, Refuse, cancelled.Token));
        Assert.Equal(3, await fixture.LaunchAsync(options with { Digest = new string('0', 64) }, Refuse));
        Assert.Equal(3, await fixture.LaunchAsync(options with { Archive = options.Directory }, Refuse));
        Assert.Equal(3, await fixture.LaunchAsync(options with { Directory = Path.Combine(options.Directory, "missing") }, Refuse));
        var prior = Path.Combine(options.Directory, "prior");
        await File.WriteAllTextAsync(prior, Private);
        Assert.Equal(3, await fixture.LaunchAsync(options, Refuse));
        Assert.Equal(Private, await File.ReadAllTextAsync(prior));
        Assert.Equal(0, attempts);
        Assert.False(File.Exists(fixture.Marker));
        Assert.False(File.Exists(fixture.Record));
        fixture.CheckPrivacy();
    }

    [Theory]
    [InlineData("signal")]
    [InlineData("cancellation")]
    [InlineData("record already present")]
    [InlineData("throwing")]
    public async Task StopNeverAuthorizesAnotherRunOrOverwritesEvidence(string reason)
    {
        using var fixture = new Folder();
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;
        bool? observed = null;
        async Task<SilentReleaseResult> Submit(SilentReleaseConnection _, Func<bool> stop,
            Action<SilentRegressionRecord> __, CancellationToken ___)
        {
            attempts++;
            switch (reason)
            {
                case "signal":
                    await File.WriteAllTextAsync(Path.Combine(fixture.Options.Directory, "stop"), Private, CancellationToken.None);
                    break;
                case "cancellation":
                    await cancellation.CancelAsync();
                    break;
                case "record already present":
                    await File.WriteAllTextAsync(fixture.Record, Private, CancellationToken.None);
                    break;
                default:
                    throw new IOException(Private);
            }
            observed = stop();
            return Complete();
        }

        Assert.Equal(3, await fixture.LaunchAsync(fixture.Options, Submit, cancellation.Token));
        Assert.True(File.Exists(fixture.Marker));
        Assert.Equal(3, await fixture.LaunchAsync(fixture.Options, Submit));
        Assert.Equal(1, attempts);
        if (reason != "throwing")
        {
            Assert.True(observed);
            var content = await File.ReadAllTextAsync(fixture.Record);
            if (reason == "record already present")
                Assert.Equal(Private, content);
            else
            {
                using var document = JsonDocument.Parse(content);
                Assert.False(document.RootElement.GetProperty("passed").GetBoolean());
                Assert.Equal(reason == "signal" ? "EvidenceDirectoryChanged" : "Cancelled",
                    document.RootElement.GetProperty("stop_reason").GetString());
                Assert.Equal("Accepted", document.RootElement.GetProperty("restore").GetString());
            }
        }
        fixture.CheckPrivacy();
    }

    [Fact]
    public void AcceptanceNeedsEveryStepInOrderOnTheRightTargetAndTheRestore()
    {
        var result = Complete();
        Assert.True(result.Passed);
        Assert.False((result with { Stopped = true }).Passed);
        Assert.False((result with { SdkEvidence = null }).Passed);
        Assert.False((result with { Restore = SilentRegressionDecision.OutcomeUnknown }).Passed);
        Assert.False((result with { Sweep = null }).Passed);
        var sweep = result.Sweep!;
        var records = sweep.Records;
        Assert.False((result with { Sweep = sweep with { SpatialAnalyzerTarget = Another } }).Passed);
        Assert.False((result with { Sweep = sweep with { Records = [] } }).Passed);
        Assert.False((result with { Sweep = sweep with { Records = [records[1], .. records.Skip(1)] } }).Passed);
        var missing = records[0] with { Decision = SilentRegressionDecision.NotReached };
        Assert.False((result with { Sweep = sweep with { Records = [missing, .. records.Skip(1)] } }).Passed);
    }

    private static SilentReleaseResult Complete() => new("complete", RuntimeIdentityEvidenceSource.RuntimeVerification,
        new(ProbeTarget.SpatialAnalyzerTarget, SilentRegressionDecision.Accepted,
            [.. SilentRegressionSweep.Steps.Select(static step => new SilentRegressionRecord(step, SilentRegressionDecision.Accepted))]),
        SilentRegressionDecision.Accepted, false);

    private static Task<SilentReleaseResult> Never(SilentReleaseConnection _, Func<bool> __,
        Action<SilentRegressionRecord> ___, CancellationToken ____) => throw new InvalidOperationException(Private);

    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory(Private);
        private readonly StringWriter _output = new(CultureInfo.InvariantCulture);
        private readonly StringWriter _errors = new(CultureInfo.InvariantCulture);

        public Folder()
        {
            var name = Path.Combine(_root.FullName, "example.zip");
            var output = _root.CreateSubdirectory("evidence");
            var bytes = Checks.Archive();
            File.WriteAllBytes(name, bytes);
            Options = Assert.IsType<Command.Launch>(Command.Parse(Arguments(name, output.FullName, Checks.Digest(bytes))));
        }

        public Command.Launch Options { get; }
        public string Marker => Path.Combine(Options.Directory, Command.Marker);
        public string Record => Path.Combine(Options.Directory, Command.RecordName);

        public Task<int> LaunchAsync(Command.Launch options, Command.Connect connect, CancellationToken token = default) =>
            Command.RunReservedAsync(options, _output, _errors, connect, new Counts("", 1), cancellationToken: token);

        public void CheckPrivacy(string data = "")
        {
            var text = _output.ToString() + _errors + data;
            Assert.DoesNotContain(Private, text, StringComparison.Ordinal);
            Assert.DoesNotContain(SilentRegressionFailures.PrivateText, text, StringComparison.Ordinal);
            Assert.DoesNotContain(_root.FullName, text, StringComparison.Ordinal);
        }

        public void Dispose()
        {
            _output.Dispose();
            _errors.Dispose();
            _root.Delete(recursive: true);
        }
    }
}
