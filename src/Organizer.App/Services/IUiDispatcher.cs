using Microsoft.UI.Dispatching;

namespace Organizer.App.Services;

/// <summary>Marshals work onto the UI thread. View models use this instead of touching <see cref="DispatcherQueue"/> directly.</summary>
public interface IUiDispatcher
{
    bool HasThreadAccess { get; }

    /// <summary>Queues <paramref name="action"/> on the UI thread (runs immediately when already there).</summary>
    void Post(Action action);

    /// <summary>Runs <paramref name="action"/> on the UI thread and completes when it has run.</summary>
    Task RunAsync(Action action);
}

/// <summary><see cref="IUiDispatcher"/> over the main window's <see cref="DispatcherQueue"/>.</summary>
public sealed class DispatcherQueueUiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _queue;

    public DispatcherQueueUiDispatcher(DispatcherQueue queue)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
    }

    public bool HasThreadAccess => _queue.HasThreadAccess;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_queue.HasThreadAccess)
        {
            action();
            return;
        }

        if (!_queue.TryEnqueue(() => action()))
        {
            throw new InvalidOperationException("The UI dispatcher is shutting down.");
        }
    }

    public Task RunAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_queue.HasThreadAccess)
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = _queue.TryEnqueue(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (!queued)
        {
            tcs.SetException(new InvalidOperationException("The UI dispatcher is shutting down."));
        }

        return tcs.Task;
    }
}
