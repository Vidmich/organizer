using Organizer.Core.History;
using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.Mcp.Tools;

/// <summary>A project as returned by the tools.</summary>
public sealed record ProjectInfo(string Name, bool IsDefault, string? Description, DateTimeOffset Created, string Path, IReadOnlyList<ListInfo> Lists)
{
    public static ProjectInfo From(Project project) =>
        new(
            project.Name,
            project.IsDefault,
            string.IsNullOrWhiteSpace(project.Description) ? null : project.Description,
            project.Created,
            project.Path,
            project.Lists.ToArray().Select(ListInfo.From).ToArray());
}

/// <summary>
/// A list as returned by the tools; <see cref="Type"/> is <c>issues</c>, <c>tasks</c> or
/// <c>notes</c>. <see cref="OpenCount"/> is the number of open issues / undone tasks (milestones
/// not counted); null for notes.
/// </summary>
public sealed record ListInfo(string Project, string Name, string Type, int ItemCount, int? OpenCount)
{
    public static ListInfo From(ItemList list) => new(
        list.Project.Name,
        list.Name,
        EnumNames.ToName(list.Type),
        list.Items.Count,
        list.Type switch
        {
            ListType.Issues => list.Items.OfType<Issue>().Count(i => !i.IsClosed),
            ListType.Tasks => list.Items.OfType<TaskItem>().Count(t => !t.IsMilestone && !t.Done),
            _ => null,
        });
}

/// <summary>A folder of a note list as returned by the folder tools.</summary>
public sealed record FolderInfo(
    string Project,
    string List,
    string Path,
    string Name,
    string? Parent,
    int NoteCount,
    int FolderCount,
    string Description,
    DateTimeOffset Created)
{
    public static FolderInfo From(NoteFolder folder) => new(
        folder.List.Project.Name,
        folder.List.Name,
        folder.RelativePath,
        folder.Name,
        folder.Parent?.RelativePath,
        folder.Items.Count(),
        folder.Folders.Count,
        folder.Description,
        folder.Created);
}

/// <summary>
/// An item as returned by the tools. Type-specific fields are present only for the matching kind
/// (issues: status, priority, labels; tasks and milestones: done, due, priority, parent /
/// isMilestone, and for milestones taskCount / doneTaskCount; notes: folder);
/// <see cref="Body"/> and <see cref="FilePath"/> only when requested.
/// </summary>
public sealed record ItemInfo
{
    public required string Project { get; init; }

    public required string List { get; init; }

    public int Id { get; init; }

    public required string Title { get; init; }

    /// <summary><c>issue</c>, <c>task</c>, <c>milestone</c> or <c>note</c>.</summary>
    public required string Kind { get; init; }

    public string? Status { get; init; }

    public string? Priority { get; init; }

    public IReadOnlyList<string>? Labels { get; init; }

    public bool? Done { get; init; }

    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public string? Due { get; init; }

    /// <summary>Tasks: the milestone. Absent when unscheduled.</summary>
    public int? Parent { get; init; }

    public bool? IsMilestone { get; init; }

    /// <summary>Milestones: number of tasks assigned to it.</summary>
    public int? TaskCount { get; init; }

    /// <summary>Milestones: number of those tasks that are done.</summary>
    public int? DoneTaskCount { get; init; }

