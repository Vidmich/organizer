namespace Organizer.App.ViewModels;

/// <summary>
/// The expansion state of the tree as the nodes that differ from their default (see
/// <see cref="TreeNodeViewModel.DefaultExpanded"/>): the containers the user collapsed and the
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

    /// <summary>Records the nodes among <paramref name="nodes"/> that differ from their default; a container without children has nothing to collapse and is skipped.</summary>
    public static TreeExpansion Of(IEnumerable<TreeNodeViewModel> nodes)
    {
        var state = new TreeExpansion();
        foreach (TreeNodeViewModel node in nodes)
        {
            state.Record(node);
        }

        return state;
    }

    public void Record(TreeNodeViewModel node)
    {
        if (node.IsExpanded == node.DefaultExpanded)
        {
            return;
        }

        if (node.IsExpanded)
        {
            Expanded.Add(node.Path);
        }
        else if (node.Children.Count > 0 || node is not (ItemNodeVm or FolderNodeVm))
        {
            Collapsed.Add(node.Path);
        }
    }

    /// <summary>Whether <paramref name="node"/> is shown open: its recorded state, else its default.</summary>
    public bool For(TreeNodeViewModel node) =>
        Expanded.Contains(node.Path) || (!Collapsed.Contains(node.Path) && node.DefaultExpanded);
}
