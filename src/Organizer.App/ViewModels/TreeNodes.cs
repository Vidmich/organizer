using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Organizer.App.Services;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>Ordering shared by the tree and the repository: default project first, then by name; lists by order; items by order then id.</summary>
public static class TreeOrder
{
    public static readonly Comparison<TreeNodeViewModel> Projects = (a, b) =>
    {
        var x = (ProjectNodeVm)a;
        var y = (ProjectNodeVm)b;
        int byDefault = y.Model.IsDefault.CompareTo(x.Model.IsDefault);
        return byDefault != 0 ? byDefault : string.Compare(x.Model.Name, y.Model.Name, StringComparison.CurrentCultureIgnoreCase);
    };

    public static readonly Comparison<TreeNodeViewModel> Lists = (a, b) =>
    {
        var x = (ListNodeVm)a;
        var y = (ListNodeVm)b;
        int byOrder = x.Model.Order.CompareTo(y.Model.Order);
        return byOrder != 0 ? byOrder : string.Compare(x.Model.Name, y.Model.Name, StringComparison.CurrentCultureIgnoreCase);
    };

    public static readonly Comparison<TreeNodeViewModel> Items = (a, b) =>
    {
        // The "+ New item" placeholder (see ListNodeVm.SyncPlaceholder) sorts after real items.
        if (a is not ItemNodeVm x)
        {
            return b is ItemNodeVm ? 1 : 0;
        }

        if (b is not ItemNodeVm y)
        {
            return -1;
        }

        int byOrder = x.Model.Order.CompareTo(y.Model.Order);
        return byOrder != 0 ? byOrder : x.Model.Id.CompareTo(y.Model.Id);
    };

    /// <summary>Inserts <paramref name="node"/> after every sibling that sorts before or equal to it.</summary>
    public static void Insert(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
    {
        int index = 0;
        while (index < siblings.Count && order(siblings[index], node) <= 0)
        {
            index++;
        }

        siblings.Insert(index, node);
    }
}

public sealed partial class ProjectNodeVm : TreeNodeViewModel
{
    public ProjectNodeVm(MainViewModel owner, Project model)
        : base(owner, parent: null)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Refresh();
    }

    public Project Model { get; }

    public override TreeNodeKind Kind => TreeNodeKind.Project;

    public override string Path => Model.Name;

    public override string FolderPath => Model.Path;

    public override string Tooltip => Model.Path;

    public override bool CanRename => !Model.IsDefault;

