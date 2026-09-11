using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Core.Search;

/// <summary>
/// <see cref="ISearchService"/> over an <see cref="IOrganizerRepository"/>. Keeps an index of
/// every attached item (the item plus its label/tag strings) that follows the repository's
/// <see cref="IOrganizerRepository.Changed"/> events: item events update single entries, list
/// and project events their subtrees, <see cref="ChangeKind.Reset"/> and
/// <see cref="ChangeKind.StructureChanged"/> rebuild everything. Searches scan the index in
/// memory; there is no external index in v1.
/// </summary>
public sealed class SearchService : ISearchService, IDisposable
{
    private readonly IOrganizerRepository _repository;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private Dictionary<Item, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public SearchService(IOrganizerRepository repository, ILogger<SearchService>? logger = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? NullLogger<SearchService>.Instance;
        _repository.Changed += OnRepositoryChanged;
        if (_repository.IsLoaded)
        {
            Rebuild();
        }
    }

    /// <summary>Number of items in the index.</summary>
    public int IndexedCount
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    public IReadOnlyList<SearchHit> Search(SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.IsEmpty)
        {
            return [];
        }

        Entry[] entries;
        lock (_lock)
        {
            entries = _entries.Values.ToArray();
        }

        var matcher = new SearchMatcher(query);
        var hits = new List<SearchHit>();
        foreach (Entry entry in entries)
        {
            if (entry.Item.List is null)
            {
                continue; // detached since it was indexed
            }

            if (matcher.Match(entry.Item, entry.Labels) is { } hit)
            {
                hits.Add(hit);
            }
        }

        hits.Sort(static (a, b) =>
        {
            int byScore = b.Score.CompareTo(a.Score);
            return byScore != 0 ? byScore : b.Item.Updated.CompareTo(a.Item.Updated);
        });

        if (query.Limit > 0 && hits.Count > query.Limit)
        {
            hits.RemoveRange(query.Limit, hits.Count - query.Limit);
        }

        return hits;
    }

    /// <summary>Re-indexes everything from the repository's current state.</summary>
    public void Rebuild()
    {
        var entries = new Dictionary<Item, Entry>(ReferenceEqualityComparer.Instance);
        foreach (Project project in _repository.Projects)
        {
            foreach (ItemList list in project.Lists.ToArray())
            {
                foreach (Item item in list.Items.ToArray())
                {
                    entries[item] = Entry.For(item);
                }
            }
        }

        lock (_lock)
        {
            _entries = entries;
        }

        _logger.LogDebug("Search index rebuilt: {Count} items", entries.Count);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _repository.Changed -= OnRepositoryChanged;
    }

    private void OnRepositoryChanged(object? sender, RepositoryChangedEventArgs e)
    {
        try
        {
            Apply(e);
        }
        catch (Exception ex)
        {
            // The index must never break the change that triggered it; fall back to a full rebuild.
            _logger.LogWarning(ex, "Search index update for {Change} failed; rebuilding", e);
            Rebuild();
        }
    }

    private void Apply(RepositoryChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case ChangeKind.Reset:
            case ChangeKind.StructureChanged:
                Rebuild();
                break;

            case ChangeKind.ItemAdded:
            case ChangeKind.ItemChanged:
                lock (_lock)
                {
                    if (e.PreviousItem is { } replaced && !ReferenceEquals(replaced, e.Item))
                    {
                        _entries.Remove(replaced);
                    }

                    if (e.Item is { } item)
                    {
                        _entries[item] = Entry.For(item);
                    }
                }

                break;

            case ChangeKind.ItemRemoved:
                lock (_lock)
                {
                    if (e.Item is { } removed)
                    {
                        _entries.Remove(removed);
                    }
                }

                break;

            case ChangeKind.ItemMoved:
                lock (_lock)
                {
                    if (e.PreviousItem is { } original)
                    {
                        _entries.Remove(original);
                    }

                    if (e.Item is { } moved)
                    {
                        _entries[moved] = Entry.For(moved);
                    }
                }

                break;

            case ChangeKind.ListAdded when e.List is { } list:
                AddAll(list.Items.ToArray());
                break;

            case ChangeKind.ProjectAdded when e.Project is { } project:
                AddAll(project.Lists.ToArray().SelectMany(l => l.Items.ToArray()));
                break;

            case ChangeKind.ListRemoved when e.List is { } list:
                RemoveWhere(entry => ReferenceEquals(entry.Item.List, list) || entry.Item.List is null);
                break;

            case ChangeKind.ProjectRemoved when e.Project is { } project:
                RemoveWhere(entry => entry.Item.List is null || ReferenceEquals(entry.Item.List.Project, project));
                break;

            // Renames and reorders change nothing the index holds: names are read from the model at query time.
        }
    }

    private void AddAll(IEnumerable<Item> items)
    {
        lock (_lock)
        {
            foreach (Item item in items)
            {
                _entries[item] = Entry.For(item);
            }
        }
    }

    private void RemoveWhere(Func<Entry, bool> predicate)
    {
        lock (_lock)
        {
            foreach (Item item in _entries.Values.Where(predicate).Select(e => e.Item).ToArray())
            {
                _entries.Remove(item);
            }
        }
    }

    /// <summary>An indexed item with its label/tag strings captured at index time.</summary>
    private sealed record Entry(Item Item, IReadOnlyList<string> Labels)
    {
        public static Entry For(Item item) => new(item, SearchMatcher.LabelsOf(item));
    }
}
