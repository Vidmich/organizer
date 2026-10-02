namespace Organizer.Core.Model;

/// <summary>
/// Navigation of the parent links inside one list (<see cref="Item.ParentId"/>): tasks under their
/// milestone, notes under their parent note. Broken links are tolerated the same way everywhere:
/// a parent that is missing, cannot hold items, or would close a cycle puts the item at the top level.
/// Each method makes a pass over the list; code asking about many items uses <see cref="ItemHierarchy"/>.
/// </summary>
public static class ItemTree
{
    /// <summary>The item <paramref name="item"/> is nested under, or null when it sits at the top level of the list.</summary>
    public static Item? ParentOf(ItemList list, Item item)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(item);
        if (!item.CanBeNested || item.ParentId is not { } parentId || parentId == item.Id)
        {
            return null;
        }

        Item? parent = list.Items.FirstOrDefault(i => i.Id == parentId);
        if (parent is null || !parent.CanHoldItems)
        {
            return null;
        }

        // A cycle (a ⇢ b ⇢ a) is cut at every link: each item in it counts as top level.
        var seen = new HashSet<int> { item.Id };
        for (Item? p = parent; p is not null; p = RawParent(list, p))
        {
            if (!seen.Add(p.Id))
            {
                return null;
            }
        }

        return parent;
    }

    /// <summary>The parent, grandparent, ... of <paramref name="item"/>, nearest first.</summary>
    public static IEnumerable<Item> AncestorsOf(ItemList list, Item item)
    {
        for (Item? p = ParentOf(list, item); p is not null; p = ParentOf(list, p))
        {
            yield return p;
        }
    }

    /// <summary>Number of ancestors: 0 at the top level.</summary>
    public static int DepthOf(ItemList list, Item item) => AncestorsOf(list, item).Count();

    /// <summary>True when <paramref name="item"/> is <paramref name="ancestor"/> or sits somewhere below it.</summary>
    public static bool IsOrIsUnder(ItemList list, Item item, Item ancestor) =>
        item.Id == ancestor.Id || AncestorsOf(list, item).Any(a => a.Id == ancestor.Id);

    /// <summary>The items directly under <paramref name="parent"/>, in list order.</summary>
    public static IReadOnlyList<Item> ChildrenOf(ItemList list, Item parent) => ItemHierarchy.Of(list).ChildrenOf(parent);

    /// <summary>The parent link as written, checked for existence and kind only (no cycle check).</summary>
    private static Item? RawParent(ItemList list, Item item)
    {
        if (!item.CanBeNested || item.ParentId is not { } parentId || parentId == item.Id)
        {
            return null;
        }

        Item? parent = list.Items.FirstOrDefault(i => i.Id == parentId);
        return parent is { CanHoldItems: true } ? parent : null;
    }
}