    public override bool CanDelete => !Model.IsDefault;

    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = Model.IsDefault ? TreeGlyphs.DefaultProject : TreeGlyphs.Project;
        base.Refresh();
    }

    /// <summary>Rebuilds the list nodes from the model, keeping the collapsed state of lists that still exist; new lists start open.</summary>
    public void Rebuild()
    {
        var collapsed = Children.Where(c => !c.IsExpanded).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        Children.Clear();
        foreach (ItemList list in Model.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new ListNodeVm(Owner, this, list);
            node.Rebuild();
            node.IsExpanded = !collapsed.Contains(node.Path);
            Children.Add(node);
        }
    }

    public ListNodeVm? FindList(ItemList list) =>
        Children.OfType<ListNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, list))
        ?? Children.OfType<ListNodeVm>().FirstOrDefault(n => n.Model.Name.Equals(list.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Context menu "New list ▸ Issues / Tasks / Notes"; the parameter is the <see cref="ListType"/> name.</summary>
    [RelayCommand]
    private Task NewList(string type) =>
        Owner.NewListAsync(this, Enum.TryParse(type, ignoreCase: true, out ListType parsed) ? parsed : ListType.Notes);
}

public sealed class ListNodeVm : TreeNodeViewModel
{
    public ListNodeVm(MainViewModel owner, ProjectNodeVm parent, ItemList model)
        : base(owner, parent)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Project = parent;
        Refresh();
    }

    public ItemList Model { get; }

    public ProjectNodeVm Project { get; }

    public override TreeNodeKind Kind => TreeNodeKind.List;

    public override string Path => $"{Model.Project.Name}/{Model.Name}";

    public override string FolderPath => Model.Path;

    public override string Tooltip => $"{Model.Type} · {Model.Items.Count} item(s)\n{Model.Path}";

    /// <summary>Singular noun for the list's items ("issue", "task", "note").</summary>
    public string Noun => MainViewModel.NounOf(Model.Type);

    /// <summary>Number of item nodes, nested ones included (the placeholder does not count).</summary>
    public int ItemCount => Items.Count();

    /// <summary>Every item node of the list, at the list level or nested under a milestone / note.</summary>
    public IEnumerable<ItemNodeVm> Items => Descendants().OfType<ItemNodeVm>();

    /// <summary>The nodes that can hold items: milestones (at the list level) and notes (at any depth).</summary>
    public IEnumerable<ItemNodeVm> Containers => Items.Where(n => n.CanHoldItems);

    /// <summary>
    /// Re-reads name and glyph and keeps the "+ New item" placeholder in step with the item
    /// nodes; the owner calls this after every item insertion or removal.
    /// </summary>
    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = TreeGlyphs.ForList(Model.Type);
        SyncPlaceholder();
        base.Refresh();
    }

    /// <summary>
    /// Rebuilds the item nodes from the model: tasks under their milestone, notes under their parent
    /// note (any depth), everything else at the list level; a broken parent link counts as top level
    /// (see <see cref="ItemTree.ParentOf"/>). Archived items get no node. Containers that were
    /// collapsed stay collapsed; new ones start open.
    /// </summary>
    public void Rebuild()
    {
        var collapsed = Containers.Where(c => !c.IsExpanded).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        Children.Clear();
        var nodes = new Dictionary<int, ItemNodeVm>();
        IEnumerable<Item> ordered = Model.Items.Where(i => !i.IsArchived).OrderBy(i => i.Order).ThenBy(i => i.Id);
        foreach (Item item in ordered.OrderBy(i => ItemTree.DepthOf(Model, i))) // parents before their children; stable within a depth
        {
            TreeNodeViewModel parent = ItemTree.ParentOf(Model, item) is { } p && nodes.TryGetValue(p.Id, out ItemNodeVm? parentNode) ? parentNode : this;
            var node = new ItemNodeVm(Owner, this, parent, item);
            node.IsExpanded = !collapsed.Contains(node.Path);
            TreeOrder.Insert(parent.Children, node, TreeOrder.Items);
            nodes[item.Id] = node;
        }

        Refresh();
    }

    /// <summary>
    /// The node <paramref name="item"/> belongs under: its milestone / parent note, or the list
    /// itself. The parent must already have a node, and it must not be the item's own node or one
    /// below it (a parent link that was edited into a cycle on disk).
    /// </summary>
    public TreeNodeViewModel ParentFor(Item item)
    {
        if (ItemTree.ParentOf(Model, item) is not { } parent || FindItem(parent) is not { } parentNode)
        {
            return this;
        }

        ItemNodeVm? own = FindItem(item);
        return own is not null && (ReferenceEquals(own, parentNode) || own.IsAncestorOf(parentNode)) ? this : parentNode;
    }

    /// <summary>Shows a <see cref="NewItemNodeVm"/> as the only child while the list has no items.</summary>
    private void SyncPlaceholder()
    {
        NewItemNodeVm? placeholder = Children.OfType<NewItemNodeVm>().FirstOrDefault();
        bool empty = ItemCount == 0;
        if (empty && placeholder is null)
        {
            Children.Add(new NewItemNodeVm(Owner, this));
        }
        else if (!empty && placeholder is not null)
        {
            if (ReferenceEquals(Owner.SelectedNode, placeholder))
            {
                // Keep a selection so the TreeView does not fall back to Home, but leave the page
                // alone: it is the list, or the draft that is being created right now (the
                // ItemAdded event arrives before the save has finished).
                Owner.SelectNodeQuietly(this);
            }

            Children.Remove(placeholder);
        }
    }

    public ItemNodeVm? FindItem(Item item) =>
        Items.FirstOrDefault(n => ReferenceEquals(n.Model, item))
        ?? FindItem(item.Id);

    public ItemNodeVm? FindItem(int id) => Items.FirstOrDefault(n => n.Model.Id == id);
}

