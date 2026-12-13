using System.Runtime.CompilerServices;
using Briosa.Server.Security;
using Briosa.Server.Workers;
using Briosa.Worker.Control;

namespace Briosa.Server.Tests;

public sealed class WorkerExecutionQueueTests
{
    private const int Budget = 1024 * 1024;
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ByteBudgetRemainsReservedAfterCountSlotIsReleased()
    {
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 2, maxRetainedWorkBytes: 120);
        Assert.True(queue.TryReserve(100));
        Assert.False(queue.TryReserve(30));
        queue.ReleaseCountReservation();
        Assert.Equal(100, queue.ReservedBytes);
        Assert.False(queue.TryReserve(30));
        queue.ReleaseBytes(100);
        Assert.True(queue.TryReserve(30));
        queue.ReleaseReservation(30);
        Assert.Equal(0, queue.Reservations);
        Assert.Equal(0, queue.ReservedBytes);
        await queue.CloseAsync().ConfigureAwait(true);
    }

    // #562: an abandoned item leaves the queue at once and is never read. Exactly one
    // party takes each item out: its abandoning caller or the reader.
    [Fact]
    public void RemovedItemLeavesTheQueueExactlyOnce()
    {
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 3, maxRetainedWorkBytes: Budget);
        var first = Write(queue);
        var removed = Write(queue);
        var last = Write(queue);

        Assert.True(queue.TryRemove(removed));
        Assert.False(queue.TryRemove(removed));
        Assert.True(queue.TryRead(out var read));
        Assert.Same(first, read);
        Assert.False(queue.TryRemove(first));
        Assert.True(queue.TryRead(out read));
        Assert.Same(last, read);
        Assert.False(queue.TryRead(out _));
    }

    // #562: once removed, the queue holds no reference to the abandoned request.
    [Fact]
    public void RemovedItemIsNoLongerRetainedByTheQueue()
    {
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 1, maxRetainedWorkBytes: Budget);
        var command = WriteThenRemove(queue);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(command.IsAlive);
        GC.KeepAlive(queue);
    }

    // #562: a write wakes the waiting reader even when an earlier wake found its item
    // already removed, so no write is lost and no removed item is read.
    [Fact]
    public async Task ReaderWaitsAgainAfterARemovedItemWithoutLosingAWake()
    {
        const int Iterations = 500;
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 2, maxRetainedWorkBytes: Budget);
        var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        await using var readerScope = reader.ConfigureAwait(true);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var next = reader.MoveNextAsync();
            Assert.False(next.IsCompleted);
            var abandoned = Write(queue);
            if (queue.TryRemove(abandoned))
            {
                queue.ReleaseReservation(abandoned.RetainedBytes);
                var kept = Write(queue);
                Assert.True(await next.AsTask().WaitAsync(HangGuard).ConfigureAwait(true));
                Assert.Same(kept, reader.Current);
            }
            else
            {
                // The reader took it out first.
                Assert.True(await next.AsTask().WaitAsync(HangGuard).ConfigureAwait(true));
                Assert.Same(abandoned, reader.Current);
            }

            // Whoever took each item out released it once.
            queue.ReleaseReservation(reader.Current.RetainedBytes);
            Assert.False(queue.TryRead(out _));
            Assert.Equal(0, queue.Reservations);
            Assert.Equal(0, queue.ReservedBytes);
        }
    }

    // Closing admission ends the reader once the queue is empty, after the items that
    // were already admitted; a later write is refused.
    [Fact]
    public async Task ClosingAdmissionEndsTheReaderAfterAdmittedItems()
    {
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 2, maxRetainedWorkBytes: Budget);
        var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        await using var readerScope = reader.ConfigureAwait(true);
        var waiting = reader.MoveNextAsync();
        Assert.False(waiting.IsCompleted);
        queue.CloseAdmission();
        Assert.False(await waiting.AsTask().WaitAsync(HangGuard).ConfigureAwait(true));

        var admitted = new WorkerExecutionQueue(generation: 1, capacity: 2, maxRetainedWorkBytes: Budget);
        var item = Write(admitted);
        admitted.CloseAdmission();
        Assert.False(admitted.TryWrite(Item()));
        var drained = admitted.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        await using var drainedScope = drained.ConfigureAwait(true);
        Assert.True(await drained.MoveNextAsync().AsTask().WaitAsync(HangGuard).ConfigureAwait(true));
        Assert.Same(item, drained.Current);
        Assert.False(await drained.MoveNextAsync().AsTask().WaitAsync(HangGuard).ConfigureAwait(true));
    }

    [Fact]
    public async Task CancellationEndsAWaitingReader()
    {
        var queue = new WorkerExecutionQueue(generation: 1, capacity: 1, maxRetainedWorkBytes: Budget);
        using var cancellation = new CancellationTokenSource();
        var reader = queue.ReadAllAsync(cancellation.Token).GetAsyncEnumerator();
        await using var readerScope = reader.ConfigureAwait(true);
        var waiting = reader.MoveNextAsync();
        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.AsTask().WaitAsync(HangGuard))
            .ConfigureAwait(true);
    }

    private static ExecutionWorkItem Write(WorkerExecutionQueue queue)
    {
        var item = Item();
        Assert.True(queue.TryReserve(item.RetainedBytes));
        Assert.True(queue.TryWrite(item));
        return item;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WriteThenRemove(WorkerExecutionQueue queue)
    {
        var item = Write(queue);
        Assert.True(queue.TryRemove(item));
        return new WeakReference(item.Command);
    }

    private static ExecutionWorkItem Item() =>
        new(new WorkerMpCommand("unit", "Queue", [], []), Guid.NewGuid(), 1, default, 1,
            OperationDurationClass.Quick, TimeSpan.FromSeconds(3));
}
