using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Storage;
using Organizer.Mcp.Apps;

namespace Organizer.Mcp.Tools;

/// <summary>
/// Milestones and tasks. Both live in task lists; a milestone groups the tasks whose
/// <c>milestone</c> points at it, an unscheduled task belongs to none.
/// </summary>
public sealed partial class OrganizerTools
{
    // ---------------------------------------------------------------- milestones

    [McpServerTool(UseStructuredContent = true, Name = "list_milestones", Title = "List milestones", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the milestones of a project — of one task list, or of every task list when list is omitted — with their task counts (taskCount, doneTaskCount), in display order. A milestone with tasks is done exactly when all of its tasks are done.")]
    public ItemPage ListMilestones(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list; omit for all task lists of the project.")] string? list = null,
        [Description("Keep done (true) or open (false) milestones.")] bool? done = null,
        [Description("Include the Markdown body of every milestone (default false).")] bool includeBody = false,
        [Description("Maximum number of milestones to return (default 100).")] int? limit = null,
        [Description("Number of matching milestones to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Tasks);
        IEnumerable<TaskItem> milestones = ItemsOf(lists).OfType<TaskItem>().Where(t => t.IsMilestone);
        if (done is { } d)
        {
            milestones = milestones.Where(m => m.Done == d);
        }

        return Page(milestones, project.Trim(), list?.Trim(), "milestone", includeBody, limit, offset);
    }

    [McpAppUi(ResourceUri = OrganizerApps.ItemCardUri)]
    [McpServerTool(UseStructuredContent = true, Name = "get_milestone", Title = "Get milestone", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one milestone with its fields, task counts, Markdown body and file path. Use list_tasks with milestone: id for its tasks.")]
    public ItemInfo GetMilestone(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the milestone within the list.")] int id) =>
        ItemInfo.From(TaskOf(Repository(), project, list, id, milestone: true), includeBody: true, includePath: true);

    [McpServerTool(UseStructuredContent = true, Name = "create_milestone", Title = "Create milestone", Destructive = false, OpenWorld = false)]
    [Description("Creates a milestone at the end of a task list and returns it with its new id. Tasks are assigned to it with create_task / update_task (milestone: id).")]
    public async Task<ItemInfo> CreateMilestone(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Title of the milestone.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("Due date as yyyy-MM-dd.")] string? due = null,
        [Description("low, medium (default), high or critical.")] string? priority = null,
        [Description("Tags.")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Tasks);
        var template = new TaskItem
        {
            Title = Require(title, "title"),
            Body = CleanBody(body ?? ""),
            IsMilestone = true,
            Due = due is null ? null : ParseDue(due),
            Priority = ParseEnumOrNull<Priority>(priority, "priority") ?? Priority.Medium,
            Tags = Clean(tags ?? []),
        };

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created milestone {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "update_milestone", Title = "Update milestone", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the given fields of a milestone and leaves the others untouched.")]
    public async Task<ItemInfo> UpdateMilestone(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the milestone within the list.")] int id,
        [Description("New title.")] string? title = null,
        [Description("New Markdown body (replaces the whole body).")] string? body = null,
        [Description("Due date as yyyy-MM-dd, or \"\" to clear.")] string? due = null,
        [Description("true when the milestone is reached / done. Only for a milestone without tasks: with tasks, done follows them (all done = milestone done) and cannot be set.")] bool? done = null,
        [Description("New priority: low, medium, high or critical.")] string? priority = null,
        [Description("Replaces all tags (pass [] to clear).")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        TaskItem milestone = TaskOf(repository, project, list, id, milestone: true);
        if (done is { } d && d != milestone.Done && MilestoneState.IsDerived(milestone.List!, milestone))
        {
            throw new McpException($"Milestone #{milestone.Id} has tasks; it is done when all of them are done. Mark its tasks instead (update_task done).");
        }

        ApplyTaskFields(milestone, title, body, due, done, priority, tags);
        await Run(() => repository.SaveItemAsync(milestone, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated milestone {Item} in {List}", milestone, milestone.List);
        return ItemInfo.From(milestone, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_milestone", Title = "Delete milestone", Destructive = true, OpenWorld = false)]
    [Description("Deletes a milestone (its file goes to the Recycle Bin); the tasks assigned to it become unscheduled." + ConfirmNote)]
    public Task<OkResult> DeleteMilestone(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the milestone within the list.")] int id,
        CancellationToken ct = default) =>
        DeleteItemAsync(context, TaskOf(Repository(), project, list, id, milestone: true), ct);

    // ---------------------------------------------------------------- tasks

    [McpAppUi(ResourceUri = OrganizerApps.TaskListUri)]
    [McpServerTool(UseStructuredContent = true, Name = "list_tasks", Title = "List tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the tasks of a project — of one task list, or of every task list when list is omitted — in display order, optionally filtered by milestone and fields, as a page. Milestones themselves are listed by list_milestones.")]
    public ItemPage ListTasks(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list; omit for all task lists of the project.")] string? list = null,
        [Description("Id of a milestone to keep only its tasks; 0 keeps only unscheduled tasks (no milestone); omit for all tasks.")] int? milestone = null,
        [Description("Keep done (true) or open (false) tasks.")] bool? done = null,
        [Description("Keep tasks with this priority: low, medium, high or critical.")] string? priority = null,
        [Description("Keep tasks carrying this tag.")] string? tag = null,
        [Description("Include the Markdown body of every task (default false).")] bool includeBody = false,
        [Description("Maximum number of tasks to return (default 100).")] int? limit = null,
        [Description("Number of matching tasks to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Tasks);
        IEnumerable<TaskItem> tasks = ItemsOf(lists).OfType<TaskItem>().Where(t => !t.IsMilestone);
        if (milestone is { } m)
        {
            // Resolve each list's links once, not once per task.
            Dictionary<ItemList, ItemHierarchy> hierarchies = lists.ToDictionary(l => l, ItemHierarchy.Of);
            Item? ParentOf(TaskItem t) => hierarchies.TryGetValue(t.List!, out ItemHierarchy? h) ? h.ParentOf(t) : ItemTree.ParentOf(t.List!, t);
            tasks = m > 0
                ? tasks.Where(t => ParentOf(t)?.Id == m)
                : tasks.Where(t => ParentOf(t) is null);
        }

        if (done is { } d)
        {
            tasks = tasks.Where(t => t.Done == d);
        }

        if (ParseEnumOrNull<Priority>(priority, "priority") is { } p)
        {
            tasks = tasks.Where(t => t.Priority == p);
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            tasks = tasks.Where(t => HasTag(t, tag));
        }

        return Page(tasks, project.Trim(), list?.Trim(), "task", includeBody, limit, offset);
    }

    [McpAppUi(ResourceUri = OrganizerApps.ItemCardUri)]
    [McpServerTool(UseStructuredContent = true, Name = "get_task", Title = "Get task", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one task with all of its fields (parent = its milestone), its Markdown body and the path of its file.")]
    public ItemInfo GetTask(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the task within the list.")] int id) =>
        ItemInfo.From(TaskOf(Repository(), project, list, id, milestone: false), includeBody: true, includePath: true);

    [McpServerTool(UseStructuredContent = true, Name = "create_task", Title = "Create task", Destructive = false, OpenWorld = false)]
    [Description("Creates a task at the end of a task list, optionally inside a milestone, and returns it with its new id.")]
    public async Task<ItemInfo> CreateTask(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Title of the task.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("Id of the milestone (in the same list) the task belongs to; omit or 0 for unscheduled.")] int? milestone = null,
        [Description("Due date as yyyy-MM-dd.")] string? due = null,
        [Description("low, medium (default), high or critical.")] string? priority = null,
        [Description("true when already done.")] bool? done = null,
        [Description("Tags.")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Tasks);
        var template = new TaskItem
        {
            Title = Require(title, "title"),
            Body = CleanBody(body ?? ""),
            Due = due is null ? null : ParseDue(due),
            Priority = ParseEnumOrNull<Priority>(priority, "priority") ?? Priority.Medium,
            Done = done ?? false,
            Tags = Clean(tags ?? []),
        };
        template.ParentId = milestone is { } m ? ResolveParent(owner, template, m, "task", "milestone") : null;

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created task {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "update_task", Title = "Update task", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the given fields of a task and leaves the others untouched; milestone: 0 makes it unscheduled.")]
    public async Task<ItemInfo> UpdateTask(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the task within the list.")] int id,
        [Description("New title.")] string? title = null,
        [Description("New Markdown body (replaces the whole body).")] string? body = null,
        [Description("Id of the milestone (in the same list) to move the task into; 0 makes it unscheduled.")] int? milestone = null,
        [Description("Due date as yyyy-MM-dd, or \"\" to clear.")] string? due = null,
        [Description("true when the task is done.")] bool? done = null,
        [Description("New priority: low, medium, high or critical.")] string? priority = null,
        [Description("Replaces all tags (pass [] to clear).")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        TaskItem task = TaskOf(repository, project, list, id, milestone: false);
        ApplyTaskFields(task, title, body, due, done, priority, tags);
        if (milestone is { } m)
        {
            task.ParentId = ResolveParent(task.List!, task, m, "task", "milestone");
        }

        await Run(() => repository.SaveItemAsync(task, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated task {Item} in {List}", task, task.List);
        return ItemInfo.From(task, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_task", Title = "Delete task", Destructive = true, OpenWorld = false)]
    [Description("Deletes a task (its file goes to the Recycle Bin)." + ConfirmNote)]
    public Task<OkResult> DeleteTask(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the task within the list.")] int id,
        CancellationToken ct = default) =>
        DeleteItemAsync(context, TaskOf(Repository(), project, list, id, milestone: false), ct);

    // ---------------------------------------------------------------- shared

    private static void ApplyTaskFields(TaskItem task, string? title, string? body, string? due, bool? done, string? priority, string[]? tags)
    {
        if (title is not null)
        {
            task.Title = Require(title, "title");
        }

        if (body is not null)
        {
            task.Body = CleanBody(body);
        }

        if (due is not null)
        {
            task.Due = ParseDue(due);
        }

        if (done is { } d)
        {
            task.Done = d;
        }

        if (priority is not null)
        {
            task.Priority = ParseEnum<Priority>(priority, "priority");
        }

        if (tags is not null)
        {
            task.Tags = Clean(tags);
        }
    }
}
