namespace Organizer.Core.Model;

/// <summary>
/// The parent links of one list resolved all at once, by the rules of <see cref="ItemTree"/>
/// (a parent that is missing, cannot hold items or closes a cycle puts the item at the top level).
/// <see cref="ItemTree"/> answers one question in a pass over the list; this answers any number
/// after one pass, so code that walks every item (the milestone rule after each save, tree and row
/// building) stays linear in the size of the list. A snapshot: build a new one after the list changed.
/// </summary>
public sealed class ItemHierarchy
{
    private readonly ItemList _list;
    private readonly Dictionary<int, Item> _byId = [];
    private readonly Dictionary<Item, Item?> _parents = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, List<Item>> _children = [];
    private readonly Dictionary<Item, int> _depths = new(ReferenceEqualityComparer.Instance);

    private ItemHierarchy(ItemList list)
    {
        _list = list;
        foreach (Item item in list.Items)
        {
            _byId.TryAdd(item.Id, item); // the first item with an id is the one links resolve to
        }

        var terminates = new Dictionary<int, bool>();
        foreach (Item item in list.Items)
        {
            Item? parent = ReferenceEquals(_byId[item.Id], item)
                ? (ChainTerminates(item.Id, terminates) ? RawParent(item) : null)
                : ItemTree.ParentOf(list, item); // a duplicate id: rare, take the slow, literal path
            _parents[item] = parent;
            if (parent is not null)
            {
                if (!_children.TryGetValue(parent.Id, out List<Item>? siblings))
                {
                    _children[parent.Id] = siblings = [];
                }

                siblings.Add(item);
            }
        }
    }

    /// <summary>Resolves every parent link of <paramref name="list"/>.</summary>
    public static ItemHierarchy Of(ItemList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return new ItemHierarchy(list);
    }

    /// <summary>The item <paramref name="item"/> is nested under, or null at the top level (see <see cref="ItemTree.ParentOf"/>).</summary>
    public Item? ParentOf(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _parents.TryGetValue(item, out Item? parent) ? parent : ItemTree.ParentOf(_list, item);
    }

    /// <summary>The items directly under <paramref name="parent"/>, in list order.</summary>
    public IReadOnlyList<Item> ChildrenOf(Item parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return _children.TryGetValue(parent.Id, out List<Item>? children) ? children : [];
    }

    /// <summary>Number of ancestors: 0 at the top level.</summary>
    public int DepthOf(Item item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_depths.TryGetValue(item, out int depth))
        {
            return depth;
        }

        depth = ParentOf(item) is { } parent ? DepthOf(parent) + 1 : 0; // no cycles survive ParentOf, so this ends
        _depths[item] = depth;
        return depth;
    }

    /// <summary>The parent link as written, checked for existence and kind only.</summary>
    private Item? RawParent(Item item) =>
        item.CanBeNested && item.ParentId is { } parentId && parentId != item.Id
        && _byId.TryGetValue(parentId, out Item? parent) && parent.CanHoldItems
            ? parent
            : null;

    /// <summary>
    /// True when following the written parent links from the item with <paramref name="id"/> ends at
    /// the top level without meeting an id twice (<see cref="ItemTree.ParentOf"/> cuts every link
    /// whose chain runs into a cycle). Memoized for every id met on the way.
    /// </summary>
    private bool ChainTerminates(int id, Dictionary<int, bool> known)
    {
        var path = new List<int>();
        var onPath = new HashSet<int>();
        bool result;
        int current = id;
        while (true)
        {
            if (known.TryGetValue(current, out result))
            {
                break;
            }

            if (!onPath.Add(current))
            {
                result = false; // back at an id of this walk: a cycle
                break;
            }

            path.Add(current);
            if (RawParent(_byId[current]) is not { } parent)
            {
                result = true;
                break;
            }

            current = parent.Id;
        }

        foreach (int step in path)
        {
            known[step] = result;
        }

        return result;
    }
}
