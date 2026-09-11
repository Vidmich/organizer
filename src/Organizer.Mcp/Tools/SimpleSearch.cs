using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Mcp.Tools;

/// <summary>
/// Text search over the in-memory repository for the <c>search</c> tool until task 11 provides
/// the shared search service: case-insensitive, every term must match (title, labels/tags or
/// body), <c>#12</c> matches an id. Title matches rank above label matches above body matches;
/// ties go to the most recently updated item.
/// </summary>
internal static class SimpleSearch
{
    private const int SnippetRadius = 60;

    public static IReadOnlyList<SearchHit> Run(IOrganizerRepository repository, string query, Project? project, ListType? type, int limit)
    {
        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0 || limit <= 0)
        {
            return [];
        }

        var hits = new List<(SearchHit Hit, DateTimeOffset Updated)>();
        IEnumerable<Project> projects = project is null ? repository.Projects : [project];
        foreach (Project p in projects)
        {
            foreach (ItemList list in p.Lists.ToArray())
            {
                if (type is not null && list.Type != type)
                {
                    continue;
                }

                foreach (Item item in list.Items.ToArray())
                {
                    if (Score(item, terms) is { } scored)
                    {
                        hits.Add((new SearchHit(p.Name, list.Name, item.Id, item.Title, EnumNames.ToName(list.Type), scored.Snippet, scored.Score), item.Updated));
                    }
                }
            }
        }

        return hits
            .OrderByDescending(h => h.Hit.Score)
            .ThenByDescending(h => h.Updated)
            .Take(limit)
            .Select(h => h.Hit)
            .ToArray();
    }

    private static (double Score, string Snippet)? Score(Item item, string[] terms)
    {
        double score = 0;
        string? snippet = null;
        IEnumerable<string> labels = item is Issue issue ? issue.Labels.Concat(item.Tags) : item.Tags;
        string[] labelArray = labels.ToArray();

        foreach (string term in terms)
        {
            if (term.Length > 1 && term[0] == '#' && int.TryParse(term.AsSpan(1), out int id))
            {
                if (item.Id != id)
                {
                    return null;
                }

                score += 5;
                continue;
            }

            if (item.Title.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                score += 3;
                snippet ??= item.Title;
            }
            else if (labelArray.Any(l => l.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                score += 2;
                snippet ??= string.Join(", ", labelArray);
            }
            else
            {
                int at = item.Body.IndexOf(term, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    return null;
                }

                score += 1;
                snippet ??= Snippet(item.Body, at, term.Length);
            }
        }

        return (score, snippet ?? item.Title);
    }

    private static string Snippet(string body, int at, int length)
    {
        int start = Math.Max(0, at - SnippetRadius);
        int end = Math.Min(body.Length, at + length + SnippetRadius);
        string text = body[start..end].Replace('\n', ' ').Replace('\r', ' ').Trim();
        return (start > 0 ? "…" : "") + text + (end < body.Length ? "…" : "");
    }
}
