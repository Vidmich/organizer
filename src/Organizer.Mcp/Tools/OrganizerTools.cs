using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

namespace Organizer.Mcp.Tools;

/// <summary>
/// The MCP tools: projects, the three kinds of lists, and issues / milestones / tasks / notes,
/// each with list + CRUD tools (see the partial files), plus <c>search</c> and <c>move_item</c>
/// across kinds. Every call goes through the open <see cref="IOrganizerRepository"/>, so the UI
/// sees the change through the repository's events. Expected failures (unknown names, invalid
/// values, rules such as the default project being fixed, disk errors) are reported as
/// <see cref="McpException"/> so the client gets the message; anything else is logged by the SDK
/// and reported generically.
/// </summary>
[McpServerToolType]
public sealed partial class OrganizerTools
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

    [McpServerTool(UseStructuredContent = true, Name = "list_projects", Title = "List projects", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists every project with its lists (name, type, item count, open count). The default project 'No project' comes first.")]
    public IReadOnlyList<ProjectInfo> ListProjects() =>
        Repository().Projects.Select(ProjectInfo.From).ToArray();

    [McpServerTool(UseStructuredContent = true, Name = "get_project", Title = "Get project", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one project: description, creation date, folder and its lists with counts.")]
    public ProjectInfo GetProject(
        [Description("Name of the project.")] string project) =>
        ProjectInfo.From(ProjectOf(Repository(), project));

    [McpServerTool(UseStructuredContent = true, Name = "create_project", Title = "Create project", Destructive = false, OpenWorld = false)]
    [Description("Creates a project with one issue list, one task list and one note list, named Issues, Tasks and Notes. The name becomes a folder name, so it must not contain characters such as / \\ : * ? \" < > |.")]
    public async Task<ProjectInfo> CreateProject(
        [Description("Name of the new project.")] string name,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project project = await Run(() => repository.CreateProjectAsync(Require(name, "name"), standardLists: true, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created project {Project}", project.Name);
        return ProjectInfo.From(project);
    }

    [McpServerTool(UseStructuredContent = true, Name = "rename_project", Title = "Rename project", Destructive = false, OpenWorld = false)]
    [Description("Renames a project (and its folder). The default project 'No project' cannot be renamed.")]
    public async Task<ProjectInfo> RenameProject(
        [Description("Current name of the project.")] string project,
        [Description("New name.")] string newName,
        CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        Project target = ProjectOf(repository, project);
        await Run(() => repository.RenameProjectAsync(target, Require(newName, "newName"), ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP renamed project {Old} to {Project}", project, target.Name);
        return ProjectInfo.From(target);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_project", Title = "Delete project", Destructive = true, OpenWorld = false)]
    [Description("Deletes a project with all of its lists and items (the folder goes to the Recycle Bin). The default project 'No project' cannot be deleted." +
                 ConfirmNote + " Otherwise requires confirm: true.")]
    public async Task<OkResult> DeleteProject(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project to delete.")] string project,
        [Description("Must be true to confirm the deletion when the client cannot ask the user.")] bool confirm = false,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        Project target = ProjectOf(repository, project);
        if (target.IsDefault)
        {
            throw new McpException($"The default project '{target.Name}' cannot be deleted.");
        }

        int items = target.Lists.ToArray().Sum(l => l.Items.Count);
        string? declined = ConfirmDeletion(
            context,
            $"Delete project '{target.Name}' with its {Plural(target.Lists.Count, "list")} and {Plural(items, "item")}? The folder goes to the Recycle Bin.",
            confirm,
            $"Pass confirm: true to delete project '{target.Name}' with all of its lists and items.");
        if (declined is not null)
        {
            return new OkResult(false, declined);
        }

        await Run(() => repository.DeleteProjectAsync(target, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted project {Project}", target.Name);
        return new OkResult(true, $"Project '{target.Name}' deleted.");
    }

    // ---------------------------------------------------------------- across kinds

    [McpServerTool(UseStructuredContent = true, Name = "move_item", Title = "Move item", Destructive = false, OpenWorld = false)]
    [Description("Moves an issue, task, milestone or note to another list, possibly in another project. The item gets a new id in the target list and is converted when the list types differ (fields that do not exist there are dropped; milestone and parent links are not carried over).")]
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

    [McpServerTool(UseStructuredContent = true, Name = "search", Title = "Search everywhere", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds items of every kind whose title, labels, tags or body contain every word of the query (case-insensitive; \"quoted words\" form one term; '#12' matches an id). " +
                 "The query may carry filters: project:name, type:issues|tasks|notes, status:open|in-progress|resolved|closed|archived, priority:low|medium|high|critical, label:name, is:open|done. " +
                 "Hits are ranked title > labels > body, then newest first, and carry a snippet of the body around the first match. For issues with field filters see search_issues.")]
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

    /// <summary>A list that must hold items of <paramref name="type"/> ("list 'X' holds notes, not issues").</summary>
    internal static ItemList ListOf(IOrganizerRepository repository, string project, string name, ListType type)
    {
        ItemList list = ListOf(repository, project, name);
        return list.Type == type
            ? list
            : throw new McpException($"List '{list}' holds {EnumNames.ToName(list.Type)}, not {EnumNames.ToName(type)}; use the {EnumNames.ToName(list.Type)} tools for it.");
    }

    /// <summary>The named list of <paramref name="type"/>, or every list of that type in the project when <paramref name="name"/> is null.</summary>
    internal static IReadOnlyList<ItemList> ListsOf(IOrganizerRepository repository, string project, string? name, ListType type)
    {
        if (name is not null)
        {
            return [ListOf(repository, project, name, type)];
        }

        Project owner = ProjectOf(repository, project);
        return owner.Lists.Where(l => l.Type == type).ToArray();
    }

    internal static Item ItemOf(IOrganizerRepository repository, string project, string list, int id) =>
        ItemOf(repository, ListOf(repository, project, list), id);

    internal static Item ItemOf(IOrganizerRepository repository, ItemList list, int id) =>
        repository.FindItem(list, id) ?? throw new McpException($"Item #{id} not found in list '{list}'.");

    /// <summary>An issue of an issues list.</summary>
    private static Issue IssueOf(IOrganizerRepository repository, string project, string list, int id) =>
        (Issue)ItemOf(repository, ListOf(repository, project, list, ListType.Issues), id);

    /// <summary>A note of a notes list.</summary>
    private static Note NoteOf(IOrganizerRepository repository, string project, string list, int id) =>
        (Note)ItemOf(repository, ListOf(repository, project, list, ListType.Notes), id);

    /// <summary>A task (<paramref name="milestone"/> false) or a milestone (true) of a tasks list; the other kind is refused with a pointer to the right tools.</summary>
    private static TaskItem TaskOf(IOrganizerRepository repository, string project, string list, int id, bool milestone)
    {
        var task = (TaskItem)ItemOf(repository, ListOf(repository, project, list, ListType.Tasks), id);
        if (task.IsMilestone != milestone)
        {
            throw new McpException(milestone
                ? $"#{id} in '{task.List}' is a task, not a milestone; use the *_task tools for it."
                : $"#{id} in '{task.List}' is a milestone, not a task; use the *_milestone tools for it.");
        }

        return task;
    }

    // ---------------------------------------------------------------- paging & filters

    /// <summary>Cuts <paramref name="matching"/> (already in display order) to one page.</summary>
    private static ItemPage Page(IEnumerable<Item> matching, string project, string? list, string kind, bool includeBody, int? limit, int? offset)
    {
        Item[] all = matching.ToArray();
        int skip = Math.Max(0, offset ?? 0);
        int take = limit is > 0 ? limit.Value : DefaultLimit;
        ItemInfo[] page = all.Skip(skip).Take(take).Select(i => ItemInfo.From(i, includeBody)).ToArray();
        return new ItemPage(project, list, kind, all.Length, skip, take, page);
    }

    /// <summary>The items of <paramref name="lists"/> in display order (lists by order, items by order then id).</summary>
    private static IEnumerable<Item> ItemsOf(IEnumerable<ItemList> lists) =>
        lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(l => l.Items.OrderBy(i => i.Order).ThenBy(i => i.Id).ToArray());

    private static bool HasTag(Item item, string tag) =>
        item.Tags.Any(t => t.Equals(tag.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>True when every whitespace-separated word of <paramref name="words"/> occurs in <paramref name="text"/> (case-insensitive).</summary>
    private static bool ContainsWords(string text, string words) =>
        words.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- validation

    private static string Require(string? value, string parameter) =>
        string.IsNullOrWhiteSpace(value) ? throw new McpException($"Parameter '{parameter}' is required.") : value.Trim();

    private static TEnum ParseEnum<TEnum>(string? text, string parameter) where TEnum : struct, Enum =>
        EnumNames.TryParse(text, out TEnum value)
            ? value
            : throw new McpException($"'{text}' is not a valid {parameter}; use one of {string.Join(", ", Enum.GetValues<TEnum>().Select(EnumNames.ToName))}.");

    private static TEnum? ParseEnumOrNull<TEnum>(string? text, string parameter) where TEnum : struct, Enum =>
        text is null ? null : ParseEnum<TEnum>(text, parameter);

    /// <summary>Normalizes a body for storage (LF line endings).</summary>
    private static string CleanBody(string body) => body.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Parses a due date; "" clears it (null).</summary>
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

    /// <summary>
    /// Checks a parent link (the milestone of a task, the parent note of a note): the target must
    /// exist in the list and be able to hold items; an item cannot go under itself or one of its
    /// own descendants. Returns null for 0 (top level / unscheduled).
    /// </summary>
    private static int? ResolveParent(ItemList list, Item item, int parent, string noun, string parentNoun)
    {
        if (parent <= 0)
        {
            return null;
        }

        if (parent == item.Id)
        {
            throw new McpException($"A {noun} cannot be its own {parentNoun}.");
        }

        Item target = list.Items.FirstOrDefault(i => i.Id == parent)
            ?? throw new McpException($"{char.ToUpperInvariant(parentNoun[0])}{parentNoun[1..]} #{parent} not found in list '{list}'.");
        if (!target.CanHoldItems)
        {
            throw new McpException($"#{parent} in '{list}' is not a {parentNoun}.");
        }

        if (item.Id != 0 && ItemTree.IsOrIsUnder(list, target, item))
        {
            throw new McpException($"A {noun} cannot be moved under one of its own sub-{noun}s.");
        }

        return parent;
    }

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
