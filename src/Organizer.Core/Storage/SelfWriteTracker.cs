using System.Collections.Concurrent;

namespace Organizer.Core.Storage;

/// <summary>
/// Remembers which paths the app itself wrote recently so a file watcher can tell the app's own
/// saves apart from external edits. Thread-safe. Shared between <see cref="FileOrganizerStore"/>
/// (marks) and the watcher (queries).
/// </summary>
public sealed class SelfWriteTracker
{
    /// <summary>Default window in which a watcher event for a marked path counts as our own.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(2);

    private const int PruneThreshold = 4096;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _marks = new(PathGuard.PathComparer);
    private readonly TimeProvider _time;

    public SelfWriteTracker(TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
    }

    public int Count => _marks.Count;

    /// <summary>Records that <paramref name="path"/> was just written, created, renamed or deleted by the app.</summary>
    public void Mark(string path)
    {
        _marks[PathGuard.Normalize(path)] = _time.GetUtcNow();
        if (_marks.Count > PruneThreshold)
        {
            Prune(DefaultWindow);
        }
    }

    /// <summary>True if <paramref name="path"/> was marked within <paramref name="window"/> (default 2 s).</summary>
    public bool IsSelfWrite(string path, TimeSpan? window = null)
    {
        if (!_marks.TryGetValue(PathGuard.Normalize(path), out DateTimeOffset when))
        {
            return false;
        }

        return _time.GetUtcNow() - when <= (window ?? DefaultWindow);
    }

    /// <summary>Removes marks older than <paramref name="maxAge"/>.</summary>
    public void Prune(TimeSpan maxAge)
    {
        DateTimeOffset cutoff = _time.GetUtcNow() - maxAge;
        foreach (var kv in _marks)
        {
            if (kv.Value < cutoff)
            {
                _marks.TryRemove(kv);
            }
        }
    }
}
