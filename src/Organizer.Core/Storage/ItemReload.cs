using Organizer.Core.Model;

namespace Organizer.Core.Storage;

public enum ItemReloadKind
{
    /// <summary>File content matches the in-memory item (or neither exists).</summary>
    Unchanged,
    Added,
    /// <summary>The in-memory item was replaced by a fresh instance.</summary>
    Changed,
    Removed,
    /// <summary>The file exists but could not be parsed; the in-memory item, if any, was kept.</summary>
    Unreadable,
}

/// <summary>Outcome of <see cref="IOrganizerStore.ReloadItemAsync"/>.</summary>
/// <param name="Item">The item now in the list (null for <see cref="ItemReloadKind.Removed"/>).</param>
/// <param name="Previous">The instance that was replaced or removed, if any.</param>
public readonly record struct ItemReload(ItemReloadKind Kind, Item? Item, Item? Previous)
{
    public static ItemReload Unchanged(Item? item = null) => new(ItemReloadKind.Unchanged, item, null);
}
