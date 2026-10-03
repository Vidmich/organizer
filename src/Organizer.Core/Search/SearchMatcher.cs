using System.Text;
using Organizer.Core.Model;

namespace Organizer.Core.Search;

/// <summary>
/// Applies one <see cref="SearchQuery"/> to items: the metadata filters must pass and every term
/// must occur (case-insensitively) in the title, a label/tag or the body; <c>#12</c> matches the
/// id. Scores rank id > title > label > body matches. Shared by the search service and the
/// per-list quick filter, so both understand the same syntax.
/// </summary>
public sealed class SearchMatcher
{
    /// <summary>Characters kept on each side of the first body match in a snippet.</summary>
    public const int SnippetRadius = 60;

    private const double IdScore = 5;
    private const double TitleScore = 3;
    private const double TitlePrefixBonus = 0.5;
    private const double LabelScore = 2;
    private const double BodyScore = 1;
    private const StringComparison Comparison = StringComparison.OrdinalIgnoreCase;

    private readonly Term[] _terms;

    private readonly bool _matchesAll;

    public SearchMatcher(SearchQuery query)
    {
        Query = query ?? throw new ArgumentNullException(nameof(query));
        _terms = query.Terms.Select(Term.Parse).ToArray();
        _matchesAll = _terms.Length == 0 && !query.HasFilters;
    }

    public SearchQuery Query { get; }

    /// <summary>True when there are no terms (the filters may still exclude items).</summary>
    public bool HasTerms => _terms.Length > 0;

    /// <summary>Labels of an issue plus the tags of any item: the strings label matches run over.</summary>
    public static IReadOnlyList<string> LabelsOf(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item is Issue issue)
        {
            return issue.Labels.Count == 0 ? item.Tags.ToArray() : issue.Labels.Concat(item.Tags).ToArray();
        }

