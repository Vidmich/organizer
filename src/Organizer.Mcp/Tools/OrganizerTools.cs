using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

namespace Organizer.Mcp.Tools;

/// <summary>
/// The MCP tools. Every call goes through the open <see cref="IOrganizerRepository"/>, so the UI
/// sees the change through the repository's events. Expected failures (unknown names, invalid
/// values, rules such as the default project being fixed, disk errors) are reported as
/// <see cref="McpException"/> so the client gets the message; anything else is logged by the SDK
/// and reported generically.
/// </summary>
[McpServerToolType]
public sealed class OrganizerTools
{
    private const int DefaultLimit = 100;
    private const int DefaultSearchLimit = 25;

    private readonly IRepositoryAccessor _repositories;
    private readonly ILogger<OrganizerTools> _logger;

    public OrganizerTools(IRepositoryAccessor repositories, ILogger<OrganizerTools> logger)
    {
        _repositories = repositories ?? throw new ArgumentNullException(nameof(repositories));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---------------------------------------------------------------- projects

    [McpServerTool(Name = "list_projects", Title = "List projects", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists every project with its lists (name, type and item count). The default project 'No project' comes first.")]
    public IReadOnlyList<ProjectInfo> ListProjects() =>
        Repository().Projects.Select(ProjectInfo.From).ToArray();

    [McpServerTool(Name = "create_project", Title = "Create project", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty project. The name becomes a folder name, so it must not contain characters such as / \\ : * ? \" < > |.")]
    public async Task<ProjectInfo> CreateProject(
        [Description("Name of the new project.")] string name,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project project = await Run(() => repository.CreateProjectAsync(Require(name, "name"), ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created project {Project}", project.Name);
        return ProjectInfo.From(project);
    }

    [McpServerTool(Name = "rename_project", Title = "Rename project", Destructive = false, OpenWorld = false)]
    [Description("Renames a project (and its folder). The default project 'No project' cannot be renamed.")]
    public async Task<ProjectInfo> RenameProject(
        [Description("Current name of the project.")] string name,
        [Description("New name.")] string newName,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project project = ProjectOf(repository, name);
        await Run(() => repository.RenameProjectAsync(project, Require(newName, "newName"), ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP renamed project {Old} to {Project}", name, project.Name);
        return ProjectInfo.From(project);
    }

    [McpServerTool(Name = "delete_project", Title = "Delete project", Destructive = true, OpenWorld = false)]
    [Description("Deletes a project with all of its lists and items (the folder goes to the Recycle Bin). Requires confirm: true. The default project 'No project' cannot be deleted.")]
    public async Task<OkResult> DeleteProject(
        [Description("Name of the project to delete.")] string name,
        [Description("Must be true to confirm the deletion.")] bool confirm = false,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        Project project = ProjectOf(repository, name);
        if (!confirm)
        {
            throw new McpException($"Pass confirm: true to delete project '{project.Name}' with all of its lists and items.");
        }

        await Run(() => repository.DeleteProjectAsync(project, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted project {Project}", project.Name);
        return new OkResult(true, $"Project '{project.Name}' deleted.");
    }

    // ---------------------------------------------------------------- lists

    [McpServerTool(Name = "create_list", Title = "Create list", Destructive = false, OpenWorld = false)]
    [Description("Creates an empty list of the given type inside a project.")]
    public async Task<ListInfo> CreateList(
        [Description("Name of the project.")] string project,
        [Description("Name of the new list.")] string name,
        [Description("List type: issues, tasks or notes.")] string type,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project owner = ProjectOf(repository, project);
        ListType listType = ParseEnum<ListType>(type, "type");
        ItemList list = await Run(() => repository.CreateListAsync(owner, Require(name, "name"), listType, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created list {List}", list);
        return ListInfo.From(list);
    }

    [McpServerTool(Name = "rename_list", Title = "Rename list", Destructive = false, OpenWorld = false)]
    [Description("Renames a list (and its folder).")]
    public async Task<ListInfo> RenameList(
        [Description("Name of the project.")] string project,
        [Description("Current name of the list.")] string name,
        [Description("New name.")] string newName,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        ItemList list = ListOf(repository, project, name);
        await Run(() => repository.RenameListAsync(list, Require(newName, "newName"), ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP renamed list {Project}/{Old} to {List}", project, name, list);
        return ListInfo.From(list);
    }

    [McpServerTool(Name = "delete_list", Title = "Delete list", Destructive = true, OpenWorld = false)]
    [Description("Deletes a list with all of its items (the folder goes to the Recycle Bin). Requires confirm: true.")]
    public async Task<OkResult> DeleteList(
        [Description("Name of the project.")] string project,
        [Description("Name of the list to delete.")] string name,
        [Description("Must be true to confirm the deletion.")] bool confirm = false,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList list = ListOf(repository, project, name);
        if (!confirm)
        {
            throw new McpException($"Pass confirm: true to delete list '{list}' with all of its items.");
        }

        await Run(() => repository.DeleteListAsync(list, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted list {List}", list);
        return new OkResult(true, $"List '{list}' deleted.");
    }

    // ---------------------------------------------------------------- items

    [McpServerTool(Name = "list_items", Title = "List items", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the items of one list in display order, optionally filtered, as a page (total, offset, limit, items). Bodies are left out unless includeBody is true; use get_item for one item with its body.")]
    public ItemPage ListItems(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Issues only: keep items with this status (open, in-progress, resolved, closed).")] string? status = null,
        [Description("Tasks only: keep done (true) or open (false) tasks.")] bool? done = null,
        [Description("Issues and tasks: keep items with this priority (low, medium, high, critical).")] string? priority = null,
        [Description("Issues only: keep items carrying this label.")] string? label = null,
        [Description("Include the Markdown body of every item (default false).")] bool includeBody = false,
        [Description("Maximum number of items to return (default 100).")] int? limit = null,
        [Description("Number of matching items to skip (default 0).")] int? offset = null)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list);

        IssueStatus? statusFilter = null;
        if (status is not null)
        {
            RequireType(owner, ListType.Issues, "status");
            statusFilter = ParseEnum<IssueStatus>(status, "status");
        }

        Priority? priorityFilter = null;
        if (priority is not null)
        {
            RequireNotType(owner, ListType.Notes, "priority");
            priorityFilter = ParseEnum<Priority>(priority, "priority");
        }

        if (done is not null)
        {
            RequireType(owner, ListType.Tasks, "done");
        }

        if (label is not null)
        {
            RequireType(owner, ListType.Issues, "label");
        }

        IEnumerable<Item> items = owner.Items.ToArray();
        if (statusFilter is { } s)
        {
            items = items.Where(i => i is Issue issue && issue.Status == s);
        }

        if (done is { } d)
        {
            items = items.Where(i => i is TaskItem task && task.Done == d);
        }

        if (priorityFilter is { } p)
        {
            items = items.Where(i => i switch { Issue issue => issue.Priority == p, TaskItem task => task.Priority == p, _ => false });
        }

        if (!string.IsNullOrWhiteSpace(label))
        {
            string wanted = label.Trim();
            items = items.Where(i => i is Issue issue && issue.Labels.Any(l => l.Equals(wanted, StringComparison.OrdinalIgnoreCase)));
        }

        Item[] matching = items.ToArray();
        int skip = Math.Max(0, offset ?? 0);
        int take = limit is > 0 ? limit.Value : DefaultLimit;
        ItemInfo[] page = matching.Skip(skip).Take(take).Select(i => ItemInfo.From(i, includeBody)).ToArray();
        return new ItemPage(owner.Project.Name, owner.Name, EnumNames.ToName(owner.Type), matching.Length, skip, take, page);
    }

    [McpServerTool(Name = "get_item", Title = "Get item", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one item with all of its fields, its Markdown body and the path of its file.")]
    public ItemInfo GetItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Id of the item within the list.")] int id)
    {
        IOrganizerRepository repository = Repository();
        Item item = ItemOf(repository, project, list, id);
        return ItemInfo.From(item, includeBody: true, includePath: true);
    }

    [McpServerTool(Name = "create_item", Title = "Create item", Destructive = false, OpenWorld = false)]
    [Description("Creates an item at the end of a list and returns it with its new id. Type-specific fields must match the list type: status and labels for issues, done/due/isMilestone for tasks, priority for issues and tasks, parent for tasks (milestone) and notes (parent note).")]
    public async Task<ItemInfo> CreateItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Title of the item.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("Issues only: open (default), in-progress, resolved or closed.")] string? status = null,
        [Description("Issues and tasks: low, medium (default), high or critical.")] string? priority = null,
        [Description("Issues only: labels.")] string[]? labels = null,
        [Description("Tasks only: true when already done.")] bool? done = null,
        [Description("Tasks only: due date as yyyy-MM-dd.")] string? due = null,
        [Description("Tasks and notes: id of the milestone (tasks) or of the parent note (notes) in the same list this item is nested under.")] int? parent = null,
        [Description("Tasks only: true to create a milestone that groups other tasks.")] bool? isMilestone = null,
        [Description("Tags.")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list);
        Item template = Item.CreateFor(owner.Type);
        template.Title = Require(title, "title");
        Apply(template, owner, new ItemPatch
        {
            Body = body,
            Status = status,
            Priority = priority,
            Labels = labels,
            Done = done,
            Due = due,
            Parent = parent,
            IsMilestone = isMilestone,
            Tags = tags,
        });

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created item {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(Name = "update_item", Title = "Update item", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the fields of an item that are given in patch and leaves the others untouched. Type-specific fields must match the list type (see create_item).")]
    public async Task<ItemInfo> UpdateItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Id of the item within the list.")] int id,
        [Description("Fields to change; omitted fields keep their value.")] ItemPatch patch,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list);
        Item item = ItemOf(repository, owner, id);
        if (patch is null)
        {
            throw new McpException("Parameter 'patch' is required.");
        }

        if (patch.Title is not null)
        {
            item.Title = Require(patch.Title, "title");
        }

        Apply(item, owner, patch);
        await Run(() => repository.SaveItemAsync(item, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated item {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(Name = "delete_item", Title = "Delete item", Destructive = true, OpenWorld = false)]
    [Description("Deletes an item (its file goes to the Recycle Bin).")]
    public async Task<OkResult> DeleteItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Id of the item within the list.")] int id,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Item item = ItemOf(repository, project, list, id);
        string description = $"{item} in {item.List}";
        await Run(() => repository.DeleteItemAsync(item, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted item {Item}", description);
        return new OkResult(true, $"Item {description} deleted.");
    }

    [McpServerTool(Name = "move_item", Title = "Move item", Destructive = false, OpenWorld = false)]
    [Description("Moves an item to another list, possibly in another project. The item gets a new id in the target list and is converted when the list types differ (fields that do not exist there are dropped).")]
    public async Task<ItemInfo> MoveItem(
        [Description("Name of the project.")] string project,
        [Description("Name of the list.")] string list,
        [Description("Id of the item within the list.")] int id,
        [Description("Name of the target project.")] string targetProject,
        [Description("Name of the target list.")] string targetList,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Item item = ItemOf(repository, project, list, id);
        ItemList target = ListOf(repository, targetProject, targetList);
        if (ReferenceEquals(target, item.List))
        {
            throw new McpException($"Item #{id} is already in list '{target}'.");
        }

        Item moved = await Run(() => repository.MoveItemAsync(item, target, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP moved item #{Old} from {Source} to {Item} in {Target}", id, $"{project}/{list}", moved, target);
        return ItemInfo.From(moved, includeBody: false, includePath: true);
    }

    // ---------------------------------------------------------------- search

    [McpServerTool(Name = "search", Title = "Search", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds items whose title, labels, tags or body contain every word of the query (case-insensitive; \"quoted words\" form one term; '#12' matches an id). " +
                 "The query may carry filters: project:name, type:issues|tasks|notes, status:open|in-progress|resolved|closed, priority:low|medium|high|critical, label:name, is:open|done. " +
                 "Hits are ranked title > labels > body, then newest first, and carry a snippet of the body around the first match.")]
    public IReadOnlyList<SearchHitInfo> Search(
        [Description("Words to look for, optionally with filters such as 'status:open type:issues crash'.")] string query,
        [Description("Restrict to this project (same as a project: filter in the query).")] string? project = null,
        [Description("Restrict to lists of this type: issues, tasks or notes (same as a type: filter in the query).")] string? type = null,
        [Description("Maximum number of hits (default 25).")] int? limit = null)
    {
        IOrganizerRepository repository = Repository();
        SearchQuery parsed = SearchQuery.Parse(Require(query, "query"));
        Project? scope = project is null ? null : ProjectOf(repository, project);
        ListType? listType = type is null ? null : ParseEnum<ListType>(type, "type");
        if (parsed.Project is { } named && scope is null)
        {
            scope = ProjectOf(repository, named);
        }

        SearchQuery effective = parsed with
        {
            Project = scope?.Name ?? parsed.Project,
            Type = listType ?? parsed.Type,
            Limit = limit is > 0 ? limit.Value : DefaultSearchLimit,
        };
        if (effective.IsEmpty)
        {
            throw new McpException("Parameter 'query' is required.");
        }

        ISearchService search = _repositories.Search ?? throw new McpException("No data folder is open.");
        return search.Search(effective).Select(SearchHitInfo.From).ToArray();
    }

    // ---------------------------------------------------------------- lookup

    internal IOrganizerRepository Repository() =>
        _repositories.Current is { IsLoaded: true } repository
            ? repository
            : throw new McpException("No data folder is open.");

    internal static Project ProjectOf(IOrganizerRepository repository, string name) =>
        repository.FindProject(Require(name, "project")) ?? throw new McpException($"Project '{name.Trim()}' not found.");

    internal static ItemList ListOf(IOrganizerRepository repository, string project, string name)
    {
        Project owner = ProjectOf(repository, project);
        return repository.FindList(owner, Require(name, "list")) ?? throw new McpException($"List '{name.Trim()}' not found in project '{owner.Name}'.");
    }

    internal static Item ItemOf(IOrganizerRepository repository, string project, string list, int id) =>
        ItemOf(repository, ListOf(repository, project, list), id);

    internal static Item ItemOf(IOrganizerRepository repository, ItemList list, int id) =>
        repository.FindItem(list, id) ?? throw new McpException($"Item #{id} not found in list '{list}'.");

    // ---------------------------------------------------------------- validation

    private static string Require(string? value, string parameter) =>
        string.IsNullOrWhiteSpace(value) ? throw new McpException($"Parameter '{parameter}' is required.") : value.Trim();

    private static TEnum ParseEnum<TEnum>(string? text, string parameter) where TEnum : struct, Enum =>
        EnumNames.TryParse(text, out TEnum value)
            ? value
            : throw new McpException($"'{text}' is not a valid {parameter}; use one of {string.Join(", ", Enum.GetValues<TEnum>().Select(EnumNames.ToName))}.");

    /// <summary>Ensures a type-specific field is used on a list of that type.</summary>
    private static void RequireType(ItemList list, ListType type, string field)
    {
        if (list.Type != type)
        {
            throw new McpException($"Field '{field}' applies to {EnumNames.ToName(type)} only; list '{list}' has type {EnumNames.ToName(list.Type)}.");
        }
    }

    private static void RequireNotType(ItemList list, ListType type, string field)
    {
        if (list.Type == type)
        {
            throw new McpException($"Field '{field}' does not apply to {EnumNames.ToName(type)}; list '{list}' has type {EnumNames.ToName(list.Type)}.");
        }
    }

    /// <summary>Copies the fields present in <paramref name="patch"/> onto <paramref name="item"/>, validating them against the list type.</summary>
    private static void Apply(Item item, ItemList list, ItemPatch patch)
    {
        if (patch.Body is not null)
        {
            item.Body = patch.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        if (patch.Tags is not null)
        {
            item.Tags = Clean(patch.Tags);
        }

        switch (item)
        {
            case Issue issue:
                Reject(patch.Done, list, "done");
                Reject(patch.Due, list, "due");
                Reject(patch.Parent, list, "parent");
                Reject(patch.IsMilestone, list, "isMilestone");
                if (patch.Status is not null)
                {
                    issue.Status = ParseEnum<IssueStatus>(patch.Status, "status");
                }

                if (patch.Priority is not null)
                {
                    issue.Priority = ParseEnum<Priority>(patch.Priority, "priority");
                }

                if (patch.Labels is not null)
                {
                    issue.Labels = Clean(patch.Labels);
                }

                break;

            case TaskItem task:
                Reject(patch.Status, list, "status");
                Reject(patch.Labels, list, "labels");
                if (patch.Priority is not null)
                {
                    task.Priority = ParseEnum<Priority>(patch.Priority, "priority");
                }

                if (patch.Done is { } done)
                {
                    task.Done = done;
                }

                if (patch.Due is not null)
                {
                    task.Due = ParseDue(patch.Due);
                }

                if (patch.IsMilestone is { } milestone)
                {
                    task.IsMilestone = milestone;
                }

                if (patch.Parent is { } parent)
                {
                    task.ParentId = parent > 0 ? ResolveParent(list, task, parent) : null;
                }

                break;

            case Note note:
                Reject(patch.Status, list, "status");
                Reject(patch.Priority, list, "priority");
                Reject(patch.Labels, list, "labels");
                Reject(patch.Done, list, "done");
                Reject(patch.Due, list, "due");
                Reject(patch.IsMilestone, list, "isMilestone");
                if (patch.Parent is { } folder)
                {
                    note.ParentId = folder > 0 ? ResolveParent(list, note, folder) : null;
                }

                break;

            default:
                Reject(patch.Status, list, "status");
                Reject(patch.Priority, list, "priority");
                Reject(patch.Labels, list, "labels");
                Reject(patch.Done, list, "done");
                Reject(patch.Due, list, "due");
                Reject(patch.Parent, list, "parent");
                Reject(patch.IsMilestone, list, "isMilestone");
                break;
        }
    }

    private static void Reject(object? value, ItemList list, string field)
    {
        if (value is not null)
        {
            string applies = field switch
            {
                "status" or "labels" => "issues",
                "priority" => "issues and tasks",
                "parent" => "tasks and notes",
                _ => "tasks",
            };
            throw new McpException($"Field '{field}' applies to {applies} only; list '{list}' has type {EnumNames.ToName(list.Type)}.");
        }
    }

    /// <summary>
    /// Checks a parent id: the item must exist in the list and be able to hold items (a milestone,
    /// a note); a note cannot be moved under itself or one of its own descendants.
    /// </summary>
    private static int ResolveParent(ItemList list, Item item, int parent)
    {
        string noun = item is Note ? "note" : "task";
        if (parent == item.Id)
        {
            throw new McpException($"A {noun} cannot be its own parent.");
        }

        if (!item.CanBeNested)
        {
            throw new McpException("A milestone cannot be nested under another task.");
        }

        Item target = list.Items.FirstOrDefault(i => i.Id == parent)
            ?? throw new McpException($"Parent #{parent} not found in list '{list}'.");
        if (!target.CanHoldItems)
        {
            throw new McpException($"Parent #{parent} is not a milestone.");
        }

        if (item.Id != 0 && ItemTree.IsOrIsUnder(list, target, item))
        {
            throw new McpException($"A {noun} cannot be moved under one of its own sub-{noun}s.");
        }

        return parent;
    }

    private static DateOnly? ParseDue(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly due)
            ? due
            : throw new McpException($"'{text}' is not a valid due date; use yyyy-MM-dd.");
    }

    private static List<string> Clean(IEnumerable<string> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Runs a repository operation, translating the store's expected failures into <see cref="McpException"/>.</summary>
    private async Task<T> Run<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new McpException(ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "MCP change could not be written");
            throw new McpException($"The change could not be written to the data folder: {ex.Message}", ex);
        }
    }

    private async Task Run(Func<Task> operation)
    {
        await Run(async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
    }
}
