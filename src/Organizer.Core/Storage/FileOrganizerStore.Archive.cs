using Microsoft.Extensions.Logging;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// The project registry (<see cref="ProjectRegistry"/>): which folders are projects, archiving and
/// unarchiving them.
/// </summary>
public sealed partial class FileOrganizerStore
{
    private ProjectRegistry? _registry;

    /// <summary>The registry, read (or built) on first use when no load has read it yet.</summary>
    private ProjectRegistry Registry => _registry ??= ProjectRegistry.Load(RootPath, _logger);

    public IReadOnlyList<ArchivedProject> ArchivedProjects => _registry?.Archived ?? [];

    public bool IsActiveProject(string projectPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        string path = PathGuard.Normalize(projectPath);
        return PathGuard.IsUnder(RootPath, path)
            && PathGuard.PathComparer.Equals(Path.GetDirectoryName(path), RootPath)
            && Registry.IsActive(Path.GetFileName(path));
    }

    public Task ForgetProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        Registry.Remove(project.Name);
        return SaveRegistryQuietlyAsync(ct);
    }

    public async Task<ArchivedProject> ArchiveProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.IsDefault)
        {
            throw new InvalidOperationException($"The '{Project.DefaultName}' project cannot be archived.");
        }

        PathGuard.EnsureUnder(RootPath, project.Path);
        ProjectRegistry registry = Registry;
        if (!registry.IsActive(project.Name))
        {
            throw new InvalidOperationException($"'{project.Name}' is not an active project.");
        }

        registry.Archive(project.Name, Now());
        try
        {
            await registry.SaveAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            registry.SetActive(project.Name); // not archived after all
            throw;
        }

        foreach (ItemList list in project.Lists)
        {
            _listLocks.TryRemove(list.Path, out _);
        }

        foreach (string file in _unreadable.Keys.Where(f => PathGuard.IsUnder(project.Path, f)).ToList())
        {
            _unreadable.TryRemove(file, out _);
        }

        _logger.LogInformation("Archived project {Project}", project.Name);
        return registry.Archived.First(a => a.Name.Equals(project.Name, PathGuard.PathComparison));
    }

    public async Task<Project> UnarchiveProjectAsync(ArchivedProject archived, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archived);
        ProjectRegistry registry = Registry;
        if (!registry.IsArchived(archived.Name))
        {
            throw new InvalidOperationException($"'{archived.Name}' is not an archived project.");
        }

        string path = PathGuard.Combine(RootPath, archived.Name);
        Project project = await LoadProjectAsync(path, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The folder of '{archived.Name}' is gone: {path}");
        registry.SetActive(project.Name);
        try
        {
            await registry.SaveAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            registry.Archive(archived.Name, archived.ArchivedAt); // still archived
            throw;
        }

        _logger.LogInformation("Unarchived project {Project}", project.Name);
        return project;
    }

    /// <summary>Writes the registry when it changed; a failure is only logged (the load or sync goes on, the next start rebuilds what it cannot read).</summary>
    private async Task SaveRegistryQuietlyAsync(CancellationToken ct)
    {
        try
        {
            await Registry.SaveAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The list of projects could not be saved");
        }
    }
}
