namespace Organizer.Core.Search;

/// <summary>Full-text search over the open repository. Thread-safe; results are ranked best first.</summary>
public interface ISearchService
{
    /// <summary>
    /// Runs <paramref name="query"/> and returns at most <see cref="SearchQuery.Limit"/> hits,
    /// best first (score desc, then most recently updated). An empty query (no terms, no filters)
    /// returns nothing.
    /// </summary>
    IReadOnlyList<SearchHit> Search(SearchQuery query);
}
