namespace Organizer.App.Services;

/// <summary>A page with its own find/filter box. Ctrl+F goes there while the page is shown; otherwise to the global search.</summary>
public interface IFindTarget
{
    /// <summary>Focuses the page's filter box. Returns false when the page has nothing to focus right now.</summary>
    bool FocusFind();
}
