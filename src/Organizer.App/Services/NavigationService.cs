using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Organizer.App.Views;
using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary>
/// <see cref="INavigationService"/> over the main window's <see cref="Frame"/>. Settings still
/// land on <see cref="PlaceholderPage"/>; task 09 swaps in its page here.
/// </summary>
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

    public void NavigateToList(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        Navigate(typeof(ListPage), list, list);
    }

    public void NavigateToItem(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Navigate(typeof(ItemPage), item, item);
    }

    public bool IsCurrent(object? target) =>
        target is not null && (ReferenceEquals(CurrentTarget, target) || (_frame?.Content is INavigationGuard page && page.IsShowing(target)));

    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_frame?.Content is INavigationGuard guard)
        {
            return await guard.ConfirmLeaveAsync();
        }

        return true;
    }

    public void NavigateToSettings() =>
        Navigate(
            typeof(PlaceholderPage),
            new PlaceholderContent(TreeGlyphs.Settings, "Settings", "Theme, data folder, MCP server, startup", "The settings page arrives with task 09."),
            SettingsTarget.Instance);

    public void Refresh()
    {
        _force = true;
        try
        {
            switch (CurrentTarget)
            {
                case ItemList list:
                    NavigateToList(list);
                    break;
                case Item item:
                    NavigateToItem(item);
                    break;
                case SettingsTarget:
                    NavigateToSettings();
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

    /// <summary>Marker for <see cref="CurrentTarget"/> while the settings page is shown.</summary>
    public sealed class SettingsTarget
    {
        public static SettingsTarget Instance { get; } = new();

        private SettingsTarget()
        {
        }
    }
}