/// <summary>
/// The "+ New note" row under a list without items: not a model object, only an invitation to
/// create the first one. It cannot be renamed, deleted or dragged; invoking it runs
/// <see cref="MainViewModel.NewItemCommand"/> for its list.
/// </summary>
public sealed class NewItemNodeVm : TreeNodeViewModel
{
    public NewItemNodeVm(MainViewModel owner, ListNodeVm parent)
        : base(owner, parent)
    {
        List = parent ?? throw new ArgumentNullException(nameof(parent));
        Refresh();
    }

    public ListNodeVm List { get; }

    public override TreeNodeKind Kind => TreeNodeKind.NewItem;

    public override string Path => $"{List.Path}/new";

    public override string FolderPath => List.Model.Path;

    public override string Tooltip => $"Create the first {List.Noun} in '{List.Model.Name}'";

    public override bool CanRename => false;

    public override bool CanDelete => false;

    public override void Refresh()
    {
        Name = $"New {List.Noun}";
        Glyph = TreeGlyphs.NewItem;
        base.Refresh();
    }
}

/// <summary>
/// An item row. A milestone holds its tasks and a note holds its sub-notes (<see cref="CanHoldItems"/>);
/// issues and plain tasks are leaves. <see cref="List"/> is the item's list whatever the node hangs off.
/// </summary>
public sealed class ItemNodeVm : TreeNodeViewModel
{
    private Item _model;

    public ItemNodeVm(MainViewModel owner, ListNodeVm list, TreeNodeViewModel parent, Item model)
        : base(owner, parent)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        List = list ?? throw new ArgumentNullException(nameof(list));
        Children.CollectionChanged += (_, _) => Glyph = GlyphFor(Model, Children.Count); // a note with sub-notes shows as a folder
        Refresh();
    }

    /// <summary>The item; replaced when an external edit reloads the file.</summary>
    public Item Model
    {
        get => _model;
        set
        {
            _model = value ?? throw new ArgumentNullException(nameof(value));
            Refresh();
        }
    }

    public ListNodeVm List { get; }

    public override TreeNodeKind Kind => TreeNodeKind.Item;

    /// <summary>True for a milestone task: the node can hold the tasks assigned to it.</summary>
    public bool IsMilestone => Model is TaskItem { IsMilestone: true };

    /// <summary>True when items can be nested under this node: a milestone, any note.</summary>
    public bool CanHoldItems => Model.CanHoldItems;

    /// <summary>"New note inside": the context-menu entry that creates a child (shown for containers only).</summary>
    public string NewChildText => $"New {List.Noun} inside";

    public override string Path => $"{List.Path}/{Model.Id}";

    public override string FolderPath => List.Model.Path;

    public string FilePath => Model.FilePath;

    /// <summary><c>organizer://Project/List/12</c>.</summary>
    public string Link =>
        $"organizer://{Uri.EscapeDataString(List.Model.Project.Name)}/{Uri.EscapeDataString(List.Model.Name)}/{Model.Id}";

    public override string Tooltip => $"#{Model.Id} · {Model.Title}\n{Model.FilePath}";

    public override void Refresh()
    {
        Name = Model.Title.Length == 0 ? $"#{Model.Id}" : Model.Title;
        Glyph = GlyphFor(Model, Children.Count);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(Link));
        OnPropertyChanged(nameof(CanHoldItems));
        base.Refresh();
    }

    private static string GlyphFor(Item item, int children) => item is Note && children > 0 ? TreeGlyphs.NoteFolder : TreeGlyphs.ForItem(item);
}
