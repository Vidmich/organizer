using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Organizer.App.Views;
using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary>
/// <see cref="INavigationService"/> over the main window's <see cref="Frame"/>. Lists and items
/// currently land on <see cref="PlaceholderPage"/>; tasks 07/08/09 swap in their pages here.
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
        Navigate(
            typeof(PlaceholderPage),
            new PlaceholderContent(
                TreeGlyphs.ForList(list.Type),
                list.Name,
                $"{list.Project.Name} · {list.Type} · {Plural(list.Items.Count, "item")}",
                "The list view arrives with task 07."),
            list);
    }

    public void NavigateToItem(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Navigate(
            typeof(PlaceholderPage),
            new PlaceholderContent(
                TreeGlyphs.ForItem(item),
                item.Title,
                item.List is null ? $"#{item.Id}" : $"{item.List.Project.Name} / {item.List.Name} · #{item.Id}",
                "The item editor arrives with task 08."),
            item);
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
        if (!_force && frame.CurrentSourcePageType == page && ReferenceEquals(CurrentTarget, target) && target is not null)
        {
            return;
        }

        CurrentTarget = target;
        frame.Navigate(page, parameter, Transition);
        // Pages are cheap to recreate and the tree is the navigation model; no back stack.
        frame.BackStack.Clear();
    }

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>Marker for <see cref="CurrentTarget"/> while the settings page is shown.</summary>
    public sealed class SettingsTarget
    {
        public static SettingsTarget Instance { get; } = new();

        private SettingsTarget()
        {
        }
    }
}
