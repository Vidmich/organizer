using Organizer.Core.Model;

namespace Organizer.Presentation;

/// <summary>Whether a drop does nothing (no caption, no feedback), is refused (with the reason as caption) or moves something.</summary>
public enum DropKind
{
    None,
    Refused,
    Move,
}

// ---------------------------------------------------------------- the list page

/// <summary>A row of a list page as <see cref="ListDrop"/> sees it.</summary>
public abstract record DropRow;

/// <summary>An item row: a task, milestone, issue or note.</summary>
public sealed record ItemDropRow(Item Item) : DropRow;

/// <summary>A checkbox item of <paramref name="Task"/>'s body, shown under it.</summary>
public sealed record SubTaskDropRow(Item Task) : DropRow;

/// <summary>The "Unscheduled" header above the tasks without a milestone.</summary>
public sealed record GroupHeaderDropRow : DropRow;

/// <summary>A sub-folder of the shown notes folder.</summary>
public sealed record FolderDropRow(NoteFolder Folder) : DropRow;

/// <summary>The page the rows are dropped on.</summary>
/// <param name="List">The shown list.</param>
/// <param name="ManualSort">The list is sorted by its manual order (only then does a position mean anything).</param>
/// <param name="ShownFolder">For a notes list, the folder shown (null: the top level).</param>
public sealed record ListDropPage(ItemList List, bool ManualSort, NoteFolder? ShownFolder = null);

/// <summary>What a drop on a list page does (see <see cref="ListDrop"/>).</summary>
/// <param name="Parent">The milestone the tasks end up under (null: unscheduled), when <see cref="ParentChange"/>.</param>
/// <param name="Anchor">The item the dropped ones go before (or after, with <see cref="After"/>); null appends.</param>
/// <param name="Reorder">The drop sets the manual order.</param>
/// <param name="Folder">The folder the notes end up in (null: the top level), when <see cref="FolderChange"/>.</param>
public sealed record ListDropDecision(
    DropKind Kind,
    string Caption,
    int? Parent = null,
    Item? Anchor = null,
    bool After = false,
    bool Reorder = false,
    bool ParentChange = false,
    NoteFolder? Folder = null,
    bool FolderChange = false)
{
    public static ListDropDecision None { get; } = new(DropKind.None, "");

    public static ListDropDecision Refused(string reason) => new(DropKind.Refused, reason);
}

/// <summary>
/// The rules for dropping items on a list page: onto a row (a folder, a milestone, the
/// "Unscheduled" header) or between rows (a position in the manual order, and the milestone or
/// folder that position belongs to). Items from another list (<c>foreign</c>) are moved here; the
/// list's own items are re-parented, moved into a folder or reordered. Dropping a selection where
/// it already is does nothing.
/// </summary>
public static class ListDrop
{
    /// <summary>A drop onto <paramref name="target"/>.</summary>
    public static ListDropDecision Onto(ListDropPage page, IReadOnlyList<Item> items, bool foreign, DropRow target)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(target);
        if (page.List.Type == ListType.Issues)
        {
            return ListDropDecision.None;
        }

