using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.Mcp.Tools;

/// <summary>The lists of a project, one set of tools per kind (issue lists, task lists, note lists).</summary>
public sealed partial class OrganizerTools
{
    // ---------------------------------------------------------------- issue lists

    [McpServerTool(UseStructuredContent = true, Name = "list_issue_lists", Title = "List issue lists", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the issue lists of a project with their item and open counts.")]
    public IReadOnlyList<ListInfo> ListIssueLists(
        [Description("Name of the project.")] string project) =>
        ListsOfKind(project, ListType.Issues);

    [McpServerTool(UseStructuredContent = true, Name = "create_issue_list", Title = "Create issue list", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty issue list in a project. The name becomes a folder name.")]
    public Task<ListInfo> CreateIssueList(
        [Description("Name of the project.")] string project,
        [Description("Name of the new list.")] string name,
        CancellationToken ct) =>
        CreateListAsync(project, name, ListType.Issues, ct);

    [McpServerTool(UseStructuredContent = true, Name = "rename_issue_list", Title = "Rename issue list", Destructive = false, OpenWorld = false)]
    [Description("Renames an issue list (and its folder).")]
    public Task<ListInfo> RenameIssueList(
        [Description("Name of the project.")] string project,
        [Description("Current name of the list.")] string list,
        [Description("New name.")] string newName,
        CancellationToken ct) =>
        RenameListAsync(project, list, newName, ListType.Issues, ct);

    [McpServerTool(UseStructuredContent = true, Name = "delete_issue_list", Title = "Delete issue list", Destructive = true, OpenWorld = false)]
    [Description("Deletes an issue list with all of its issues (the folder goes to the Recycle Bin)." + ConfirmNote + " Otherwise requires confirm: true.")]
    public Task<OkResult> DeleteIssueList(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the list to delete.")] string list,
        [Description("Must be true to confirm the deletion when the client cannot ask the user.")] bool confirm = false,
        CancellationToken ct = default) =>
        DeleteListAsync(context, project, list, ListType.Issues, confirm, ct);

    // ---------------------------------------------------------------- task lists

    [McpServerTool(UseStructuredContent = true, Name = "list_task_lists", Title = "List task lists", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the task lists of a project with their item and open counts (milestones live in task lists too).")]
    public IReadOnlyList<ListInfo> ListTaskLists(
        [Description("Name of the project.")] string project) =>
        ListsOfKind(project, ListType.Tasks);

    [McpServerTool(UseStructuredContent = true, Name = "create_task_list", Title = "Create task list", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty task list in a project. The name becomes a folder name.")]
    public Task<ListInfo> CreateTaskList(
        [Description("Name of the project.")] string project,
        [Description("Name of the new list.")] string name,
        CancellationToken ct) =>
        CreateListAsync(project, name, ListType.Tasks, ct);

    [McpServerTool(UseStructuredContent = true, Name = "rename_task_list", Title = "Rename task list", Destructive = false, OpenWorld = false)]
    [Description("Renames a task list (and its folder).")]
    public Task<ListInfo> RenameTaskList(
        [Description("Name of the project.")] string project,
        [Description("Current name of the list.")] string list,
        [Description("New name.")] string newName,
        CancellationToken ct) =>
        RenameListAsync(project, list, newName, ListType.Tasks, ct);

    [McpServerTool(UseStructuredContent = true, Name = "delete_task_list", Title = "Delete task list", Destructive = true, OpenWorld = false)]
    [Description("Deletes a task list with all of its tasks and milestones (the folder goes to the Recycle Bin)." + ConfirmNote + " Otherwise requires confirm: true.")]
    public Task<OkResult> DeleteTaskList(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the list to delete.")] string list,
        [Description("Must be true to confirm the deletion when the client cannot ask the user.")] bool confirm = false,
        CancellationToken ct = default) =>
        DeleteListAsync(context, project, list, ListType.Tasks, confirm, ct);

    // ---------------------------------------------------------------- note lists

    [McpServerTool(UseStructuredContent = true, Name = "list_note_lists", Title = "List note lists", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the note lists of a project with their item counts.")]
    public IReadOnlyList<ListInfo> ListNoteLists(
        [Description("Name of the project.")] string project) =>
        ListsOfKind(project, ListType.Notes);

    [McpServerTool(UseStructuredContent = true, Name = "create_note_list", Title = "Create note list", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty note list in a project. The name becomes a folder name.")]
    public Task<ListInfo> CreateNoteList(
        [Description("Name of the project.")] string project,
        [Description("Name of the new list.")] string name,
        CancellationToken ct) =>
        CreateListAsync(project, name, ListType.Notes, ct);

    [McpServerTool(UseStructuredContent = true, Name = "rename_note_list", Title = "Rename note list", Destructive = false, OpenWorld = false)]
    [Description("Renames a note list (and its folder).")]
    public Task<ListInfo> RenameNoteList(
        [Description("Name of the project.")] string project,
        [Description("Current name of the list.")] string list,
        [Description("New name.")] string newName,
        CancellationToken ct) =>
        RenameListAsync(project, list, newName, ListType.Notes, ct);

    [McpServerTool(UseStructuredContent = true, Name = "delete_note_list", Title = "Delete note list", Destructive = true, OpenWorld = false)]
    [Description("Deletes a note list with all of its notes (the folder goes to the Recycle Bin)." + ConfirmNote + " Otherwise requires confirm: true.")]
    public Task<OkResult> DeleteNoteList(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the list to delete.")] string list,
        [Description("Must be true to confirm the deletion when the client cannot ask the user.")] bool confirm = false,
        CancellationToken ct = default) =>
        DeleteListAsync(context, project, list, ListType.Notes, confirm, ct);

    // ---------------------------------------------------------------- shared

    private IReadOnlyList<ListInfo> ListsOfKind(string project, ListType type) =>
        ProjectOf(Repository(), project).Lists
            .Where(l => l.Type == type)
            .OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(ListInfo.From)
            .ToArray();

    private async Task<ListInfo> CreateListAsync(string project, string name, ListType type, CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project owner = ProjectOf(repository, project);
        ItemList list = await Run(() => repository.CreateListAsync(owner, Require(name, "name"), type, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created list {List}", list);
        return ListInfo.From(list);
    }

    private async Task<ListInfo> RenameListAsync(string project, string name, string newName, ListType type, CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        ItemList list = ListOf(repository, project, name, type);
        await Run(() => repository.RenameListAsync(list, Require(newName, "newName"), ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP renamed list {Project}/{Old} to {List}", project, name, list);
        return ListInfo.From(list);
    }

    private async Task<OkResult> DeleteListAsync(RequestContext<CallToolRequestParams> context, string project, string name, ListType type, bool confirm, CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        ItemList list = ListOf(repository, project, name, type);
        string? declined = ConfirmDeletion(
            context,
            $"Delete the {EnumNames.ToName(type)[..^1]} list '{list}' with its {Plural(list.Items.Count, "item")}? The folder goes to the Recycle Bin.",
            confirm,
            $"Pass confirm: true to delete list '{list}' with all of its items.");
        if (declined is not null)
        {
            return new OkResult(false, declined);
        }

        await Run(() => repository.DeleteListAsync(list, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted list {List}", list);
        return new OkResult(true, $"List '{list}' deleted.");
    }
}
