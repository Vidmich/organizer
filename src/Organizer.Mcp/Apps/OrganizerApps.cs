using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Organizer.Mcp.Apps;

/// <summary>
/// The MCP Apps (<c>io.modelcontextprotocol/ui</c>) pages of the server: HTML that a client which
/// supports the extension shows next to a tool's result. Tools point to them with
/// <c>[McpAppUi]</c>; clients without the extension ignore the pointer and keep the JSON result.
/// The pages are embedded in this assembly; the shared script and style (<c>app-core.js</c>,
/// <c>app-core.css</c>: host protocol, theme, sizing, tool calls) are inlined into each page where
/// it says <c>/*@include name*/</c>, so every served page is self-contained (no external scripts,
/// styles or connections) and the host's default, closed content security policy applies.
/// </summary>
[McpServerResourceType]
public sealed class OrganizerApps
{
    /// <summary>One issue, task or milestone as a card, with its status or done state switchable (get_issue, get_task, get_milestone).</summary>
    public const string ItemCardUri = "ui://organizer/item-card.html";

    /// <summary>Issues on a board, one column per status; dragging a card changes its status (list_issues).</summary>
    public const string IssueBoardUri = "ui://organizer/issue-board.html";

    /// <summary>Tasks grouped by milestone with progress and done checkboxes (list_tasks).</summary>
    public const string TaskListUri = "ui://organizer/task-list.html";

    /// <summary>The versions of an issue or task with their changes and a body diff (get_issue_history, get_task_history).</summary>
    public const string ItemHistoryUri = "ui://organizer/item-history.html";

    private static readonly ConcurrentDictionary<string, string> Pages = new(StringComparer.Ordinal);

    [McpServerResource(UriTemplate = ItemCardUri, Name = "item_card", Title = "Item card", MimeType = McpApps.HtmlMimeType)]
    [Description("Interactive card for an issue, task or milestone, shown by MCP Apps hosts next to get_issue, get_task and get_milestone.")]
    public static TextResourceContents ItemCard() => Page(ItemCardUri, "item-card.html");

    [McpServerResource(UriTemplate = IssueBoardUri, Name = "issue_board", Title = "Issue board", MimeType = McpApps.HtmlMimeType)]
    [Description("Board of issues by status, shown by MCP Apps hosts next to list_issues; dragging a card changes its status.")]
    public static TextResourceContents IssueBoard() => Page(IssueBoardUri, "issue-board.html");

    [McpServerResource(UriTemplate = TaskListUri, Name = "task_list", Title = "Task list", MimeType = McpApps.HtmlMimeType)]
    [Description("Tasks grouped by milestone with progress and done checkboxes, shown by MCP Apps hosts next to list_tasks.")]
    public static TextResourceContents TaskList() => Page(TaskListUri, "task-list.html");

    [McpServerResource(UriTemplate = ItemHistoryUri, Name = "item_history", Title = "Item history", MimeType = McpApps.HtmlMimeType)]
    [Description("The versions of an issue or task with their changes and a body diff, shown by MCP Apps hosts next to get_issue_history and get_task_history.")]
    public static TextResourceContents ItemHistory() => Page(ItemHistoryUri, "item-history.html");

    /// <summary>The page with the shared parts inlined (loaded once).</summary>
    internal static string Html(string name) => Pages.GetOrAdd(name, static n =>
    {
        string html = Load(n);
        foreach (string part in new[] { "app-core.css", "app-core.js" })
        {
            html = html.Replace($"/*@include {part}*/", Load(part), StringComparison.Ordinal);
        }

        return html;
    });

    private static TextResourceContents Page(string uri, string name) => new()
    {
        Uri = uri,
        MimeType = McpApps.HtmlMimeType,
        Text = Html(name),
        Meta = new JsonObject { ["ui"] = new JsonObject { ["prefersBorder"] = true } },
    };

    private static string Load(string name)
    {
        using Stream stream = typeof(OrganizerApps).Assembly.GetManifestResourceStream($"Organizer.Mcp.Apps.{name}")
            ?? throw new InvalidOperationException($"The app file '{name}' is not embedded in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