        ItemList list = page.List;
        string what = ItemTexts.Describe(items);
        var nestable = items.Where(i => i.CanBeNested).ToList(); // tasks (not milestones)
        switch (target)
        {
            case FolderDropRow { Folder: var folder }:
                if (!foreign && items.All(i => ReferenceEquals(i.Folder, folder)))
                {
                    return ListDropDecision.None;
                }

                return new(DropKind.Move, $"Move {what} into '{folder.Name}'", Folder: folder, FolderChange: true);

            case ItemDropRow { Item: { CanHoldItems: true } container } when !Contains(items, container):
                if (!foreign && nestable.Count == 0)
                {
                    return ListDropDecision.Refused("Milestones cannot be nested");
                }

                if (!foreign && items.Any(i => ItemTree.IsOrIsUnder(list, container, i)))
                {
                    return ListDropDecision.Refused($"Cannot move {what} into itself");
                }

                if (!foreign && nestable.All(t => ParentOf(list, t) == container.Id))
                {
                    return ListDropDecision.None;
                }

                return new(DropKind.Move, $"Move {what} to milestone '{MilestoneTitle(list, container.Id)}'", Parent: container.Id, ParentChange: true);

            case GroupHeaderDropRow:
                if (!foreign && (nestable.Count == 0 || nestable.All(t => ParentOf(list, t) is null)))
                {
                    return ListDropDecision.None;
                }

                return new(DropKind.Move, $"Move {what} to Unscheduled", ParentChange: true);

            default:
                return ListDropDecision.None;
        }
    }

    /// <summary>
    /// A drop between rows, before the row at <paramref name="index"/> (0 … <paramref name="count"/>)
    /// of the rows <paramref name="rowAt"/> returns. A position among a task's sub-tasks counts as
    /// right after the task; the tasks' milestone is the one of the row below, else of the row
    /// above (right after a milestone means inside it).
    /// </summary>
    public static ListDropDecision Between(ListDropPage page, IReadOnlyList<Item> items, bool foreign, Func<int, DropRow?> rowAt, int count, int index)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(rowAt);
        ItemList list = page.List;
        string what = ItemTexts.Describe(items);
        var nestable = items.Where(i => i.CanBeNested).ToList();

        DropRow? above = index > 0 && index - 1 < count ? rowAt(index - 1) : null;
        DropRow? below = index >= 0 && index < count ? rowAt(index) : null;
        if (below is SubTaskDropRow belowSub)
        {
            // Between a task and its sub-tasks, or among them: after the task (its sub-tasks follow it anyway).
            above = new ItemDropRow(belowSub.Task);
            below = null;
            for (int i = index + 1; i < count; i++)
            {
                if (rowAt(i) is { } row and not SubTaskDropRow)
                {
                    below = row;
                    break;
                }
            }
        }
        else if (above is SubTaskDropRow aboveSub)
        {
            above = new ItemDropRow(aboveSub.Task);
        }

        bool aboveDragged = above is ItemDropRow a && Contains(items, a.Item);
        bool belowDragged = below is ItemDropRow b && Contains(items, b.Item);
        if (!foreign && (aboveDragged && belowDragged || aboveDragged && below is null || belowDragged && above is null))
        {
            return ListDropDecision.None; // dropping the selection onto its own edge changes nothing
        }

        (Item? anchor, bool after) = below is ItemDropRow belowRow ? (belowRow.Item, false)
            : above is ItemDropRow aboveRow ? (aboveRow.Item, true)
            : ((Item?)null, false);

        bool grouped = list.Type == ListType.Tasks;
        int? parent = grouped ? GroupOf(list, above, below) : null;
        if (!foreign && parent is { } target && list.Items.FirstOrDefault(i => i.Id == target) is { } container
            && items.Any(i => ItemTree.IsOrIsUnder(list, container, i)))
        {
            return ListDropDecision.Refused($"Cannot move {what} into itself");
        }

        bool parentChange = grouped && (foreign ? parent is not null : nestable.Any(t => ParentOf(list, t) != parent));

        // Notes dropped between the rows land in the shown folder (from the filter's flat hit list, too).
        bool notes = list.Type == ListType.Notes;
        NoteFolder? folder = page.ShownFolder;
        bool folderChange = notes && (foreign ? folder is not null : items.Any(i => !ReferenceEquals(i.Folder, folder)));
        bool reorder = page.ManualSort;
        if (!foreign && !reorder && !parentChange && !folderChange)
        {
            return ListDropDecision.Refused("Sort by 'Manual order' to reorder");
        }

        string caption;
        if (foreign)
        {
            caption = $"Move {what} here";
        }
        else if (parentChange)
        {
            caption = parent is { } id ? $"Move {what} to milestone '{MilestoneTitle(list, id)}'" : $"Move {what} to Unscheduled";
        }
        else if (folderChange)
        {
            caption = folder is null ? $"Move {what} to the top level" : $"Move {what} into '{folder.Name}'";
        }
        else
        {
            caption = below is ItemDropRow bl ? $"Move {what} before '{ItemTexts.Name(bl.Item)}'"
                : above is ItemDropRow ab ? $"Move {what} after '{ItemTexts.Name(ab.Item)}'"
                : $"Move {what} to the end";
        }

        return new(DropKind.Move, caption, parent, anchor, after, reorder, parentChange, folder, folderChange);
    }

    /// <summary>The milestone (null: unscheduled) a task dropped between <paramref name="above"/> and <paramref name="below"/> belongs to.</summary>
    private static int? GroupOf(ItemList list, DropRow? above, DropRow? below)
    {
        if (below is ItemDropRow { Item.CanBeNested: true } next)
        {
            return ParentOf(list, next.Item);
        }

        return above switch
        {
            ItemDropRow { Item: TaskItem { IsMilestone: true } milestone } => milestone.Id,
            ItemDropRow previous => ParentOf(list, previous.Item),
            _ => null,
        };
    }

    /// <summary>The id of the item's milestone as the list shows it; a broken link (or an item of another list) counts as unscheduled.</summary>
    private static int? ParentOf(ItemList list, Item item) => ReferenceEquals(item.List, list) ? ItemTree.ParentOf(list, item)?.Id : null;

    private static string MilestoneTitle(ItemList list, int id) =>
        list.Items.FirstOrDefault(i => i.Id == id) is { } item ? ItemTexts.Name(item) : $"#{id}";

    private static bool Contains(IReadOnlyList<Item> items, Item item) => items.Any(i => ReferenceEquals(i, item));
}

