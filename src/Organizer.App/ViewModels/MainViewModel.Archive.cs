using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// Archiving projects: "Archive project" on a project (tree menu, project page), "Unarchive" on an
/// archived one (tree menu, the archive pages), and the "Archived Projects" node at the bottom of
/// the tree that lists them.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>"Archived Projects" at the bottom of the tree; null while no data folder is open.</summary>
    private ArchivedProjectsNodeVm? _archive;

    /// <summary>Context menu "Archive project" of a project node.</summary>
    [RelayCommand]
    private Task ArchiveProject(TreeNodeViewModel? node) =>
        node is ProjectNodeVm { CanArchive: true } project ? ArchiveProjectAsync(project.Model) : Task.CompletedTask;

    /// <summary>
    /// Asks, then archives <paramref name="project"/>: it leaves the tree, the search and the MCP
    /// server and is no longer loaded at startup; its node under "Archived Projects" is selected.
    /// Used by the tree and the project page.
    /// </summary>
    public Task ArchiveProjectAsync(Project project) => RunAsync("Archive project", async () =>
    {
        ArgumentNullException.ThrowIfNull(project);
        IOrganizerRepository repo = RequireRepository();
        if (project.IsDefault)
        {
            return;
        }

        if (!await _dialogs.ConfirmAsync(
                $"Archive project '{project.Name}'?",
                "The project leaves the tree, the search and the MCP server and is no longer loaded at startup. "
                + "Its folder stays where it is. You can unarchive it any time from Archived Projects at the bottom of the tree.",
                "Archive"))
        {
            return;
        }

        if (!await _navigation.ConfirmLeaveAsync())
        {
            return; // the open page (perhaps of this project) has unsaved changes the user wants to keep
        }

        ArchivedProject archived = await repo.ArchiveProjectAsync(project);
        RemoveNode(FindProjectNode(project));
        RebuildArchive();
        UpdateStatus();
        ShowMessage(InfoBarSeverity.Success, "Project archived", $"'{archived.Name}' is in Archived Projects.");
        if (_archive?.Find(archived.Name) is { } node)
        {
            SelectNode(node);
        }
    });

    /// <summary>Context menu "Unarchive" of an archived project node.</summary>
    [RelayCommand]
    private Task Unarchive(TreeNodeViewModel? node) =>
        node is ArchivedProjectNodeVm archived ? UnarchiveProjectAsync(archived.Model) : Task.CompletedTask;

    /// <summary>Loads an archived project back into the tree and selects it; used by the tree and the archive pages.</summary>
    public Task UnarchiveProjectAsync(ArchivedProject archived) => RunAsync("Unarchive project", async () =>
    {
        ArgumentNullException.ThrowIfNull(archived);
        IOrganizerRepository repo = RequireRepository();
        Project project;
        IsLoading = true;
        try
        {
            project = await repo.UnarchiveProjectAsync(archived);
        }
        finally
        {
            IsLoading = false;
        }

        ProjectNodeVm node = EnsureProjectNode(project);
        RebuildArchive();
        UpdateStatus();
        ShowMessage(InfoBarSeverity.Success, "Project unarchived", $"'{project.Name}' is back among the projects.");
        SelectNode(node);
    });

    /// <summary>Shows the page of an archived project, selecting its node; used by the list of archived projects.</summary>
    public void ShowArchivedProject(ArchivedProject archived)
    {
        ArgumentNullException.ThrowIfNull(archived);
        if (_archive?.Find(archived.Name) is { } node && !ReferenceEquals(SelectedNode, node))
        {
            SelectNode(node); // navigates through the selection
        }
        else
        {
            _navigation.NavigateToArchivedProject(archived);
        }
    }
}
