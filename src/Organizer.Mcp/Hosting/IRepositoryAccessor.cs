using Organizer.Core.Search;
using Organizer.Core.Storage;

namespace Organizer.Mcp.Hosting;

/// <summary>
/// Hands the MCP tools the repository of the data folder that is currently open, and the search
/// service indexing it. The app swaps repositories when the data folder changes, so tools resolve
/// <see cref="Current"/> per call instead of holding on to an instance.
/// </summary>
public interface IRepositoryAccessor
{
    /// <summary>The open repository, or null while no data folder is open.</summary>
    IOrganizerRepository? Current { get; }

    /// <summary>Search over <see cref="Current"/>, or null while no data folder is open.</summary>
    ISearchService? Search { get; }
}

/// <summary><see cref="IRepositoryAccessor"/> over one fixed repository (tests, command-line hosts); owns a <see cref="SearchService"/> for it.</summary>
public sealed class FixedRepositoryAccessor : IRepositoryAccessor, IDisposable
{
    private IOrganizerRepository? _current;
    private SearchService? _search;

    public FixedRepositoryAccessor(IOrganizerRepository? repository)
    {
        Current = repository;
    }

    public IOrganizerRepository? Current
    {
        get => _current;
        set
        {
            if (ReferenceEquals(_current, value))
            {
                return;
            }

            _search?.Dispose();
            _current = value;
            _search = value is null ? null : new SearchService(value);
        }
    }

    public ISearchService? Search => _search;

    public void Dispose() => Current = null;
}
