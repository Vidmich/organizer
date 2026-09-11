using Organizer.Core.Model;

namespace Organizer.App.Services;

/// <summary>Drives the content frame on the right of the tree.</summary>
public interface INavigationService
{
    /// <summary>Shows the start page (nothing selected).</summary>
    void NavigateHome();

    void NavigateToList(ItemList list);

    void NavigateToItem(Item item);

    void NavigateToSettings();

    /// <summary>Re-shows the current page for the same target (after a rename or an external change).</summary>
    void Refresh();

    /// <summary>The model object the current page shows (an <see cref="ItemList"/>, an <see cref="Item"/>, ...), or null.</summary>
    object? CurrentTarget { get; }
}
