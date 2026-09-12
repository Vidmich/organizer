using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// What is being dragged inside the app: items of one list, one list, or one folder of a notes
/// list. Drags never leave the process, so the payload is kept in <see cref="Current"/> for the
/// duration of the operation instead of being serialised into the data package.
/// </summary>
public sealed class DragPayload
{
    private DragPayload(IReadOnlyList<Item> items, ItemList? list, NoteFolder? folder = null)
    {
        Items = items;
        List = list;
        Folder = folder;
    }

    /// <summary>The payload of the drag in progress, or null.</summary>
    public static DragPayload? Current { get; private set; }

    /// <summary>Dragged items (all from <see cref="SourceList"/>); empty when a list is dragged.</summary>
    public IReadOnlyList<Item> Items { get; }

    /// <summary>The dragged list, or null when items or a folder are dragged.</summary>
    public ItemList? List { get; }

    /// <summary>The dragged folder, or null when items or a list are dragged.</summary>
    public NoteFolder? Folder { get; }

    /// <summary>The list the dragged items belong to.</summary>
    public ItemList? SourceList => Items.Count > 0 ? Items[0].List : null;

    public bool IsItems => Items.Count > 0;

    /// <summary>True when the drag started in the navigation tree (the tree needs a different accepted operation, see the window).</summary>
    public bool IsTreeDrag { get; set; }

    public bool Contains(Item item) => Items.Any(i => ReferenceEquals(i, item));

    /// <summary>Starts an item drag; returns null (nothing to drag) when the items are not all attached to one list.</summary>
    public static DragPayload? BeginItems(IEnumerable<Item> items)
    {
        Item[] array = items.Where(i => i is not null).ToArray();
        if (array.Length == 0 || array[0].List is null || array.Any(i => !ReferenceEquals(i.List, array[0].List)))
        {
            return Current = null;
        }

        return Current = new DragPayload(array, null);
    }

    public static DragPayload BeginList(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return Current = new DragPayload([], list);
    }

    public static DragPayload BeginFolder(NoteFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return Current = new DragPayload([], null, folder);
    }

    public static void End() => Current = null;

    public override string ToString() => List is not null ? $"list {List}" : Folder is not null ? $"folder {Folder}" : $"{Items.Count} item(s) of {SourceList}";
}

/// <summary>
/// What a drop at the current position would do. <see cref="Execute"/> is null when the drop is not
/// allowed; <see cref="Caption"/> then explains why (or is empty for silently refused targets).
/// </summary>
public sealed record DropPlan(string Caption, Func<Task>? Execute)
{
    public bool IsAllowed => Execute is not null;

    public static DropPlan Refused(string reason = "") => new(reason, null);
}
