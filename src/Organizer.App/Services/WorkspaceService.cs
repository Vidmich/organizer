using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Organizer.App.Logging;
using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.App.Services;

/// <summary><see cref="IWorkspaceService"/> over <see cref="FileOrganizerStore"/>, <see cref="OrganizerRepository"/>, <see cref="DataFolderWatcher"/> and <see cref="SearchService"/>.</summary>
public sealed class WorkspaceService : IWorkspaceService, IDisposable
{
    private readonly ILoggerFactory _loggers;
    private readonly ILogger<WorkspaceService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SearchService? _search;

    public WorkspaceService(ILoggerFactory loggers)
    {
        _loggers = loggers ?? throw new ArgumentNullException(nameof(loggers));
        _logger = loggers.CreateLogger<WorkspaceService>();
    }

    public string? DataPath { get; private set; }

    public IOrganizerRepository? Repository { get; private set; }

    public DataFolderWatcher? Watcher { get; private set; }

    public ISearchService? Search => _search;

    public bool IsOpen => Repository is not null;

    public event EventHandler? Changed;

    public event EventHandler<Exception>? SyncFailed;

    public async Task OpenAsync(string dataPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataPath);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CloseCore();

            var store = new FileOrganizerStore(dataPath, logger: _loggers.CreateLogger<FileOrganizerStore>());
            var repository = new OrganizerRepository(store, _loggers.CreateLogger<OrganizerRepository>());
            var watcher = new DataFolderWatcher(repository, logger: _loggers.CreateLogger<DataFolderWatcher>());
            watcher.SyncFailed += OnSyncFailed;
            long started = Stopwatch.GetTimestamp();
            try
            {
                await repository.LoadAsync(ct).ConfigureAwait(false);
                watcher.Start();
            }
            catch
            {
                watcher.SyncFailed -= OnSyncFailed;
                watcher.Dispose();
                throw;
            }

            DataPath = store.RootPath;
            Repository = repository;
            Watcher = watcher;
            _search = new SearchService(repository, _loggers.CreateLogger<SearchService>());
            _logger.LogInformation(
                "Opened data folder {Path} ({Projects} projects, {Items} items) in {Elapsed} ms; {Memory}",
                store.RootPath, repository.Projects.Count, repository.Projects.Sum(p => p.Lists.Sum(l => l.Items.Count)), Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture),
                CrashReporter.MemoryFigures());
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task RefreshAsync(CancellationToken ct = default)
    {
        DataFolderWatcher? watcher = Watcher;
        if (watcher is not null)
        {
            return watcher.RefreshAsync(ct);
        }

        return Repository?.LoadAsync(ct) ?? Task.CompletedTask;
    }

    public void Close()
    {
        bool wasOpen;
        _gate.Wait();
        try
        {
            wasOpen = IsOpen;
            CloseCore();
        }
        finally
        {
            _gate.Release();
        }

        if (wasOpen)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Close();
        _gate.Dispose();
    }

    private void CloseCore()
    {
        DataFolderWatcher? watcher = Watcher;
        if (watcher is not null)
        {
            watcher.SyncFailed -= OnSyncFailed;
            watcher.Dispose();
        }

        if (DataPath is not null)
        {
            _logger.LogInformation("Closed data folder {Path}", DataPath);
        }

        _search?.Dispose();
        _search = null;
        Watcher = null;
        Repository = null;
        DataPath = null;
    }

    private void OnSyncFailed(object? sender, Exception ex) => SyncFailed?.Invoke(this, ex);
}
