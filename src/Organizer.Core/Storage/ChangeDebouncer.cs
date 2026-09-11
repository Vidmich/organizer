using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Organizer.Core.Storage;

/// <summary>A set of coalesced paths handed to the flush callback, or a request for a full reload.</summary>
/// <param name="Paths">Distinct paths (case-insensitive) in first-seen order; empty when <paramref name="Reset"/> is set.</param>
public sealed record DebouncedBatch(IReadOnlyList<string> Paths, bool Reset);

/// <summary>
/// Collects paths and flushes them as one batch once no new path has arrived for
/// <see cref="Delay"/>, or at the latest <see cref="MaxDelay"/> after the first one. Flushes never
/// overlap; a flush that throws is reported through <see cref="FlushFailed"/> and does not stop later ones.
/// </summary>
public sealed class ChangeDebouncer : IDisposable
{
    private readonly Func<DebouncedBatch, CancellationToken, Task> _flush;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly ITimer _timer;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _ct;
    private HashSet<string> _pending = new(PathGuard.PathComparer);
    private List<string> _pendingOrder = [];
    private bool _reset;
    private DateTimeOffset _batchStart;
    private Task _chain = Task.CompletedTask;
    private bool _disposed;

    public ChangeDebouncer(
        TimeSpan delay,
        Func<DebouncedBatch, CancellationToken, Task> flush,
        TimeSpan? maxDelay = null,
        TimeProvider? time = null,
        ILogger? logger = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        _flush = flush ?? throw new ArgumentNullException(nameof(flush));
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        Delay = delay;
        MaxDelay = maxDelay ?? delay * 5;
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxDelay, delay, nameof(maxDelay));
        _ct = _cts.Token;
        _timer = _time.CreateTimer(_ => TriggerFlush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Quiet period after the last <see cref="Post"/> before a flush.</summary>
    public TimeSpan Delay { get; }

    /// <summary>Upper bound on how long a continuously updated batch may wait.</summary>
    public TimeSpan MaxDelay { get; }

    /// <summary>Raised (on the flushing thread) when the flush callback throws.</summary>
    public event EventHandler<Exception>? FlushFailed;

    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>True while a batch is waiting for its timer or being flushed.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count > 0 || _reset || !_chain.IsCompleted;
            }
        }
    }

    /// <summary>Queues a path. Posting an already pending path only extends the quiet period.</summary>
    public void Post(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            bool first = _pending.Count == 0 && !_reset;
            if (_pending.Add(path))
            {
                _pendingOrder.Add(path);
            }

            Schedule(first);
        }
    }

    /// <summary>Requests a full reload instead of the pending paths (watcher overflow).</summary>
    public void PostReset()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            bool first = _pending.Count == 0 && !_reset;
            _reset = true;
            _pending.Clear();
            _pendingOrder.Clear();
            Schedule(first);
        }
    }

    /// <summary>Flushes whatever is pending right away and waits for all flushes to finish.</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        TriggerFlush();
        Task chain;
        lock (_lock)
        {
            chain = _chain;
        }

        await chain.WaitAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pending.Clear();
            _pendingOrder.Clear();
            _reset = false;
        }

        _timer.Dispose();
        _cts.Cancel();
        _cts.Dispose();
    }

    private void Schedule(bool firstInBatch)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (firstInBatch)
        {
            _batchStart = now;
        }

        DateTimeOffset due = Min(now + Delay, _batchStart + MaxDelay);
        TimeSpan wait = due - now;
        _timer.Change(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
    }

    private void TriggerFlush()
    {
        DebouncedBatch batch;
        lock (_lock)
        {
            if (_disposed || (_pending.Count == 0 && !_reset))
            {
                return;
            }

            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            batch = new DebouncedBatch(_reset ? [] : _pendingOrder, _reset);
            _pending = new HashSet<string>(PathGuard.PathComparer);
            _pendingOrder = [];
            _reset = false;
            Task previous = _chain;
            // Task.Run so the callback's synchronous prefix does not execute under the lock.
            _chain = Task.Run(() => RunAfterAsync(previous, batch));
        }
    }

    private async Task RunAfterAsync(Task previous, DebouncedBatch batch)
    {
        await previous.ConfigureAwait(false);
        if (_ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await _flush(batch, _ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Flushing {Count} changed path(s) failed", batch.Paths.Count);
            FlushFailed?.Invoke(this, ex);
        }
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
