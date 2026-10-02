namespace Organizer.Presentation;

/// <summary>What <see cref="TreeExpansion"/> needs to know about a node of the navigation tree.</summary>
public interface IExpandableNode
{
    /// <summary>Tree path, the key the state is kept under (<c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c>, ...).</summary>
    string Path { get; }

    bool IsExpanded { get; }

    /// <summary>How the node starts when nothing was recorded for it: open, except a done milestone.</summary>
    bool DefaultExpanded { get; }

    /// <summary>
    /// False for a container that has nothing to collapse right now (an empty folder or milestone):
    /// its collapsed state is not worth recording. Projects and lists are always recorded.
    /// </summary>
    bool CanRecordCollapsed { get; }
}

/// <summary>
/// The expansion state of the tree as the nodes that differ from their default (see
/// <see cref="IExpandableNode.DefaultExpanded"/>): the containers the user collapsed and the
/// ones (done milestones) the user opened. Everything else gets its default, so a new node, or a
/// milestone that just became done, starts the way the default says.
/// </summary>
public sealed class TreeExpansion
{
    public TreeExpansion()
        : this([], [])
    {
    }

    public TreeExpansion(IEnumerable<string> collapsed, IEnumerable<string> expanded)
    {
        Collapsed = new HashSet<string>(collapsed, StringComparer.Ordinal);
        Expanded = new HashSet<string>(expanded, StringComparer.Ordinal);
    }

    /// <summary>Paths of nodes collapsed although their default is open.</summary>
    public HashSet<string> Collapsed { get; }

    /// <summary>Paths of nodes open although their default is collapsed.</summary>
    public HashSet<string> Expanded { get; }

    /// <summary>Records the nodes among <paramref name="nodes"/> that differ from their default.</summary>
    public static TreeExpansion Of(IEnumerable<IExpandableNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var state = new TreeExpansion();
        foreach (IExpandableNode node in nodes)
        {
            state.Record(node);
        }

        return state;
    }

    public void Record(IExpandableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.IsExpanded == node.DefaultExpanded)
        {
            return;
        }

        if (node.IsExpanded)
        {
            Expanded.Add(node.Path);
        }
        else if (node.CanRecordCollapsed)
        {
            Collapsed.Add(node.Path);
        }
    }

    /// <summary>Whether <paramref name="node"/> is shown open: its recorded state, else its default.</summary>
    public bool For(IExpandableNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Expanded.Contains(node.Path) || (!Collapsed.Contains(node.Path) && node.DefaultExpanded);
    }
}
