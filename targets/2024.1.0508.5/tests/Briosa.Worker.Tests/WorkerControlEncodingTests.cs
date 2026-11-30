using System.Buffers;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Briosa.Worker.Control;

namespace Briosa.Worker.Tests;

// The private channel encodes into a buffer bounded by the frame budget and writes
// long strings in segments. These tests show that the encoded bytes are unchanged
// and that an oversized result is rejected without being encoded in full.
public sealed class WorkerControlEncodingTests
{
    private static readonly Guid CorrelationId = new("1b2c3d4e-5f60-4718-9a2b-3c4d5e6f7081");
    private const string Placeholder = "encoding-test-placeholder";

    // Fewer, equal and more characters than one segment; characters that need
    // escaping; non-ASCII; surrogate pairs, one of them split by a segment
    // boundary; control characters.
    public static TheoryData<string> Strings()
    {
        var mixed = new StringBuilder();
        for (var index = 0; mixed.Length < 9_000; index++)
        {
            mixed.Append(((index * 7 + 3) % 6) switch
            {
                0 => "plain text ",
                1 => "<&>'\"+`",
                2 => "\u00e9\u00e8\u4e2d\u6587",
                3 => "\ud83d\ude00",
                4 => "\u0001\t\n\\",
                _ => "0123456789"
            });
        }

        return new TheoryData<string>
        {
            string.Empty,
            new string('a', 1_023),
            new string('a', 1_024),
            new string('a', 1_025),
            new string('x', 100_000),
            new string('<', 5_000),
            new string('\u00e9', 3_000),
            new string('a', 1_023) + "\ud83d\ude00" + new string('b', 2_000),
            string.Concat(Enumerable.Repeat("\ud83d\ude00", 2_000)),
            new string('\u0001', 2_000),
            mixed.ToString()
        };
    }

    [Theory]
    [MemberData(nameof(Strings))]
    public void AStringEncodesExactlyAsASingleStringWriteAndRoundTrips(string value)
    {
        var encoded = Payload(Result(value));
        var expected = Splice(Payload(Result(Placeholder)), Token(Placeholder), Token(value));

        Assert.Equal(expected, encoded);
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        channel.Send(Result(value));
        stream.Position = 0;
        var output = Assert.IsType<WorkerRetrievedOutput>(
            Assert.Single(channel.Receive().ExecutionResponse!.Execution!.OutputValues));
        Assert.Equal(value, Assert.IsType<WorkerTextValue>(output.Value).Value);
    }

    // Results far beyond the response budget. Encoding each in full would
    // allocate tens of megabytes; the bounded encoder stops at the budget.
    public static TheoryData<string> OversizedResults() =>
        new() { "text", "escaped-text", "double-list", "string-list" };

    [Theory]
    [MemberData(nameof(OversizedResults))]
    public void AnOversizedResultIsRejectedWithoutBeingEncodedInFull(string shape)
    {
        var output = OversizedOutput(shape);
        var message = WorkerControlMessage.ExecutionResult(CorrelationId, Response(
            new WorkerMpResultAvailable(2, 5, [output], null)));
        using var stream = new MemoryStream();
        using var channel = new WorkerControlChannel(stream, leaveOpen: true);
        // Warm the serializer before measuring the rejection.
        Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(message));

        MeasureBoundedEncoding(() => Assert.Throws<WorkerMessageRejectedException>(() => channel.Send(message)),
            MaximumChunksPerFrame);