// ---------------------------------------------------------------- the tree

/// <summary>A node of the navigation tree as <see cref="TreeDrop"/> sees it.</summary>
public abstract record DropNode;

public sealed record ProjectDropNode(Project Project) : DropNode;

public sealed record ListDropNode(ItemList List) : DropNode;

/// <summary>The "+ New item" row of an empty list.</summary>
public sealed record NewItemDropNode(ItemList List) : DropNode;

public sealed record FolderDropNode(NoteFolder Folder) : DropNode;

public sealed record ItemDropNode(Item Item) : DropNode;

public enum TreeDropAction
{
    /// <summary>Move the items to <see cref="TreeDropDecision.List"/> (before <see cref="TreeDropDecision.Before"/>, into <see cref="TreeDropDecision.Folder"/>); within their own list this is a reorder.</summary>
    MoveToList,

    /// <summary>Put the tasks under <see cref="TreeDropDecision.Parent"/> (null: unscheduled).</summary>
    AssignParent,

    /// <summary>Put the notes into <see cref="TreeDropDecision.Folder"/> (null: the top level).</summary>
    AssignFolder,

    /// <summary>Move the dragged folder into <see cref="TreeDropDecision.Folder"/> (null: the top level of its list).</summary>
    MoveFolder,
}

/// <summary>What a drop on the tree does (see <see cref="TreeDrop"/>).</summary>
public sealed record TreeDropDecision(
    DropKind Kind,
    string Caption,
    TreeDropAction Action = TreeDropAction.MoveToList,
    ItemList? List = null,
    Item? Before = null,
    NoteFolder? Folder = null,
    Item? Parent = null)
{
    public static TreeDropDecision None { get; } = new(DropKind.None, "");

    public static TreeDropDecision Refused(string reason) => new(DropKind.Refused, reason);
}

