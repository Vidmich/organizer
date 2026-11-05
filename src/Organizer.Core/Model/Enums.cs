namespace Organizer.Core.Model;

/// <summary>Kind of list; determines which <see cref="Item"/> subclass its items use.</summary>
public enum ListType
{
    Issues,
    Tasks,
    Notes,
}

/// <summary>Workflow state of an <see cref="Issue"/>.</summary>
public enum IssueStatus
{
    /// <summary>Written down, not yet taken up: the status a new issue starts with.</summary>
    Planned,

    Open,
    InProgress,
    Resolved,
    Closed,

    /// <summary>Put away: out of the tree and hidden on the list page unless asked for.</summary>
    Archived,
}

/// <summary>Priority of an <see cref="Issue"/> or <see cref="TaskItem"/>.</summary>
public enum Priority
{
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>
/// Maps enums to/from the lower-case, dash-separated names used in front matter
/// (<c>in-progress</c>, <c>issues</c>, ...). Parsing is case-insensitive and ignores
/// <c>-</c>, <c>_</c> and spaces, so <c>InProgress</c>, <c>in_progress</c> and <c>in progress</c> all match.
/// </summary>
public static class EnumNames
{
    public static string ToName<TEnum>(TEnum value) where TEnum : struct, Enum => ToName(typeof(TEnum), value);

    /// <summary>Non-generic overload for boxed enum values.</summary>
    public static string ToName(Type enumType, object value)
    {
        string raw = Enum.GetName(enumType, value) ?? value.ToString() ?? "";
        var sb = new System.Text.StringBuilder(raw.Length + 4);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    sb.Append('-');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    public static bool TryParse<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string key = Normalize(text);
        foreach (TEnum candidate in Enum.GetValues<TEnum>())
        {
            if (Normalize(candidate.ToString()) == key)
            {
                value = candidate;
                return true;
            }
        }

        return false;
    }

    private static string Normalize(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c is '-' or '_' or ' ')
            {
                continue;
            }

            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }
}
