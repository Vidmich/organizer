using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Organizer.App.Views;
using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary><see cref="INavigationService"/> over the main window's <see cref="Frame"/>.</summary>
public sealed class NavigationService : INavigationService
{
    private static readonly NavigationTransitionInfo Transition = new SuppressNavigationTransitionInfo();
    private Frame? _frame;
    private bool _force;

    public object? CurrentTarget { get; private set; }

    /// <summary>Called by the main window once its frame exists.</summary>
    public void Attach(Frame frame)
    {
        _frame = frame ?? throw new ArgumentNullException(nameof(frame));
        if (_frame.Content is null)
        {
            NavigateHome();
        }
    }

    public void NavigateHome() => Navigate(typeof(HomePage), null, target: null);

    public void NavigateToProject(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Navigate(typeof(ProjectPage), project, project);
    }

    public void NavigateToList(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        Navigate(typeof(ListPage), list, list);
    }

    public void NavigateToFolder(NoteFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Navigate(typeof(ListPage), folder, folder);
    }

    public void NavigateToItem(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Navigate(typeof(ItemPage), item, item);
    }

    public void NavigateToDraft(ItemDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        Navigate(typeof(ItemPage), draft, draft);
    }

    public bool IsCurrent(object? target) =>
        target is not null && (ReferenceEquals(CurrentTarget, target)
            || (target is ArchivedProject && Equals(CurrentTarget, target)) // a value: the same project archived at the same time
            || (_frame?.Content is INavigationGuard page && page.IsShowing(target)));

    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_frame?.Content is INavigationGuard guard)
        {
            return await guard.ConfirmLeaveAsync();
        }

        return true;
    }

    public bool HasUnsavedChanges => _frame?.Content is INavigationGuard guard && guard.HasUnsavedChanges;

    public void NavigateToSettings() => Navigate(typeof(SettingsPage), null, SettingsTarget.Instance);

    public void NavigateToArchivedProjects() => Navigate(typeof(ArchivedProjectsPage), ArchivedProjectsTarget.Instance, ArchivedProjectsTarget.Instance);

    public void NavigateToArchivedProject(ArchivedProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        Navigate(typeof(ArchivedProjectsPage), project, project);
    }

    public void NavigateToHistory(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var target = new ItemHistoryTarget(item);
        Navigate(typeof(HistoryPage), target, target);
    }

    public void NavigateToSearch(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var target = new SearchTarget(query);
        Navigate(typeof(SearchResultsPage), target, target);
    }

    public void Refresh()
    {
        _force = true;
        try
        {
            switch (CurrentTarget)
            {
                case Project project:
                    NavigateToProject(project);
                    break;
                case ItemList list:
                    NavigateToList(list);
                    break;
                case NoteFolder folder:
                    NavigateToFolder(folder);
                    break;
                case Item item:
                    NavigateToItem(item);
                    break;
                case ItemDraft draft:
                    NavigateToDraft(draft);
                    break;
                case SettingsTarget:
                    NavigateToSettings();
                    break;
                case ArchivedProjectsTarget:
                    NavigateToArchivedProjects();
                    break;
                case ArchivedProject archived:
                    NavigateToArchivedProject(archived);
                    break;
                case ItemHistoryTarget history:
                    NavigateToHistory(history.Item);
                    break;
                case SearchTarget search:
                    NavigateToSearch(search.Query);
                    break;
                default:
                    NavigateHome();
                    break;
            }
        }
        finally
        {
            _force = false;
        }
    }

    private void Navigate(Type page, object? parameter, object? target)
    {
        Frame frame = _frame ?? throw new InvalidOperationException("The navigation frame is not attached yet.");
        if (!_force && frame.CurrentSourcePageType == page && IsCurrent(target))
        {
            CurrentTarget = target; // same thing, possibly a reloaded instance; the page rebinds itself
            return;
        }

        CurrentTarget = target;
        frame.Navigate(page, parameter, Transition);
        // Pages are cheap to recreate and the tree is the navigation model; no back stack.
        frame.BackStack.Clear();
    }

    /// <summary><see cref="CurrentTarget"/> while the search results page is shown; also the page's navigation parameter.</summary>
    public sealed record SearchTarget(string Query);

    /// <summary>Marker for <see cref="CurrentTarget"/> while the settings page is shown.</summary>
    public sealed class SettingsTarget
    {
        public static SettingsTarget Instance { get; } = new();

        private SettingsTarget()
        {
        }
    }
}
