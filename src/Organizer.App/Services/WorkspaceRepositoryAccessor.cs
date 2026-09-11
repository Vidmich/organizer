using Organizer.Core.Search;
using Organizer.Core.Storage;
using Organizer.Mcp.Hosting;

namespace Organizer.App.Services;

/// <summary>Points the MCP tools at the repository of the data folder that is currently open.</summary>
public sealed class WorkspaceRepositoryAccessor : IRepositoryAccessor
{
    private readonly IWorkspaceService _workspace;

    public WorkspaceRepositoryAccessor(IWorkspaceService workspace)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
    }

    public IOrganizerRepository? Current => _workspace.Repository;

    public ISearchService? Search => _workspace.Search;
}
