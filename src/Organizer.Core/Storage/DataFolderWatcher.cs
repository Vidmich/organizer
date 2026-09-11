using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Organizer.Core.Storage;

/// <summary>
/// Watches the repository's data folder and feeds external changes into
/// <see cref="IOrganizerRepository.SyncAsync"/>. Events are debounced (<see cref="Debounce"/>) and
/// coalesced per path; <c>.tmp</c> files, dot-folders and paths the store wrote itself
/// (<see cref="SelfWriteTracker"/>) are ignored. A watcher buffer overflow triggers a full reload.
/// </summary>
public sealed class DataFolderWatcher : IDisposable
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);

    private readonly IOrganizerRepository _repository;
    private readonly ILogger _logger;
    private readonly ChangeDebouncer _debouncer;
    private readonly Lock _lock = new();
    private FileSystemWatcher? _watcher;
    private bool _disposed;

    public DataFolderWatcher(
        IOrganizerRepository repository,
        TimeSpan? debounce = null,
        TimeProvider? time = null,
        ILogger<DataFolderWatcher>? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? NullLogger<DataFolderWatcher>.Instance;
        Debounce = debounce ?? DefaultDebounce;
        _debouncer = new ChangeDebouncer(Debounce, FlushAsync, time: time, logger: _logger);
        _debouncer.FlushFailed += (_, ex) => SyncFailed?.Invoke(this, ex);
    }

    /// <summary>Quiet period before a burst of file system events is applied.</summary>
    public TimeSpan Debounce { get; }

    /// <summary>The folder being watched: the store's root.</summary>
    public string RootPath => _repository.Store.RootPath;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _watcher is { EnableRaisingEvents: true };
            }
        }
    }

    /// <summary>True while changes are queued or being applied.</summary>
    public bool IsBusy => _debouncer.IsBusy;

    /// <summary>Raised (on a worker thread) when applying a batch of changes failed.</summary>
    public event EventHandler<Exception>? SyncFailed;

    /// <summary>Starts watching <see cref="RootPath"/>. Creates the folder if needed; no-op when already running.</summary>
    public void Start()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_watcher is not null)
            {
                return;
            }

            Directory.CreateDirectory(RootPath);
            var watcher = new FileSystemWatcher(RootPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += OnFileSystemEvent;
            watcher.Changed += OnFileSystemEvent;
            watcher.Deleted += OnFileSystemEvent;
            watcher.Renamed += OnRenamed;
            watcher.Error += OnError;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }

        _logger.LogInformation("Watching {Root}", RootPath);
    }

    /// <summary>Stops watching; changes already queued are still applied. No-op when not running.</summary>
    public void Stop()
    {
        FileSystemWatcher? watcher;
        lock (_lock)
        {
            watcher = _watcher;
            _watcher = null;
        }

        if (watcher is null)
        {
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Dispose();
        _logger.LogInformation("Stopped watching {Root}", RootPath);
    }

    /// <summary>Applies queued changes now and waits until the repository is up to date.</summary>
    public Task FlushAsync(CancellationToken ct = default) => _debouncer.FlushAsync(ct);

    /// <summary>Manual refresh: drops queued changes and reloads everything from disk.</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        _debouncer.PostReset();
        return _debouncer.FlushAsync(ct);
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
        }

        Stop();
        _debouncer.Dispose();
    }

    /// <summary>Filters one raw event and queues the affected path(s). Exposed for tests.</summary>
    internal void OnFileSystemEvent(WatcherChangeTypes changeType, string fullPath, string? oldFullPath = null)
    {
        // A directory's LastWrite changes whenever a child is added or removed; the child's own
        // event carries that information, so directory "changes" are just noise.
        if (changeType == WatcherChangeTypes.Changed && Directory.Exists(fullPath))
        {
            return;
        }

        Enqueue(fullPath);
        if (oldFullPath is not null)
        {
            Enqueue(oldFullPath);
        }
    }

    private void Enqueue(string path)
    {
        if (DataPath.Classify(RootPath, path).Kind == DataPathKind.Ignored)
        {
            return;
        }

        if (_repository.Store.SelfWrites.IsSelfWrite(path))
        {
            _logger.LogTrace("Ignoring own write {Path}", path);
            return;
        }

        _logger.LogDebug("External change {Path}", path);
        _debouncer.Post(path);
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e) => OnFileSystemEvent(e.ChangeType, e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e) => OnFileSystemEvent(e.ChangeType, e.FullPath, e.OldFullPath);

    private void OnError(object sender, ErrorEventArgs e)
    {
        _logger.LogWarning(e.GetException(), "File watcher error; scheduling a full reload");
        _debouncer.PostReset();
    }

    private async Task FlushAsync(DebouncedBatch batch, CancellationToken ct)
    {
        if (batch.Reset)
        {
            await _repository.LoadAsync(ct).ConfigureAwait(false);
            return;
        }

        await _repository.SyncAsync(batch.Paths, ct).ConfigureAwait(false);
    }
}
