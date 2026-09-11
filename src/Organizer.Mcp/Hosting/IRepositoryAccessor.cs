using Organizer.Core.Storage;

namespace Organizer.Mcp.Hosting;

/// <summary>
/// Hands the MCP tools the repository of the data folder that is currently open. The app swaps
/// repositories when the data folder changes, so tools resolve <see cref="Current"/> per call
/// instead of holding on to an instance.
/// </summary>
public interface IRepositoryAccessor
{
    /// <summary>The open repository, or null while no data folder is open.</summary>
    IOrganizerRepository? Current { get; }
}

/// <summary><see cref="IRepositoryAccessor"/> over one fixed repository (tests, command-line hosts).</summary>
public sealed class FixedRepositoryAccessor : IRepositoryAccessor
{
    public FixedRepositoryAccessor(IOrganizerRepository? repository)
    {
        Current = repository;
    }

    public IOrganizerRepository? Current { get; set; }
}
