using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Briosa.Server.Workers;

// A captured queue always belongs to one generation, including its reservations,
// cancellation, and consumer. A mapping still in progress cannot enter a successor.
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "Reserved mappers may outlive shutdown. Disposing their semaphore or cancellation source would race token checks/release. Neither uses a wait handle; GC reclaims them after the last mapper releases its queue reference.")]
internal sealed class WorkerExecutionQueue
{
    // Admitted items in arrival order. Each holds a slot until it leaves the list, so the
    // list never exceeds the capacity. Whoever takes an item out (the consumer, the
    // shutdown drain, or its abandoning caller) owns the release of its slot.
    private readonly LinkedList<ExecutionWorkItem> _items = new();
    private readonly Lock _itemsLock = new();
    private TaskCompletionSource? _readable;
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _cancellation = new();
    private int _closed;
    private int _reservations;
    private long _reservedBytes;
    private readonly long _maxRetainedWorkBytes;

    public WorkerExecutionQueue(int generation, int capacity, int maxRetainedWorkBytes)
    {
        Generation = generation;
        _maxRetainedWorkBytes = maxRetainedWorkBytes;
        _slots = new SemaphoreSlim(capacity, capacity);
    }

    public int Generation { get; }
    public bool IsClosed => Volatile.Read(ref _closed) != 0;
    public int Reservations => Volatile.Read(ref _reservations);
    public long ReservedBytes => Interlocked.Read(ref _reservedBytes);
    public CancellationToken CancellationToken => _cancellation.Token;
    public Task Completion { get; set; } = Task.CompletedTask;

    public bool TryReserve(int bytes)
    {
        if (bytes <= 0 || bytes > _maxRetainedWorkBytes || IsClosed || !_slots.Wait(0)) return false;
        while (true)
        {
            var reserved = Interlocked.Read(ref _reservedBytes);
            if (reserved + bytes > _maxRetainedWorkBytes)
            {
                _slots.Release();
                return false;
            }
            if (Interlocked.CompareExchange(ref _reservedBytes, reserved + bytes, reserved) == reserved) break;
        }
        Interlocked.Increment(ref _reservations);
        if (!IsClosed) return true;
        ReleaseReservation(bytes);
        return false;
    }

    public bool TryWrite(ExecutionWorkItem item)
    {
        lock (_itemsLock)
        {
            if (IsClosed) return false;
            _items.AddLast(item);
            WakeReader();
            return true;
        }
    }

    public bool TryRead([NotNullWhen(true)] out ExecutionWorkItem? item)
    {
        lock (_itemsLock)
        {
            item = _items.First?.Value;
            if (item is null) return false;
            _items.RemoveFirst();
            return true;
        }
    }

    // Takes out an item its caller abandoned while it still waited here, dropping the
    // queue's reference to its request at once. False when the consumer or the drain
    // has already taken it out; that party then releases its slot instead.
    public bool TryRemove(ExecutionWorkItem item)
    {
        lock (_itemsLock) return _items.Remove(item);
    }

    // The single consumer reads until admission has closed and the queue is empty.
    public async IAsyncEnumerable<ExecutionWorkItem> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (await WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (TryRead(out var item)) yield return item;
        }
    }

    private async Task<bool> WaitToReadAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task readable;
            lock (_itemsLock)
            {
                if (_items.Count > 0) return true;
                if (IsClosed) return false;
                _readable ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                readable = _readable.Task;
            }
            // A wake for an item that was abandoned before this read finds the queue empty
            // and waits again; a write or closure always completes the current signal.
            await readable.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void WakeReader()
    {
        _readable?.TrySetResult();
        _readable = null;
    }

    public void ReleaseReservation(int bytes)
    {
        ReleaseBytes(bytes);
        ReleaseCountReservation();
    }

    public void ReleaseCountReservation()
    {
        Interlocked.Decrement(ref _reservations);
        _slots.Release();
    }

    public void ReleaseBytes(int bytes) => Interlocked.Add(ref _reservedBytes, -bytes);

    // Closes admission at once, without cancelling: reservations and writes fail from
    // here. The supervisor calls it under its history lock to report closure with it.
    public void CloseAdmission()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        lock (_itemsLock) WakeReader();
    }

    public async Task CloseAsync()
    {
        CloseAdmission();
        await _cancellation.CancelAsync().ConfigureAwait(false);
    }
}
