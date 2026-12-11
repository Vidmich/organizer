namespace Organizer.Mcp.Tools;

/// <summary>What a tool does to the data; the settings page offers one switch per action across all groups.</summary>
public enum McpToolAction
{
    /// <summary>Lists, gets, searches.</summary>
    Read,
    Create,

    /// <summary>Changes fields, renames, moves.</summary>
    Update,
    Delete,
}

/// <summary>One tool as shown in the settings tree.</summary>
public sealed record McpToolEntry(string Name, string Title, McpToolAction Action);

/// <summary>A group of tools (one kind of thing) in the settings tree.</summary>
public sealed record McpToolGroup(string Key, string Title, IReadOnlyList<McpToolEntry> Tools);

/// <summary>
/// The tools of <see cref="OrganizerTools"/> as a tree for the settings page: one group per kind of
/// thing, each tool with the action it performs. The names must match the <c>McpServerTool</c>
/// names (a test checks that); <see cref="AppSettings.McpDisabledTools"/> refers to them.
/// </summary>
public static class McpToolCatalog
{
    public static IReadOnlyList<McpToolGroup> Groups { get; } =
    [
        new("projects", "Projects",
        [
            new("list_projects", "List projects", McpToolAction.Read),
            new("get_project", "Get a project", McpToolAction.Read),
            new("create_project", "Create a project", McpToolAction.Create),
            new("rename_project", "Rename a project", McpToolAction.Update),
            new("delete_project", "Delete a project", McpToolAction.Delete),
        ]),
        new("issue_lists", "Issue lists",
        [
            new("list_issue_lists", "List issue lists", McpToolAction.Read),
            new("create_issue_list", "Create an issue list", McpToolAction.Create),
            new("rename_issue_list", "Rename an issue list", McpToolAction.Update),
            new("delete_issue_list", "Delete an issue list", McpToolAction.Delete),
        ]),
        new("issues", "Issues",
        [
            new("list_issues", "List issues", McpToolAction.Read),
            new("search_issues", "Search issues", McpToolAction.Read),
            new("get_issue", "Get an issue", McpToolAction.Read),
            new("get_issue_history", "Get the history of an issue", McpToolAction.Read),
            new("create_issue", "Create an issue", McpToolAction.Create),
            new("update_issue", "Update an issue (title, body, priority, labels, tags)", McpToolAction.Update),
            new("set_issue_status", "Change the status of an issue", McpToolAction.Update),
            new("delete_issue", "Delete an issue", McpToolAction.Delete),
        ]),
        new("task_lists", "Task lists",
        [
            new("list_task_lists", "List task lists", McpToolAction.Read),
            new("create_task_list", "Create a task list", McpToolAction.Create),
            new("rename_task_list", "Rename a task list", McpToolAction.Update),
            new("delete_task_list", "Delete a task list", McpToolAction.Delete),
        ]),
        new("milestones", "Milestones",
        [
            new("list_milestones", "List milestones", McpToolAction.Read),
            new("get_milestone", "Get a milestone", McpToolAction.Read),
            new("create_milestone", "Create a milestone", McpToolAction.Create),
            new("update_milestone", "Update a milestone", McpToolAction.Update),
            new("delete_milestone", "Delete a milestone", McpToolAction.Delete),
        ]),
        new("tasks", "Tasks",
        [
            new("list_tasks", "List tasks", McpToolAction.Read),
            new("get_task", "Get a task", McpToolAction.Read),
            new("get_task_history", "Get the history of a task or milestone", McpToolAction.Read),
            new("create_task", "Create a task", McpToolAction.Create),
            new("update_task", "Update a task (fields, milestone, done)", McpToolAction.Update),
            new("delete_task", "Delete a task", McpToolAction.Delete),
        ]),
        new("note_lists", "Note lists",
        [
            new("list_note_lists", "List note lists", McpToolAction.Read),
            new("create_note_list", "Create a note list", McpToolAction.Create),
            new("rename_note_list", "Rename a note list", McpToolAction.Update),
            new("delete_note_list", "Delete a note list", McpToolAction.Delete),
        ]),
        new("note_folders", "Note folders",
        [
            new("list_note_folders", "List the folders of a note list", McpToolAction.Read),
            new("create_note_folder", "Create a folder", McpToolAction.Create),
            new("update_note_folder", "Rename, move or describe a folder", McpToolAction.Update),
            new("delete_note_folder", "Delete a folder with its contents", McpToolAction.Delete),
        ]),
        new("notes", "Notes",
        [
            new("list_notes", "List notes", McpToolAction.Read),
            new("get_note", "Get a note", McpToolAction.Read),
            new("create_note", "Create a note", McpToolAction.Create),
            new("update_note", "Update a note (fields, folder)", McpToolAction.Update),
            new("delete_note", "Delete a note", McpToolAction.Delete),
        ]),
        new("everything", "Across kinds",
        [
            new("search", "Search everywhere", McpToolAction.Read),
            new("move_item", "Move an item to another list", McpToolAction.Update),
        ]),
    ];

    /// <summary>Every tool name in tree order.</summary>
    public static IReadOnlyList<string> AllNames { get; } = Groups.SelectMany(g => g.Tools).Select(t => t.Name).ToArray();

    public static bool Contains(string name) => AllNames.Contains(name, StringComparer.Ordinal);

    /// <summary>Position of <paramref name="name"/> in <see cref="AllNames"/>; tools not in the catalog come last.</summary>
    public static int IndexOf(string name)
    {
        for (int i = 0; i < AllNames.Count; i++)
        {
            if (AllNames[i].Equals(name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
