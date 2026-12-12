using System.ComponentModel;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Server;
using Organizer.Core.History;
using Organizer.Core.Model;
using Organizer.Core.Storage;
using Organizer.Mcp.Apps;

namespace Organizer.Mcp.Tools;

/// <summary>The history of issues and tasks: read-only; restoring an earlier version is done in the app.</summary>
public sealed partial class OrganizerTools
{
    private const int DefaultHistoryLimit = 20;

    [McpAppUi(ResourceUri = OrganizerApps.ItemHistoryUri)]
    [McpServerTool(UseStructuredContent = true, Name = "get_issue_history", Title = "Get issue history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns the history of an issue, newest first, as a page: when each version was made, by whom (app, mcp, outside = the file was edited " +
                 "outside Organizer, unknown = the version the issue had when history began), what kind of change it was (created, edited, moved, restored, recorded) " +
                 "and which fields changed from what to what. Bodies of the versions are left out unless includeBodies is true.")]
    public Task<HistoryPage> GetIssueHistory(
        [Description("Name of the project.")] string project,
        [Description("Name of the issue list.")] string list,
        [Description("Id of the issue within the list.")] int id,
        [Description("Include the Markdown body of every version (default false).")] bool includeBodies = false,
        [Description("Maximum number of versions to return (default 20).")] int? limit = null,
        [Description("Number of versions to skip (default 0).")] int? offset = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        return HistoryOf(repository, IssueOf(repository, project, list, id), includeBodies, limit, offset, ct);
    }

    [McpAppUi(ResourceUri = OrganizerApps.ItemHistoryUri)]
    [McpServerTool(UseStructuredContent = true, Name = "get_task_history", Title = "Get task history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns the history of a task or a milestone, newest first, as a page: when each version was made, by whom (app, mcp, outside = the file was edited " +
                 "outside Organizer, unknown = the version the task had when history began), what kind of change it was (created, edited, moved, restored, recorded) " +
                 "and which fields changed from what to what. Bodies of the versions are left out unless includeBodies is true.")]
    public Task<HistoryPage> GetTaskHistory(
        [Description("Name of the project.")] string project,
        [Description("Name of the task list.")] string list,
        [Description("Id of the task or milestone within the list.")] int id,
        [Description("Include the Markdown body of every version (default false).")] bool includeBodies = false,
        [Description("Maximum number of versions to return (default 20).")] int? limit = null,
        [Description("Number of versions to skip (default 0).")] int? offset = null,
        CancellationToken ct = default)
    {
        IOrganizerRepository repository = Repository();
        return HistoryOf(repository, ItemOf(repository, ListOf(repository, project, list, ListType.Tasks), id), includeBodies, limit, offset, ct);
    }

    private static async Task<HistoryPage> HistoryOf(IOrganizerRepository repository, Item item, bool includeBodies, int? limit, int? offset, CancellationToken ct)
    {
        IReadOnlyList<HistoryEntry> all = await repository.ReadHistoryAsync(item, ct).ConfigureAwait(false);
        int skip = Math.Max(0, offset ?? 0);
        int take = limit is > 0 ? limit.Value : DefaultHistoryLimit;
        HistoryEntryInfo[] page = all.Skip(skip).Take(take).Select(e => HistoryEntryInfo.From(e, includeBodies)).ToArray();
        return new HistoryPage(item.List!.Project.Name, item.List.Name, item.Id, item.Title, all.Count, skip, take, page);
    }
}
