using System.Text;
using Organizer.Core.Model;

namespace Organizer.Core.Search;

/// <summary>
/// What to look for: free text (every term must match) plus optional metadata filters. Built
/// directly or parsed from a query string with prefixes (<see cref="Parse"/>).
/// </summary>
public sealed record SearchQuery
{
    /// <summary>Default number of hits returned.</summary>
    public const int DefaultLimit = 50;

    /// <summary>
    /// Free text. Whitespace separates terms; <c>"quoted words"</c> form one term; <c>#12</c>
    /// matches an item id. Every term must match somewhere in the item (title, body, labels, tags).
    /// </summary>
    public string Text { get; init; } = "";

    /// <summary>Only items of the project with this name (case-insensitive).</summary>
    public string? Project { get; init; }

    /// <summary>Only items in lists of this type.</summary>
    public ListType? Type { get; init; }

    /// <summary>Only issues with this status (excludes tasks and notes).</summary>
    public IssueStatus? Status { get; init; }

    /// <summary>
    /// <c>true</c>: only done tasks and resolved/closed issues; <c>false</c>: only open ones.
    /// Notes are neither and are excluded when this is set.
    /// </summary>
    public bool? Done { get; init; }

    /// <summary>Only issues and tasks with this priority.</summary>
    public Priority? Priority { get; init; }

    /// <summary>Only items carrying this label (issues) or tag (any item), compared case-insensitively.</summary>
    public string? Label { get; init; }

    /// <summary>Maximum number of hits; zero or negative means no limit.</summary>
    public int Limit { get; init; } = DefaultLimit;

    /// <summary>The terms of <see cref="Text"/> (quotes removed, empty ones dropped). Computed on each call; <see cref="SearchMatcher"/> caches them.</summary>
    public IReadOnlyList<string> Terms => Tokenize(Text).ToArray();

    /// <summary>True when at least one metadata filter is set.</summary>
    public bool HasFilters => Project is not null || Type is not null || Status is not null || Done is not null || Priority is not null || Label is not null;

    /// <summary>True when there is nothing to search for: no terms and no filters.</summary>
    public bool IsEmpty => Terms.Count == 0 && !HasFilters;

    /// <summary>
    /// Parses a query string. Recognized prefixes (case-insensitive, value may be quoted):
    /// <c>project:name</c>, <c>type:issues|tasks|notes</c>, <c>status:open|in-progress|resolved|closed</c>,
    /// <c>priority:low|medium|high|critical</c>, <c>label:name</c>, <c>is:open|done|closed</c>.
    /// A prefix with a value that is not understood stays part of the text. Later prefixes win.
    /// </summary>
    public static SearchQuery Parse(string? input)
    {
        var query = new SearchQuery();
        if (string.IsNullOrWhiteSpace(input))
        {
            return query;
        }

        var text = new StringBuilder();
        foreach (string token in Tokenize(input))
        {
            if (TryApplyPrefix(token, ref query))
            {
                continue;
            }

            if (text.Length > 0)
            {
                text.Append(' ');
            }

            // Phrases keep their quotes so Terms tokenizes them back into one term.
            text.Append(token.Contains(' ') ? $"\"{token}\"" : token);
        }

        return query with { Text = text.ToString() };
    }

    private static bool TryApplyPrefix(string token, ref SearchQuery query)
    {
        int colon = token.IndexOf(':');
        if (colon <= 0 || colon == token.Length - 1)
        {
            return false;
        }

        string key = token[..colon];
        string value = token[(colon + 1)..].Trim();
        if (value.Length == 0)
        {
            return false;
        }

        switch (key.ToLowerInvariant())
        {
            case "project":
                query = query with { Project = value };
                return true;
            case "label":
            case "tag":
                query = query with { Label = value };
                return true;
            case "type" when EnumNames.TryParse(value, out ListType type):
                query = query with { Type = type };
                return true;
            case "status" when EnumNames.TryParse(value, out IssueStatus status):
                query = query with { Status = status };
                return true;
            case "priority" when EnumNames.TryParse(value, out Priority priority):
                query = query with { Priority = priority };
                return true;
            case "is":
                switch (value.ToLowerInvariant())
                {
                    case "open":
                        query = query with { Done = false };
                        return true;
                    case "done":
                    case "closed":
                        query = query with { Done = true };
                        return true;
                    default:
                        return false;
                }

            default:
                return false;
        }
    }

    /// <summary>Splits on whitespace; double quotes group words (and may follow a prefix: <c>project:"No project"</c>).</summary>
    internal static IEnumerable<string> Tokenize(string input)
    {
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in input)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Project is not null)
        {
            parts.Add($"project:{Quote(Project)}");
        }

        if (Type is { } type)
        {
            parts.Add($"type:{EnumNames.ToName(type)}");
        }

        if (Status is { } status)
        {
            parts.Add($"status:{EnumNames.ToName(status)}");
        }

        if (Priority is { } priority)
        {
            parts.Add($"priority:{EnumNames.ToName(priority)}");
        }

        if (Label is not null)
        {
            parts.Add($"label:{Quote(Label)}");
        }

        if (Done is { } done)
        {
            parts.Add(done ? "is:done" : "is:open");
        }

        if (Text.Length > 0)
        {
            parts.Add(Text);
        }

        return string.Join(' ', parts);
    }

    private static string Quote(string value) => value.Contains(' ') ? $"\"{value}\"" : value;
}
