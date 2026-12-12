using System.ComponentModel;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Organizer.Core.Model;
using Organizer.Core.Search;
using Organizer.Core.Storage;
using Organizer.Mcp.Apps;

namespace Organizer.Mcp.Tools;

/// <summary>Issues: list, search, get, create, update, set status, delete. The status change is its own tool so it can be permitted separately.</summary>
public sealed partial class OrganizerTools
{
    [McpAppUi(ResourceUri = OrganizerApps.IssueBoardUri)]
    [McpServerTool(UseStructuredContent = true, Name = "list_issues", Title = "List issues", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the issues of a project — of one issue list, or of every issue list when list is omitted — in display order, optionally filtered, as a page (total, offset, limit, items). Bodies are left out unless includeBody is true.")]
    public ItemPage ListIssues(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list; omit for all issue lists of the project.")] string? list = null,
        [Description("Keep issues with this status: planned, open, in-progress, resolved, closed or archived.")] string? status = null,
        [Description("Keep issues with this priority: low, medium, high or critical.")] string? priority = null,
        [Description("Keep issues carrying this label.")] string? label = null,
        [Description("Keep issues carrying this tag.")] string? tag = null,
        [Description("Include the Markdown body of every issue (default false).")] bool includeBody = false,
        [Description("Maximum number of issues to return (default 100).")] int? limit = null,
        [Description("Number of matching issues to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Issues);
        IEnumerable<Issue> issues = ItemsOf(lists).OfType<Issue>();
        issues = FilterIssues(issues, status, priority, label, tag);
        return Page(issues, project.Trim(), list?.Trim(), "issue", includeBody, limit, offset);
    }

    [McpServerTool(UseStructuredContent = true, Name = "search_issues", Title = "Search issues", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds issues of a project (optionally of one issue list) by text and fields: every word of text must occur in the title, body, labels or tags; " +
                 "title / body restrict words to that field; status, priority, label and tag filter exactly. Filters combine with AND. Results come in display order with bodies left out unless includeBody is true.")]
    public ItemPage SearchIssues(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list; omit for all issue lists of the project.")] string? list = null,
        [Description("Words that must all occur somewhere in the issue (title, body, labels, tags); \"quoted words\" form one term, '#12' matches an id.")] string? text = null,
        [Description("Words that must all occur in the title.")] string? title = null,
        [Description("Words that must all occur in the body.")] string? body = null,
        [Description("Keep issues with this status: planned, open, in-progress, resolved, closed or archived.")] string? status = null,
        [Description("Keep issues with this priority: low, medium, high or critical.")] string? priority = null,
        [Description("Keep issues carrying this label.")] string? label = null,
        [Description("Keep issues carrying this tag.")] string? tag = null,
        [Description("Include the Markdown body of every hit (default false).")] bool includeBody = false,
        [Description("Maximum number of hits (default 100).")] int? limit = null,
        [Description("Number of hits to skip (default 0).")] int? offset = null)
    {
        IReadOnlyList<ItemList> lists = ListsOf(Repository(), project, list, ListType.Issues);
        IEnumerable<Issue> issues = ItemsOf(lists).OfType<Issue>();
        issues = FilterIssues(issues, status, priority, label, tag);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var matcher = new SearchMatcher(SearchQuery.Parse(text));
            issues = issues.Where(matcher.IsMatch);
        }

        if (!string.IsNullOrWhiteSpace(title))
        {
            issues = issues.Where(i => ContainsWords(i.Title, title));
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            issues = issues.Where(i => ContainsWords(i.Body, body));
        }

        return Page(issues, project.Trim(), list?.Trim(), "issue", includeBody, limit, offset);
    }

    [McpAppUi(ResourceUri = OrganizerApps.ItemCardUri)]
    [McpServerTool(UseStructuredContent = true, Name = "get_issue", Title = "Get issue", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one issue with all of its fields, its Markdown body and the path of its file.")]
    public ItemInfo GetIssue(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Id of the issue within the list.")] int id) =>
        ItemInfo.From(IssueOf(Repository(), project, list, id), includeBody: true, includePath: true);

    [McpServerTool(UseStructuredContent = true, Name = "create_issue", Title = "Create issue", Destructive = false, OpenWorld = false)]
    [Description("Creates an issue at the end of an issue list and returns it with its new id.")]
    public async Task<ItemInfo> CreateIssue(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Title of the issue.")] string title,
        [Description("Markdown body.")] string? body = null,
        [Description("planned (default), open, in-progress, resolved, closed or archived.")] string? status = null,
        [Description("low, medium (default), high or critical.")] string? priority = null,
        [Description("Labels.")] string[]? labels = null,
        [Description("Tags.")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        ItemList owner = ListOf(repository, project, list, ListType.Issues);
        var template = new Issue
        {
            Title = Require(title, "title"),
            Body = CleanBody(body ?? ""),
            Status = ParseEnumOrNull<IssueStatus>(status, "status") ?? IssueStatus.Planned,
            Priority = ParseEnumOrNull<Priority>(priority, "priority") ?? Priority.Medium,
            Labels = Clean(labels ?? []),
            Tags = Clean(tags ?? []),
        };

        Item item = await Run(() => repository.CreateItemAsync(owner, template, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP created issue {Item} in {List}", item, owner);
        return ItemInfo.From(item, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "update_issue", Title = "Update issue", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Changes the given fields of an issue and leaves the others untouched (the status is changed with set_issue_status).")]
    public async Task<ItemInfo> UpdateIssue(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Id of the issue within the list.")] int id,
        [Description("New title.")] string? title = null,
        [Description("New Markdown body (replaces the whole body).")] string? body = null,
        [Description("New priority: low, medium, high or critical.")] string? priority = null,
        [Description("Replaces all labels (pass [] to clear).")] string[]? labels = null,
        [Description("Replaces all tags (pass [] to clear).")] string[]? tags = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        Issue issue = IssueOf(repository, project, list, id);
        if (title is not null)
        {
            issue.Title = Require(title, "title");
        }

        if (body is not null)
        {
            issue.Body = CleanBody(body);
        }

        if (priority is not null)
        {
            issue.Priority = ParseEnum<Priority>(priority, "priority");
        }

        if (labels is not null)
        {
            issue.Labels = Clean(labels);
        }

        if (tags is not null)
        {
            issue.Tags = Clean(tags);
        }

        await Run(() => repository.SaveItemAsync(issue, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP updated issue {Item} in {List}", issue, issue.List);
        return ItemInfo.From(issue, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "set_issue_status", Title = "Set issue status", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Sets the status of an issue: planned, open, in-progress, resolved, closed or archived (archived issues are put away: hidden in the app unless asked for).")]
    public async Task<ItemInfo> SetIssueStatus(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Id of the issue within the list.")] int id,
        [Description("planned, open, in-progress, resolved, closed or archived.")] string status,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        Issue issue = IssueOf(repository, project, list, id);
        issue.Status = ParseEnum<IssueStatus>(status, "status");
        await Run(() => repository.SaveItemAsync(issue, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP set status of issue {Item} in {List} to {Status}", issue, issue.List, issue.Status);
        return ItemInfo.From(issue, includeBody: false, includePath: true);
    }

    [McpServerTool(UseStructuredContent = true, Name = "delete_issue", Title = "Delete issue", Destructive = true, OpenWorld = false)]
    [Description("Deletes an issue (its file goes to the Recycle Bin)." + ConfirmNote)]
    public Task<OkResult> DeleteIssue(
        RequestContext<CallToolRequestParams> context,
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Id of the issue within the list.")] int id,
        CancellationToken ct = default) =>
        DeleteItemAsync(context, IssueOf(Repository(), project, list, id), ct);

    // ---------------------------------------------------------------- shared

    private static IEnumerable<Issue> FilterIssues(IEnumerable<Issue> issues, string? status, string? priority, string? label, string? tag)
    {
        if (ParseEnumOrNull<IssueStatus>(status, "status") is { } s)
        {
            issues = issues.Where(i => i.Status == s);
        }

        if (ParseEnumOrNull<Priority>(priority, "priority") is { } p)
        {
            issues = issues.Where(i => i.Priority == p);
        }

        if (!string.IsNullOrWhiteSpace(label))
        {
            issues = issues.Where(i => i.Labels.Any(l => l.Equals(label.Trim(), StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            issues = issues.Where(i => HasTag(i, tag));
        }

        return issues;
    }

    /// <summary>Deletes an issue, task, milestone or note after the user confirmed it (when the client can ask; see <see cref="ConfirmDeletion"/>).</summary>
    private async Task<OkResult> DeleteItemAsync(RequestContext<CallToolRequestParams> context, Item item, CancellationToken ct)
    {
        IOrganizerRepository repository = Repository();
        string kind = ItemInfo.KindOf(item);
        string description = $"{kind} {item} in {item.List}";
        int tasks = item is TaskItem { IsMilestone: true } && item.List is { } owner
            ? owner.Items.ToArray().Count(i => i.ParentId == item.Id)
            : 0;
        string title = item.Title.Length == 0 ? "" : $" '{item.Title}'";
        string? declined = ConfirmDeletion(
            context,
            $"Delete {kind} #{item.Id}{title} in '{item.List}'? Its file goes to the Recycle Bin."
                + (tasks > 0 ? $" Its {Plural(tasks, "task")} become unscheduled." : ""),
            confirm: true,
            needsConfirm: null);
        if (declined is not null)
        {
            return new OkResult(false, declined);
        }

        await Run(() => repository.DeleteItemAsync(item, ct)).ConfigureAwait(false);
        _logger.LogInformation("MCP deleted {Item}", description);
        return new OkResult(true, $"Deleted {description}.");
    }
}
