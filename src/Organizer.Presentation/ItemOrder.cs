using Organizer.Core.Model;

namespace Organizer.Presentation;

/// <summary>The manual order of a list's items and how a move rearranges it.</summary>
public static class ItemOrder
{
    /// <summary>The items of a list in their manual order.</summary>
    public static List<Item> Ordered(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Items.OrderBy(i => i.Order).ThenBy(i => i.Id).ToList();
    }

    /// <summary>
    /// <paramref name="ordered"/> with <paramref name="moving"/> taken out and re-inserted before
    /// (or after) <paramref name="anchor"/>; a null anchor appends. When the anchor is itself one of
    /// the moving items the nearest item outside the selection in that direction is used instead.
    /// </summary>
    public static List<Item> Arrange(IReadOnlyList<Item> ordered, IReadOnlyList<Item> moving, Item? anchor, bool after)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(moving);
        var moved = new HashSet<Item>(moving, ReferenceEqualityComparer.Instance);
        var result = ordered.Where(i => !moved.Contains(i)).ToList();
        var block = ordered.Where(moved.Contains).ToList();
        int index = result.Count;
        if (anchor is not null)
        {
            int at = IndexOf(ordered, anchor);
            if (at >= 0)
            {
                // Walk away from the selection until an item that stays put is found.
                int step = after ? 1 : -1;
                int probe = at;
                while (probe >= 0 && probe < ordered.Count && moved.Contains(ordered[probe]))
                {
                    probe += step;
                }

                if (probe < 0)
                {
                    index = 0;
                }
                else if (probe >= ordered.Count)
                {
                    index = result.Count;
                }
                else
                {
                    index = IndexOf(result, ordered[probe]) + (after ? 1 : 0);
                }
            }
        }

        result.InsertRange(index, block);
        return result;
    }

    private static int IndexOf(IReadOnlyList<Item> items, Item item)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], item))
            {
                return i;
            }
        }

        return -1;
    }
}
