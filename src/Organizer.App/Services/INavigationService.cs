using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary>Implemented by pages that may refuse to be left (unsaved changes).</summary>
public interface INavigationGuard
{
    /// <summary>Called before the page is navigated away from or the window closes. Returns false to stay.</summary>
    Task<bool> ConfirmLeaveAsync();

    /// <summary>True when <see cref="ConfirmLeaveAsync"/> would prompt (unsaved changes).</summary>
    bool HasUnsavedChanges { get; }

    /// <summary>True when the page already shows <paramref name="target"/> (possibly a reloaded instance of it).</summary>
    bool IsShowing(object target);
}

/// <summary>
/// A new item that is being written but does not exist yet: the editor shows <see cref="Template"/>
/// and creates it in <see cref="List"/> on the first save. Leaving the editor untouched creates nothing.
/// </summary>
public sealed record ItemDraft(ItemList List, Item Template);

/// <summary><see cref="INavigationService.CurrentTarget"/> (and the page parameter) while the history of <see cref="Item"/> is shown.</summary>
public sealed record ItemHistoryTarget(Item Item);

/// <summary>Marker for <see cref="INavigationService.CurrentTarget"/> while the list of archived projects is shown.</summary>
public sealed class ArchivedProjectsTarget
{
    public static ArchivedProjectsTarget Instance { get; } = new();

    private ArchivedProjectsTarget()
    {
    }
}

/// <summary>Drives the content frame on the right of the tree.</summary>
public interface INavigationService
{
    /// <summary>Shows the start page (nothing selected).</summary>
    void NavigateHome();

    /// <summary>Shows the project page: its lists and a search over its items.</summary>
    void NavigateToProject(Project project);

    void NavigateToList(ItemList list);

    /// <summary>Shows a folder of a notes list: its sub-folders and notes (the list page scoped to the folder).</summary>
    void NavigateToFolder(NoteFolder folder);

    void NavigateToItem(Item item);

    /// <summary>Opens the item editor for a not-yet-created item (see <see cref="ItemDraft"/>).</summary>
    void NavigateToDraft(ItemDraft draft);

    /// <summary>Shows the archived projects with their archive times and Unarchive buttons.</summary>
    void NavigateToArchivedProjects();

    /// <summary>Shows one archived project: its name, when it was archived and an Unarchive button.</summary>
    void NavigateToArchivedProject(ArchivedProject project);

    /// <summary>Shows the history of an issue or task: its versions, newest first, each with what changed, and Restore.</summary>
    void NavigateToHistory(Item item);

    void NavigateToSettings();

    /// <summary>Shows the full result list for a search query.</summary>
    void NavigateToSearch(string query);

    /// <summary>Re-shows the current page for the same target (after a rename or an external change).</summary>
    void Refresh();

    /// <summary>The model object the current page shows (an <see cref="ItemList"/>, an <see cref="Item"/>, ...), or null.</summary>
    object? CurrentTarget { get; }

    /// <summary>
    /// True when the current page already shows <paramref name="target"/>. Items count as the same
    /// when they have the same list folder and id, so a reloaded instance does not cause a new navigation.
    /// </summary>
    bool IsCurrent(object? target);

    /// <summary>Gives the current page (an <see cref="INavigationGuard"/>) the chance to save or veto. True when leaving is fine.</summary>
    Task<bool> ConfirmLeaveAsync();

    /// <summary>True when the current page has unsaved changes (<see cref="ConfirmLeaveAsync"/> would show a dialog).</summary>
    bool HasUnsavedChanges { get; }
}