        Assert.Equal(0, stream.Length);
    }

    // The SDK-fault fallback measures each output on its own. An oversized output
    // is measured only up to the budget, then marked unavailable; the others keep
    // their values and statuses.
    [Fact]
    public void TheSdkFaultFallbackMeasuresAnOversizedOutputOnlyUpToTheBudget()
    {
        var fault = new WorkerSdkCallFaulted(
            WorkerSdkCallPhase.OutputGetter,
            5,
            [
                OversizedOutput("text"),
                new WorkerRetrievedOutput("Small", WorkerMpValueKind.Text, new WorkerTextValue("ok")),
                new WorkerUnavailableOutput("Count", WorkerMpValueKind.WholeNumber,
                    WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted)
            ],
            WorkerSdkFaultDiagnosticCodes.OutputGetter,
            resultCode: 2);
        var response = Response(fault);
        _ = WorkerExecutionDelivery.Undeliverable(CorrelationId, response);

        // The small output and the replacement frame each need one further chunk.
        var replacement = MeasureBoundedEncoding(() => WorkerExecutionDelivery.Undeliverable(CorrelationId, response),
            MaximumChunksPerFrame + 2);

        var delivered = Assert.IsType<WorkerSdkCallFaulted>(replacement.ExecutionResponse!.Execution);
        Assert.Equal(2, delivered.ResultCode);
        Assert.Collection(delivered.Outputs,
            first => Assert.Equal(WorkerUnavailableOutputReason.EncodingRejected,
                Assert.IsType<WorkerUnavailableOutput>(first).Reason),
            second => Assert.Equal("ok", Assert.IsType<WorkerTextValue>(
                Assert.IsType<WorkerRetrievedOutput>(second).Value).Value),
            third => Assert.Equal(WorkerUnavailableOutputReason.SdkCallFaulted,
                Assert.IsType<WorkerUnavailableOutput>(third).Reason));
    }

    // Every pooled buffer the encoder rents is returned on every path, including a
    // rejection that interrupts the writer while it holds escaping scratch.
    public static TheoryData<string> PoolPaths() => new()
    {
        "rejected-text",
        "rejected-escaped-text",
        "rejected-double-list",
        "rejected-string-list",
        "sdk-fault-fallback",
        "delivered-escaped-text",
        "stream-write-failure",
        "cancelled-send"
    };

    [Theory]
    [MemberData(nameof(PoolPaths))]
    public void EveryPooledBufferIsReturned(string path)
    {
        using var ledger = new PoolLedger();
        ledger.Start();
        try
        {
            RunPoolPath(path);
        }
        finally
        {
            ledger.Stop();
        }

        Assert.Empty(ledger.Outstanding);
    }

    private static void RunPoolPath(string path)
    {
        WorkerControlMessage Oversized(string shape) => WorkerControlMessage.ExecutionResult(CorrelationId,
            Response(new WorkerMpResultAvailable(2, 5, [OversizedOutput(shape)], null)));
        switch (path)
        {
            case "rejected-text":
            case "rejected-escaped-text":
            case "rejected-double-list":
            case "rejected-string-list":
            {
                using var stream = new MemoryStream();
                using var channel = new WorkerControlChannel(stream, leaveOpen: true);
                Assert.Throws<WorkerMessageRejectedException>(() =>
                    channel.Send(Oversized(path["rejected-".Length..])));
                Assert.Equal(0, stream.Length);
                break;
            }
            case "sdk-fault-fallback":
            {
                var fault = new WorkerSdkCallFaulted(WorkerSdkCallPhase.OutputGetter, 5,
                    [
                        OversizedOutput("escaped-text"),
                        OversizedOutput("text"),
                        new WorkerRetrievedOutput("Small", WorkerMpValueKind.Text, new WorkerTextValue("<ok>")),
                        new WorkerUnavailableOutput("Count", WorkerMpValueKind.WholeNumber,
                            WorkerSdkFaultDiagnosticCodes.OutputGetter, WorkerUnavailableOutputReason.SdkCallFaulted)
                    ],
                    WorkerSdkFaultDiagnosticCodes.OutputGetter, resultCode: 2);
                var replacement = WorkerExecutionDelivery.Undeliverable(CorrelationId, Response(fault));
                using var stream = new MemoryStream();
                using var channel = new WorkerControlChannel(stream, leaveOpen: true);
                channel.Send(replacement);
                break;
            }
            case "delivered-escaped-text":
            {
                using var stream = new MemoryStream();
                using var channel = new WorkerControlChannel(stream, leaveOpen: true);
                channel.Send(Result(new string('<', 170_000)));
                break;
            }
            case "stream-write-failure":
            {
                using var channel = new WorkerControlChannel(new FailingStream(), leaveOpen: true);
                Assert.Throws<IOException>(() => channel.Send(Result(new string('<', 170_000))));
                break;
            }
            case "cancelled-send":
            {
                using var stream = new MemoryStream();
                using var channel = new WorkerControlChannel(stream, leaveOpen: true);
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() =>
                    channel.SendAsync(Result(new string('<', 170_000)), cancellation.Token).AsTask().GetAwaiter().GetResult());
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(path));
        }
    }

    // BoundedFrameBuffer documents at most 24 data chunks and one discard chunk for a 1 MiB frame.
    private const int MaximumChunksPerFrame = 25;
    private const int FrameChunkBytes = 64 * 1024;

    private static T MeasureBoundedEncoding<T>(Func<T> encode, int maximumFrameChunks)
    {
        using var ledger = new PoolLedger();
        ledger.Start();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = encode();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        ledger.Stop();

        // A rental always counts against the frame bound. Only a pool miss allocates
        // a new backing array. Everything else, including array headers, keeps the 512 KiB limit.
        Assert.InRange(ledger.FrameChunkRentals, 0, maximumFrameChunks);
        // A cached payload-sized rental would escape the allocation counter entirely.
        Assert.InRange(ledger.LargestRental, 0, FrameChunkBytes);
        Assert.InRange(allocated - (long)ledger.NewFrameChunks * FrameChunkBytes, 0, 512 * 1024);
        return result;
    }

    // Records ArrayPool activity on one OS thread, by buffer and pool.
    private sealed class PoolLedger : EventListener
    {
        private readonly object _gate = new();
        private readonly Dictionary<(int Pool, int Buffer), int> _outstanding = [];
        private long _thread = -1;

        public int LargestRental { get; private set; }
        public int FrameChunkRentals { get; private set; }
        public int NewFrameChunks { get; private set; }

        public IReadOnlyCollection<(int Pool, int Buffer)> Outstanding
        {
            get
            {
                lock (_gate)
                {
                    return [.. _outstanding.Where(entry => entry.Value != 0).Select(entry => entry.Key)];
                }
            }
        }

        public void Start()
        {
            var thread = NativeMethods.GetCurrentThreadId();
            Reset(thread);
            var probe = ArrayPool<byte>.Shared.Rent(FrameChunkBytes);
            ArrayPool<byte>.Shared.Return(probe);
            Assert.Equal(1, FrameChunkRentals);
            Assert.Empty(Outstanding);
            Reset(thread);
        }

        private void Reset(long osThreadId)
        {
            lock (_gate)
            {
                _outstanding.Clear();
                LargestRental = 0;
                FrameChunkRentals = 0;
                NewFrameChunks = 0;
                _thread = osThreadId;
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                _thread = -1;
            }
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Buffers.ArrayPoolEventSource")
            {
                EnableEvents(eventSource, EventLevel.Verbose);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (eventData.EventName is not ("BufferAllocated" or "BufferRented" or "BufferReturned") ||
                eventData.PayloadNames is not { } names || eventData.Payload is not { } payload)
            {
                return;
            }

            lock (_gate)
            {
                if (eventData.OSThreadId != _thread)
                {
                    return;
                }

                var pool = (int)payload[names.IndexOf("poolId")]!;
                var size = (int)payload[names.IndexOf("bufferSize")]!;
                if (eventData.EventName == "BufferAllocated")
                {
                    // Only the shared byte pool's element size is known from its identity.
                    if (pool == ArrayPool<byte>.Shared.GetHashCode() && size == FrameChunkBytes) NewFrameChunks++;
                    return;
                }

                var delta = eventData.EventName == "BufferRented" ? 1 : -1;
                if (delta > 0)
                {
                    LargestRental = Math.Max(LargestRental, size);
                    if (size == FrameChunkBytes) FrameChunkRentals++;
                }

                var key = (pool, (int)payload[names.IndexOf("bufferId")]!);
                _outstanding[key] = _outstanding.GetValueOrDefault(key) + delta;
            }
        }
    }

    private sealed class FailingStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new IOException("Simulated stream write failure.");

        public override void Write(ReadOnlySpan<byte> buffer) =>
            throw new IOException("Simulated stream write failure.");
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetCurrentThreadId();
    }

    private static WorkerRetrievedOutput OversizedOutput(string shape) => shape switch
    {
        "text" => new WorkerRetrievedOutput("Value", WorkerMpValueKind.Text,
            new WorkerTextValue(new string('x', 20_000_000))),
        "escaped-text" => new WorkerRetrievedOutput("Value", WorkerMpValueKind.Text,
            new WorkerTextValue(new string('<', 3_000_000))),
        "double-list" => new WorkerRetrievedOutput("Value", WorkerMpValueKind.DoubleArray,
            new WorkerDoubleArrayValue(new double[5_000_000])),
        "string-list" => new WorkerRetrievedOutput("Value", WorkerMpValueKind.StringList,
            new WorkerStringListValue(Enumerable.Repeat("ab", 2_000_000).ToArray())),
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    private static WorkerControlMessage Result(string text) =>
        WorkerControlMessage.ExecutionResult(CorrelationId, Response(new WorkerMpResultAvailable(2, 5,
            [new WorkerRetrievedOutput("Value", WorkerMpValueKind.Text, new WorkerTextValue(text))], null)));

    private static WorkerExecutionResponse Response(WorkerMpExecutionResult execution) =>
        new(WorkerExecutionResponseStatus.Completed, execution,
            new WorkerConnectionSnapshot(
                WorkerConnectionState.Connected,
                WorkerExecutionReadinessState.ExecutionReady,
                StatusCode: 0,
                Attempt: 1,
                MaximumAttempts: 1,
                DiagnosticCode: "sdk-connected",
                DateTimeOffset.UnixEpoch),
            DiagnosticCode: null);

    private static byte[] Payload(WorkerControlMessage message)
    {
        using var stream = new MemoryStream();
        using (var channel = new WorkerControlChannel(stream, leaveOpen: true))
        {
            channel.Send(message);
        }

        return stream.ToArray()[sizeof(int)..];
    }

    // The JSON token a single default string write produces.
    private static byte[] Token(string value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(value);
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static byte[] Splice(byte[] payload, byte[] placeholder, byte[] replacement)
    {
        var index = payload.AsSpan().IndexOf(placeholder);
        Assert.True(index >= 0);
        return [.. payload[..index], .. replacement, .. payload[(index + placeholder.Length)..]];
    }
}