    /// <summary>Notes: the path of the folder the note sits in (<c>Recipes/Sweet</c>). Absent at the top level of the list.</summary>
    public string? Folder { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public DateTimeOffset Created { get; init; }

    public DateTimeOffset Updated { get; init; }

    public string? Body { get; init; }

    public string? FilePath { get; init; }

    public static ItemInfo From(Item item, bool includeBody, bool includePath = false)
    {
        ItemList list = item.List ?? throw new InvalidOperationException("Item is not attached to a list.");
        var info = new ItemInfo
        {
            Project = list.Project.Name,
            List = list.Name,
            Id = item.Id,
            Title = item.Title,
            Kind = KindOf(item),
            Tags = item.Tags.ToArray(),
            Created = item.Created,
            Updated = item.Updated,
            Body = includeBody ? item.Body : null,
            FilePath = includePath ? item.FilePath : null,
        };

        return item switch
        {
            Issue issue => info with
            {
                Status = EnumNames.ToName(issue.Status),
                Priority = EnumNames.ToName(issue.Priority),
                Labels = issue.Labels.ToArray(),
            },
            TaskItem { IsMilestone: true } milestone => info with
            {
                Done = milestone.Done,
                Due = milestone.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Priority = EnumNames.ToName(milestone.Priority),
                IsMilestone = true,
                TaskCount = ItemTree.ChildrenOf(list, milestone).Count,
                DoneTaskCount = ItemTree.ChildrenOf(list, milestone).OfType<TaskItem>().Count(t => t.Done),
            },
            TaskItem task => info with
            {
                Done = task.Done,
                Due = task.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Priority = EnumNames.ToName(task.Priority),
                Parent = ItemTree.ParentOf(list, task)?.Id,
            },
            Note note => info with
            {
                Folder = note.Folder?.RelativePath,
            },
            _ => info,
        };
    }

    /// <summary><c>issue</c>, <c>task</c>, <c>milestone</c> or <c>note</c>.</summary>
    public static string KindOf(Item item) => item switch
    {
        Issue => "issue",
        TaskItem { IsMilestone: true } => "milestone",
        TaskItem => "task",
        _ => "note",
    };
}

/// <summary>Page of items returned by the list_* tools; <see cref="List"/> is null when the page spans every list of the project.</summary>
public sealed record ItemPage(string Project, string? List, string Kind, int Total, int Offset, int Limit, IReadOnlyList<ItemInfo> Items);

/// <summary>The history of an issue or task, newest first, cut to one page.</summary>
public sealed record HistoryPage(string Project, string List, int Id, string Title, int Total, int Offset, int Limit, IReadOnlyList<HistoryEntryInfo> Versions);

/// <summary>
/// One version: when, by whom (app, mcp, outside, unknown), what kind of change (created, edited,
/// moved, restored, recorded) and which fields changed. <see cref="Unrecorded"/> marks the current
/// state of an item whose file changed while Organizer did not see it.
/// </summary>
public sealed record HistoryEntryInfo(
    DateTimeOffset At,
    string Source,
    string Kind,
    IReadOnlyList<FieldChangeInfo> Changes,
    bool BodyChanged,
    bool? Unrecorded,
    string? Body)
{
    public static HistoryEntryInfo From(HistoryEntry entry, bool includeBody) => new(
        entry.At,
        EnumNames.ToName(entry.Source),
        EnumNames.ToName(entry.Kind),
        entry.Changes.Select(c => new FieldChangeInfo(c.Field, c.From, c.To)).ToArray(),
        entry.BodyChanged,
        entry.IsUnrecorded ? true : null,
        includeBody ? entry.ToItem().Body : null);
}

/// <summary>A field that changed, from and to the values the file uses (null: no value).</summary>
public sealed record FieldChangeInfo(string Field, string? From, string? To);

/// <summary>Result of a delete.</summary>
public sealed record OkResult(bool Ok, string Message);

/// <summary>One <c>search</c> hit: where the item is, a piece of its body and where the best match was (<c>id</c>, <c>title</c>, <c>label</c>, <c>body</c> or <c>none</c> for filter-only queries).</summary>
public sealed record SearchHitInfo(string Project, string List, int Id, string Title, string Kind, string Snippet, string Field, double Score)
{
    public static SearchHitInfo From(SearchHit hit) => new(
        hit.Project?.Name ?? "",
        hit.List?.Name ?? "",
        hit.Item.Id,
        hit.Item.Title,
        ItemInfo.KindOf(hit.Item),
        hit.Snippet,
        EnumNames.ToName(hit.Field),
        hit.Score);
}
