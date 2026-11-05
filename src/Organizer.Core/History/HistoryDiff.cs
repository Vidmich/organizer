using Organizer.Core.Model;

namespace Organizer.Core.History;

/// <summary>The field changes between two versions of an item, as history entries record them.</summary>
public static class HistoryDiff
{
    public const string Title = "title";
    public const string Status = "status";
    public const string Priority = "priority";
    public const string Labels = "labels";
    public const string Tags = "tags";

    /// <summary>The milestone a task belongs to ("#3 Release 1.0").</summary>
    public const string Milestone = "milestone";

    public const string Done = "done";
    public const string Due = "due";

    /// <summary>"task" or "milestone".</summary>
    public const string Kind = "kind";

    /// <summary>The list an item was moved from and to ("Work/Issues #12").</summary>
    public const string List = "list";

    /// <summary>
    /// The fields that differ from <paramref name="before"/> to <paramref name="after"/>, in a fixed
    /// order, and whether the body changed. Fields the two kinds of item do not share (an issue's
    /// status, a task's due date) only count when both are of that kind. <paramref name="list"/>
    /// names the milestones (their titles); without it they read "#3".
    /// </summary>
    public static (IReadOnlyList<FieldChange> Changes, bool BodyChanged) Compare(Item before, Item after, ItemList? list = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changes = new List<FieldChange>();
        void Add(string field, string? from, string? to)
        {
            if (!string.Equals(from, to, StringComparison.Ordinal))
            {
                changes.Add(new FieldChange(field, from, to));
            }
        }

        Add(Title, before.Title, after.Title);
        switch (before, after)
        {
            case (Issue a, Issue b):
                Add(Status, EnumNames.ToName(a.Status), EnumNames.ToName(b.Status));
                Add(Priority, EnumNames.ToName(a.Priority), EnumNames.ToName(b.Priority));
                Add(Labels, Join(a.Labels), Join(b.Labels));
                break;
            case (TaskItem a, TaskItem b):
                Add(Kind, a.IsMilestone ? "milestone" : "task", b.IsMilestone ? "milestone" : "task");
                Add(Milestone, MilestoneName(a, list), MilestoneName(b, list));
                Add(Done, a.Done ? "yes" : "no", b.Done ? "yes" : "no");
                Add(Due, a.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), b.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                Add(Priority, EnumNames.ToName(a.Priority), EnumNames.ToName(b.Priority));
                break;
        }

        Add(Tags, Join(before.Tags), Join(after.Tags));
        return (changes, !Normalize(before.Body).Equals(Normalize(after.Body), StringComparison.Ordinal));
    }

    /// <summary>True when the two versions have the same fields and body (times, order and the file's line endings aside).</summary>
    public static bool SameContent(Item a, Item b)
    {
        var (changes, body) = Compare(a, b);
        return changes.Count == 0 && !body;
    }

    /// <summary>
    /// The changes of two entries in a row as one: each field goes from its value before the first
    /// to its value after the second, and drops out when that is no change at all.
    /// </summary>
    public static IReadOnlyList<FieldChange> Combine(IReadOnlyList<FieldChange> first, IReadOnlyList<FieldChange> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);

        var result = new List<FieldChange>();
        foreach (FieldChange change in first)
        {
            FieldChange? later = second.FirstOrDefault(c => c.Field == change.Field);
            string? to = later is null ? change.To : later.To;
            if (!string.Equals(change.From, to, StringComparison.Ordinal))
            {
                result.Add(change with { To = to });
            }
        }

        result.AddRange(second.Where(c => !first.Any(f => f.Field == c.Field)));
        return result;
    }

    /// <summary>"Title", "Status", "Milestone", ... for showing a field name.</summary>
    public static string DisplayName(string field) => field switch
    {
        Kind => "Type",
        _ => field.Length == 0 ? field : char.ToUpperInvariant(field[0]) + field[1..],
    };

    private static string? Join(IEnumerable<string> values)
    {
        string joined = string.Join(", ", values);
        return joined.Length == 0 ? null : joined;
    }

    private static string? MilestoneName(TaskItem task, ItemList? list)
    {
        if (task.IsMilestone || task.ParentId is not { } id)
        {
            return null;
        }

        Item? milestone = list?.Items.ToArray().FirstOrDefault(i => i.Id == id);
        return milestone is null || milestone.Title.Length == 0 ? $"#{id}" : $"#{id} {milestone.Title}";
    }

    private static string Normalize(string body) => body.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
}
