using Organizer.Core.Model;

namespace Organizer.Core.Search;

/// <summary>Where the best match of a hit was found, best first.</summary>
public enum SearchField
{
    /// <summary>Nothing textual matched: the query had filters only.</summary>
    None,
    Body,
    Label,
    Title,
    Id,
}

/// <summary>
/// One search result: the item, a short piece of its body around the first match (or the start
/// of the body when the match was elsewhere; empty for an empty body), the field of the best
/// match and a score to rank by (higher is better; ties are broken by <see cref="Item.Updated"/>).
/// </summary>
public sealed record SearchHit(Item Item, string Snippet, SearchField Field, double Score)
{
    public ItemList? List => Item.List;

    public Project? Project => Item.List?.Project;
}
