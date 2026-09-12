using System.ComponentModel;
using Organizer.Core.Model;
using Organizer.Core.Search;

namespace Organizer.Mcp.Tools;

/// <summary>A project as returned by the tools.</summary>
public sealed record ProjectInfo(string Name, bool IsDefault, string? Description, IReadOnlyList<ListInfo> Lists)
{
    public static ProjectInfo From(Project project) =>
        new(
            project.Name,
            project.IsDefault,
            string.IsNullOrWhiteSpace(project.Description) ? null : project.Description,
            project.Lists.ToArray().Select(ListInfo.From).ToArray());
}

/// <summary>A list as returned by the tools; <see cref="Type"/> is <c>issues</c>, <c>tasks</c> or <c>notes</c>.</summary>
public sealed record ListInfo(string Project, string Name, string Type, int ItemCount)
{
    public static ListInfo From(ItemList list) => new(list.Project.Name, list.Name, EnumNames.ToName(list.Type), list.Items.Count);
}

/// <summary>
/// An item as returned by the tools. Type-specific fields are present only for the matching list
/// type (issues: status, priority, labels; tasks: done, due, priority, parent, isMilestone; notes: parent);
/// <see cref="Body"/> and <see cref="FilePath"/> only when requested.
/// </summary>
public sealed record ItemInfo
{
    public required string Project { get; init; }

    public required string List { get; init; }

    public int Id { get; init; }

    public required string Title { get; init; }

    /// <summary><c>issues</c>, <c>tasks</c> or <c>notes</c>.</summary>
    public required string Type { get; init; }

    public string? Status { get; init; }

    public string? Priority { get; init; }

    public IReadOnlyList<string>? Labels { get; init; }

    public bool? Done { get; init; }

    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public string? Due { get; init; }

    /// <summary>Tasks: the milestone; notes: the parent note (folder).</summary>
    public int? Parent { get; init; }

    public bool? IsMilestone { get; init; }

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
            Type = EnumNames.ToName(item.ListType),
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
            TaskItem task => info with
            {
                Done = task.Done,
                Due = task.Due?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Priority = EnumNames.ToName(task.Priority),
                Parent = task.ParentId,
                IsMilestone = task.IsMilestone,
            },
            Note note => info with { Parent = note.ParentId },
            _ => info,
        };
    }
}

/// <summary>Page of items returned by <c>list_items</c>.</summary>
public sealed record ItemPage(string Project, string List, string Type, int Total, int Offset, int Limit, IReadOnlyList<ItemInfo> Items);

/// <summary>Fields of <c>update_item</c>; every field is optional and only the fields given are changed.</summary>
public sealed class ItemPatch
{
    [Description("New title.")]
    public string? Title { get; set; }

    [Description("New Markdown body (replaces the whole body).")]
    public string? Body { get; set; }

    [Description("Issues only: open, in-progress, resolved or closed.")]
    public string? Status { get; set; }

    [Description("Issues and tasks: low, medium, high or critical.")]
    public string? Priority { get; set; }

    [Description("Issues only: replaces all labels (pass [] to clear).")]
    public string[]? Labels { get; set; }

    [Description("Tasks only: true when the task is done.")]
    public bool? Done { get; set; }

    [Description("Tasks only: due date as yyyy-MM-dd, or \"\" to clear.")]
    public string? Due { get; set; }

    [Description("Tasks and notes: id of the milestone (tasks) or of the parent note (notes) in the same list this item is nested under; 0 to move it to the top level.")]
    public int? Parent { get; set; }

    [Description("Tasks only: true to mark the task as a milestone that groups other tasks.")]
    public bool? IsMilestone { get; set; }

    [Description("Replaces all tags (pass [] to clear).")]
    public string[]? Tags { get; set; }
}

/// <summary>Result of a delete.</summary>
public sealed record OkResult(bool Ok, string Message);

/// <summary>One <c>search</c> hit: where the item is, a piece of its body and where the best match was (<c>id</c>, <c>title</c>, <c>label</c>, <c>body</c> or <c>none</c> for filter-only queries).</summary>
public sealed record SearchHitInfo(string Project, string List, int Id, string Title, string Type, string Snippet, string Field, double Score)
{
    public static SearchHitInfo From(SearchHit hit) => new(
        hit.Project?.Name ?? "",
        hit.List?.Name ?? "",
        hit.Item.Id,
        hit.Item.Title,
        EnumNames.ToName(hit.Item.ListType),
        hit.Snippet,
        EnumNames.ToName(hit.Field),
        hit.Score);
}