        return item.Tags.ToArray();
    }

    /// <summary>
    /// Whether <paramref name="item"/> passes the filters and contains every term: the same answer as
    /// <see cref="Match(Item)"/> being non-null, without the score and the snippet, gathering the
    /// labels only when a label filter or a term needs them, and at once for an empty query. List
    /// pages ask this for every row on every change.
    /// </summary>
    public bool IsMatch(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_matchesAll)
        {
            return true;
        }

        IReadOnlyList<string>? labels = null;
        if (!PassesFilters(item, labels))
        {
            return false;
        }

        foreach (Term term in _terms)
        {
            if (term.Id is { } id)
            {
                if (item.Id != id)
                {
                    return false;
                }
            }
            else if (!item.Title.Contains(term.Text, Comparison) && !item.Body.Contains(term.Text, Comparison)
                && !(labels ??= LabelsOf(item)).Any(l => l.Contains(term.Text, Comparison)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Scores <paramref name="item"/>, or returns null when it does not match.</summary>
    public SearchHit? Match(Item item) => Match(item, LabelsOf(item));

    /// <summary>Scores <paramref name="item"/> with precomputed <paramref name="labels"/> (see <see cref="LabelsOf"/>), or returns null when it does not match.</summary>
    public SearchHit? Match(Item item, IReadOnlyList<string> labels)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(labels);
        if (!PassesFilters(item, labels))
        {
            return null;
        }

        double score = 0;
        var best = SearchField.None;
        int firstBodyMatch = -1;
        int firstBodyLength = 0;
        foreach (Term term in _terms)
        {
            SearchField field;
            if (term.Id is { } id)
            {
                if (item.Id != id)
                {
                    return null;
                }

                score += IdScore;
                field = SearchField.Id;
            }
            else
            {
                int at = item.Body.IndexOf(term.Text, Comparison);
                if (at >= 0 && (firstBodyMatch < 0 || at < firstBodyMatch))
                {
                    firstBodyMatch = at;
                    firstBodyLength = term.Text.Length;
                }

                if (item.Title.Contains(term.Text, Comparison))
                {
                    score += TitleScore + (item.Title.StartsWith(term.Text, Comparison) ? TitlePrefixBonus : 0);
                    field = SearchField.Title;
                }
                else if (labels.Any(l => l.Contains(term.Text, Comparison)))
                {
                    score += LabelScore;
                    field = SearchField.Label;
                }
                else if (at >= 0)
                {
                    score += BodyScore;
                    field = SearchField.Body;
                }
                else
                {
                    return null;
                }
            }

            if (field > best)
            {
                best = field;
            }
        }

        string snippet = firstBodyMatch >= 0 ? Snippet(item.Body, firstBodyMatch, firstBodyLength) : BodyStart(item.Body);
        return new SearchHit(item, snippet, best, score);
    }

    /// <summary>The query's filters; <paramref name="labels"/> are gathered here when null and a label filter needs them.</summary>
    private bool PassesFilters(Item item, IReadOnlyList<string>? labels)
    {
        SearchQuery q = Query;
        if (q.Type is { } type && item.ListType != type)
        {
            return false;
        }

        if (q.Project is { } project && !string.Equals(item.List?.Project.Name, project.Trim(), Comparison))
        {
            return false;
        }

        if (q.Status is { } status && (item is not Issue issue || issue.Status != status))
        {
            return false;
        }

        if (q.Priority is { } priority)
        {
            bool ok = item switch
            {
                Issue i => i.Priority == priority,
                TaskItem t => t.Priority == priority,
                _ => false,
            };
            if (!ok)
            {
                return false;
            }
        }

        if (q.Done is { } done)
        {
            bool ok = item switch
            {
                TaskItem t => t.Done == done,
                Issue i => i.IsClosed == done,
                _ => false,
            };
            if (!ok)
            {
                return false;
            }
        }

        if (q.Label is { } label && !(labels ?? LabelsOf(item)).Any(l => string.Equals(l, label.Trim(), Comparison)))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Up to <see cref="SnippetRadius"/> characters on each side of the match at
    /// <paramref name="at"/>, line breaks collapsed to spaces, with <c>…</c> where text was cut.
    /// </summary>
    public static string Snippet(string body, int at, int length)
    {
        ArgumentNullException.ThrowIfNull(body);
        int start = Math.Max(0, at - SnippetRadius);
        int end = Math.Min(body.Length, at + length + SnippetRadius);
        string text = Collapse(body.AsSpan(start, end - start));
        return (start > 0 ? "…" : "") + text + (end < body.Length ? "…" : "");
    }

    /// <summary>The first <c>2 × SnippetRadius</c> characters of the body, or an empty string.</summary>
    public static string BodyStart(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Length == 0)
        {
            return "";
        }

        int end = Math.Min(body.Length, 2 * SnippetRadius);
        string text = Collapse(body.AsSpan(0, end));
        return text + (end < body.Length ? "…" : "");
    }

    /// <summary>Collapses whitespace runs (line breaks included) to single spaces and drops Markdown heading markers at line starts.</summary>
    private static string Collapse(ReadOnlySpan<char> text)
    {
        var sb = new StringBuilder(text.Length);
        bool space = false;
        bool lineStart = true;
        foreach (char c in text)
        {
            if (c is '\n' or '\r')
            {
                space = true;
                lineStart = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            if (c == '#' && lineStart)
            {
                continue; // "# Heading" → "Heading"
            }

            lineStart = false;
            if (space && sb.Length > 0)
            {
                sb.Append(' ');
            }

            space = false;
            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>A parsed term: either text or an <c>#id</c>.</summary>
    private readonly record struct Term(string Text, int? Id)
    {
        public static Term Parse(string term) =>
            term.Length > 1 && term[0] == '#' && int.TryParse(term.AsSpan(1), out int id) && id >= 0
                ? new Term(term, id)
                : new Term(term, null);
    }
}
