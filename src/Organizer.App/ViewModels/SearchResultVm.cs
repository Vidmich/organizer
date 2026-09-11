using Organizer.App.Services;
using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.App.ViewModels;

/// <summary>One search hit as shown in the suggestion list and on the results page.</summary>
public sealed class SearchResultVm
{
    public SearchResultVm(SearchHit hit)
    {
        Hit = hit ?? throw new ArgumentNullException(nameof(hit));
        Item item = hit.Item;
        Glyph = TreeGlyphs.ForItem(item);
        Title = item.Title.Length == 0 ? "Untitled" : item.Title;
        IdText = $"#{item.Id}";
        ProjectName = hit.Project?.Name ?? "";
        ListName = hit.List?.Name ?? "";
        Location = $"{ProjectName} › {ListName}";
        Snippet = hit.Snippet;
        Detail = Snippet.Length == 0 ? $"{Location} · {IdText}" : $"{Location} · {IdText} · {Snippet}";
    }

    public SearchHit Hit { get; }

    public Item Item => Hit.Item;

    public string Glyph { get; }

    public string Title { get; }

    public string IdText { get; }

    public string ProjectName { get; }

    public string ListName { get; }

    /// <summary><c>Project › List</c>.</summary>
    public string Location { get; }

    public string Snippet { get; }

    public bool HasSnippet => Snippet.Length > 0;

    /// <summary>Second line of a suggestion: location, id and snippet.</summary>
    public string Detail { get; }

    /// <summary>What the AutoSuggestBox shows after choosing this suggestion.</summary>
    public override string ToString() => Title;
}

/// <summary>The hits of one project on the results page, in rank order.</summary>
public sealed class SearchGroupVm : List<SearchResultVm>
{
    public SearchGroupVm(string project, string glyph, IEnumerable<SearchResultVm> hits)
        : base(hits)
    {
        Project = project;
        Glyph = glyph;
    }

    public string Project { get; }

    public string Glyph { get; }

    public string CountText => Count == 1 ? "1 result" : $"{Count} results";
}