/// <summary>
/// The rules for dropping items or a folder on a node of the navigation tree: a list or the
/// "+ New item" row takes items from other lists (or un-nests / un-folders the list's own), a
/// folder takes notes, a milestone takes tasks of its list, an item is a position (before it).
/// </summary>
public static class TreeDrop
{
    /// <summary>A drop of <paramref name="items"/> from <paramref name="source"/> on <paramref name="target"/>.</summary>
    public static TreeDropDecision Items(IReadOnlyList<Item> items, ItemList source, DropNode target)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        string what = ItemTexts.Describe(items);
        bool nestable = items.All(i => i.CanBeNested); // tasks (not milestones)
        switch (target)
        {
            case ListDropNode { List: var list } when !ReferenceEquals(list, source):
                return new(DropKind.Move, $"Move {what} to {list}", TreeDropAction.MoveToList, list);

            case ListDropNode when nestable && items.Any(i => ItemTree.ParentOf(source, i) is not null):
                return new(DropKind.Move, $"Move {what} to Unscheduled", TreeDropAction.AssignParent);

            case ListDropNode when items.Any(i => i.Folder is not null):
                return new(DropKind.Move, $"Move {what} to the top level", TreeDropAction.AssignFolder);

            case NewItemDropNode { List: var list } when !ReferenceEquals(list, source):
                return new(DropKind.Move, $"Move {what} to {list}", TreeDropAction.MoveToList, list);

            case FolderDropNode { Folder: var folder }:
                if (ReferenceEquals(folder.List, source))
                {
                    return items.All(i => ReferenceEquals(i.Folder, folder))
                        ? TreeDropDecision.Refused($"Already in '{folder.Name}'")
                        : new(DropKind.Move, $"Move {what} into '{folder.Name}'", TreeDropAction.AssignFolder, Folder: folder);
                }

                return new(DropKind.Move, $"Move {what} to {folder.List}, into '{folder.Name}'", TreeDropAction.MoveToList, folder.List, Folder: folder);

            case ItemDropNode { Item: { CanHoldItems: true } container } when nestable && ReferenceEquals(container.List, source):
                if (items.Any(i => ItemTree.IsOrIsUnder(source, container, i)))
                {
                    return TreeDropDecision.Refused($"Cannot move {what} into itself");
                }

                return items.All(i => ItemTree.ParentOf(source, i)?.Id == container.Id)
                    ? TreeDropDecision.Refused($"Already in '{ItemTexts.Name(container)}'")
                    : new(DropKind.Move, $"Move {what} to milestone '{ItemTexts.Name(container)}'", TreeDropAction.AssignParent, Parent: container);

            case ItemDropNode { Item: var item } when !items.Any(i => ReferenceEquals(i, item)) && item.List is { } itemList:
                return ReferenceEquals(itemList, source)
                    ? new(DropKind.Move, $"Move {what} before '{ItemTexts.Name(item)}'", TreeDropAction.MoveToList, source, item)
                    : new(DropKind.Move, $"Move {what} to {itemList}, before '{ItemTexts.Name(item)}'", TreeDropAction.MoveToList, itemList, item);

            case ProjectDropNode:
                return TreeDropDecision.Refused("Drop on a list");

            default:
                return TreeDropDecision.None;
        }
    }

    /// <summary>A folder dragged in the tree goes into another folder or to the top level of its own list.</summary>
    public static TreeDropDecision Folder(NoteFolder folder, DropNode target)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(target);
        switch (target)
        {
            case ListDropNode { List: var list } when ReferenceEquals(list, folder.List):
                return folder.Parent is null
                    ? TreeDropDecision.Refused("Already at the top level")
                    : new(DropKind.Move, $"Move folder '{folder.Name}' to the top level", TreeDropAction.MoveFolder);

            case FolderDropNode { Folder: var into } when ReferenceEquals(into.List, folder.List):
                if (into.IsOrIsUnder(folder))
                {
                    return TreeDropDecision.Refused($"Cannot move folder '{folder.Name}' into itself");
                }

                return ReferenceEquals(folder.Parent, into)
                    ? TreeDropDecision.Refused($"Already in '{into.Name}'")
                    : new(DropKind.Move, $"Move folder '{folder.Name}' into '{into.Name}'", TreeDropAction.MoveFolder, Folder: into);

            case ListDropNode or FolderDropNode or ItemDropNode or NewItemDropNode:
                return TreeDropDecision.Refused("Folders stay in their list; drop on a folder or on the list");

            default:
                return TreeDropDecision.None;
        }
    }
}
