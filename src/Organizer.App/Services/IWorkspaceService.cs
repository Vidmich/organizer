using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.App.Services;

/// <summary>
/// The open data folder: store, repository and file watcher for one <see cref="DataPath"/>.
/// Switching the data folder disposes the whole set and creates a new one, so consumers must
/// re-resolve <see cref="Repository"/> after <see cref="Changed"/>.
/// </summary>
public interface IWorkspaceService
{
    string? DataPath { get; }

    IOrganizerRepository? Repository { get; }

    DataFolderWatcher? Watcher { get; }

    /// <summary>Search over <see cref="Repository"/>; its index follows the repository's events.</summary>
    ISearchService? Search { get; }

    bool IsOpen { get; }

    /// <summary>Raised on the calling thread after a folder was opened (<see cref="Repository"/> set) or closed (null).</summary>
    event EventHandler? Changed;

    /// <summary>Raised (on a worker thread) when the watcher could not apply external changes.</summary>
    event EventHandler<Exception>? SyncFailed;

    /// <summary>Closes the current folder (if any), loads <paramref name="dataPath"/> and starts watching it. Creates the folder and the default project.</summary>
    Task OpenAsync(string dataPath, CancellationToken ct = default);

    /// <summary>Reloads everything from disk (F5).</summary>
    Task RefreshAsync(CancellationToken ct = default);

    /// <summary>Stops the watcher and forgets the repository.</summary>
    void Close();
}
