using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Organizer.App.Services;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>Ordering shared by the tree and the repository: default project first, then by name; lists by order; items by order then id.</summary>
public static class TreeOrder
{
    /// <summary>The top level: the default project, the other projects by name, then "Archived Projects".</summary>
    public static readonly Comparison<TreeNodeViewModel> Projects = (a, b) =>
    {
        switch (a, b)
        {
            case (ProjectNodeVm x, ProjectNodeVm y):
                int byDefault = y.Model.IsDefault.CompareTo(x.Model.IsDefault);
                return byDefault != 0 ? byDefault : string.Compare(x.Model.Name, y.Model.Name, StringComparison.CurrentCultureIgnoreCase);
            case (ProjectNodeVm, _):
                return -1;
            case (_, ProjectNodeVm):
                return 1;
            default:
                return 0;
        }
    };

    public static readonly Comparison<TreeNodeViewModel> Lists = (a, b) =>
    {
        var x = (ListNodeVm)a;
        var y = (ListNodeVm)b;
        int byOrder = x.Model.Order.CompareTo(y.Model.Order);
        return byOrder != 0 ? byOrder : string.Compare(x.Model.Name, y.Model.Name, StringComparison.CurrentCultureIgnoreCase);
    };

    /// <summary>Under a list or folder: folders first (by name), then items (by order, id), then the "+ New item" placeholder.</summary>
    public static readonly Comparison<TreeNodeViewModel> Items = (a, b) =>
    {
        int byRank = Rank(a).CompareTo(Rank(b));
        if (byRank != 0)
        {
            return byRank;
        }

        switch (a, b)
        {
            case (FolderNodeVm f, FolderNodeVm g):
                return string.Compare(f.Model.Name, g.Model.Name, StringComparison.CurrentCultureIgnoreCase);
            case (ItemNodeVm x, ItemNodeVm y):
                int byOrder = x.Model.Order.CompareTo(y.Model.Order);
                return byOrder != 0 ? byOrder : x.Model.Id.CompareTo(y.Model.Id);
            default:
                return 0;
        }

        static int Rank(TreeNodeViewModel node) => node switch
        {
            FolderNodeVm => 0,
            ItemNodeVm => 1,
            _ => 2, // the placeholder (see ListNodeVm.SyncPlaceholder)
        };
    };

    /// <summary>
    /// Inserts <paramref name="node"/> after every sibling that sorts before or equal to it. The
    /// siblings are kept in <paramref name="order"/>, so this appends when the node sorts last (the
    /// usual case while a list's nodes are built in order) and finds the place by binary search
    /// otherwise; a linear scan made rebuilding a list of thousands of items quadratic.
    /// </summary>
    public static void Insert(ObservableCollection<TreeNodeViewModel> siblings, TreeNodeViewModel node, Comparison<TreeNodeViewModel> order)
    {
        int count = siblings.Count;
        if (count == 0 || order(siblings[count - 1], node) <= 0)
        {
            siblings.Add(node);
            return;
        }

        int lo = 0;
        int hi = count - 1; // siblings[hi] sorts after the node
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (order(siblings[mid], node) <= 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        siblings.Insert(lo, node);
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

    public override bool CanArchive => !Model.IsDefault;

    public override ICommand? CreateListCommand => NewListCommand;

    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = Model.IsDefault ? TreeGlyphs.DefaultProject : TreeGlyphs.Project;
        base.Refresh();
    }

    /// <summary>Rebuilds the list nodes from the model, keeping the collapsed state of lists that still exist; new lists start open.</summary>
    public void Rebuild()
    {
        TreeExpansion state = TreeExpansion.Of(Children);
        Children.Clear();
        foreach (ItemList list in Model.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new ListNodeVm(Owner, this, list);
            node.Rebuild();
            node.IsExpanded = state.For(node);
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

    /// <summary>Every item node of the list, at the list level or nested under a milestone / in a folder.</summary>
    public IEnumerable<ItemNodeVm> Items => Descendants().OfType<ItemNodeVm>();

    /// <summary>Every folder node of the list, any depth.</summary>
    public IEnumerable<FolderNodeVm> Folders => Descendants().OfType<FolderNodeVm>();

    /// <summary>The nodes that can hold items and are expandable: milestones (at the list level) and folders (at any depth).</summary>
    public IEnumerable<TreeNodeViewModel> Containers => Descendants().Where(n => n is FolderNodeVm or ItemNodeVm { CanHoldItems: true });

    /// <summary>True for a notes list: it can hold folders.</summary>
    public override bool CanHoldFolders => Model.Type == ListType.Notes;

    public override string NewItemText => $"New {Noun}";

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
    /// Rebuilds the nodes from the model: the folders of a notes list (any depth, before the items),
    /// notes inside their folder, tasks under their milestone, everything else at the list level; a
    /// broken parent link counts as top level (see <see cref="ItemTree.ParentOf"/>). Archived items
    /// get no node. Containers keep the state the user gave them; new ones (and milestones whose
    /// done state changed) start with their default (see <see cref="TreeExpansion"/>).
    /// <para>
    /// The nodes of items (by id) and folders (by instance) that are still there are kept and
    /// refreshed, and each children collection only changes where membership or order differ:
    /// re-creating every node made the visible TreeView redo all of its work for a list of thousands
    /// of items whenever a batch of files changed on disk.
    /// </para>
    /// </summary>
    public void Rebuild()
    {
        TreeExpansion state = TreeExpansion.Of(Containers);
        var oldFolders = new Dictionary<NoteFolder, FolderNodeVm>(ReferenceEqualityComparer.Instance);
        foreach (FolderNodeVm folderNode in Folders)
        {
            oldFolders.TryAdd(folderNode.Model, folderNode);
        }

        var oldItems = new Dictionary<int, ItemNodeVm>();
        foreach (ItemNodeVm itemNode in Items)
        {
            oldItems.TryAdd(itemNode.Model.Id, itemNode);
        }

        // The children each container should have, built from the model (containers in parent-first order).
        var desired = new Dictionary<TreeNodeViewModel, List<TreeNodeViewModel>>(ReferenceEqualityComparer.Instance) { [this] = [] };
        var folderNodes = new Dictionary<NoteFolder, FolderNodeVm>(ReferenceEqualityComparer.Instance);
        foreach (NoteFolder folder in Model.Folders)
        {
            AddFolder(this, folder);
        }

        var nodes = new Dictionary<int, ItemNodeVm>();
        ItemHierarchy hierarchy = ItemHierarchy.Of(Model);
        IEnumerable<Item> ordered = Model.Items.Where(i => !i.IsArchived).OrderBy(i => i.Order).ThenBy(i => i.Id);
        foreach (Item item in ordered.OrderBy(hierarchy.DepthOf)) // parents before their children; stable within a depth
        {
            TreeNodeViewModel parent = item.Folder is { } folder
                ? (folderNodes.TryGetValue(folder, out FolderNodeVm? folderNode) ? folderNode : this)
                : hierarchy.ParentOf(item) is { } p && nodes.TryGetValue(p.Id, out ItemNodeVm? parentNode) ? parentNode : this;
            ItemNodeVm node;
            if (oldItems.Remove(item.Id, out ItemNodeVm? reused))
            {
                node = reused;
                node.Parent = parent;
                if (!ReferenceEquals(node.Model, item))
                {
                    node.Model = item; // refreshes
                }
                else
                {
                    node.Refresh();
                }
            }
            else
            {
                node = new ItemNodeVm(Owner, this, parent, item);
                node.IsExpanded = state.For(node);
            }

            desired[parent].Add(node);
            desired[node] = [];
            nodes[item.Id] = node;
        }

        if (Children.OfType<NewItemNodeVm>().FirstOrDefault() is { } placeholder)
        {
            desired[this].Add(placeholder); // kept or removed by Refresh (SyncPlaceholder) below
        }

        // Take every node out of the place it leaves before putting it anywhere, so no node is ever
        // in two collections; then bring each collection in order (moves as remove + insert: the
        // TreeView ignores a move).
        var stay = new Dictionary<TreeNodeViewModel, HashSet<TreeNodeViewModel>>(ReferenceEqualityComparer.Instance);
        foreach ((TreeNodeViewModel container, List<TreeNodeViewModel> children) in desired)
        {
            children.Sort(Comparer<TreeNodeViewModel>.Create(TreeOrder.Items));
            stay[container] = new HashSet<TreeNodeViewModel>(children, ReferenceEqualityComparer.Instance);
        }

        foreach (TreeNodeViewModel container in desired.Keys)
        {
            CollectionSync.RemoveMissing(container.Children, stay[container]);
        }

        foreach ((TreeNodeViewModel container, List<TreeNodeViewModel> children) in desired)
        {
            CollectionSync.Reconcile(container.Children, children, useMove: false);
        }

        Refresh();

        void AddFolder(TreeNodeViewModel parent, NoteFolder folder)
        {
            FolderNodeVm node;
            if (oldFolders.Remove(folder, out FolderNodeVm? reused))
            {
                node = reused;
                node.Parent = parent;
                node.Refresh();
            }
            else
            {
                node = new FolderNodeVm(Owner, this, parent, folder);
                node.IsExpanded = state.For(node);
            }

            desired[parent].Add(node);
            desired[node] = [];
            folderNodes[folder] = node;
            foreach (NoteFolder child in folder.Folders)
            {
                AddFolder(node, child);
            }
        }
    }

    /// <summary>
    /// The node <paramref name="item"/> belongs under: its folder, its milestone, or the list
    /// itself. The parent must already have a node, and it must not be the item's own node or one
    /// below it (a parent link that was edited into a cycle on disk).
    /// </summary>
    public TreeNodeViewModel ParentFor(Item item)
    {
        if (item.Folder is { } folder)
        {
            return FindFolder(folder) ?? (TreeNodeViewModel)this;
        }

        if (ItemTree.ParentOf(Model, item) is not { } parent || FindItem(parent) is not { } parentNode)
        {
            return this;
        }

        ItemNodeVm? own = FindItem(item);
        return own is not null && (ReferenceEquals(own, parentNode) || own.IsAncestorOf(parentNode)) ? this : parentNode;
    }

    /// <summary>The node a folder belongs under: its parent folder's node, or the list.</summary>
    public TreeNodeViewModel ParentFor(NoteFolder folder) =>
        folder.Parent is { } parent ? FindFolder(parent) ?? (TreeNodeViewModel)this : this;

    public FolderNodeVm? FindFolder(NoteFolder folder) =>
        Folders.FirstOrDefault(n => ReferenceEquals(n.Model, folder))
        ?? FindFolder(folder.RelativePath);

    /// <summary>The folder node at a path inside the list (<c>Recipes/Sweet</c>, case-insensitive).</summary>
    public FolderNodeVm? FindFolder(string relativePath) =>
        Folders.FirstOrDefault(n => n.Model.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>Shows a <see cref="NewItemNodeVm"/> as the only child while the list has neither items nor folders.</summary>
    private void SyncPlaceholder()
    {
        NewItemNodeVm? placeholder = Children.OfType<NewItemNodeVm>().FirstOrDefault();
        bool empty = ItemCount == 0 && !Folders.Any();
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
/// A sub-folder of a notes list (<see cref="NoteFolder"/>): holds its sub-folders (first) and its
/// notes. <see cref="List"/> is the folder's list whatever the node hangs off.
/// </summary>
public sealed class FolderNodeVm : TreeNodeViewModel
{
    public FolderNodeVm(MainViewModel owner, ListNodeVm list, TreeNodeViewModel parent, NoteFolder model)
        : base(owner, parent)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        List = list ?? throw new ArgumentNullException(nameof(list));
        Refresh();
    }

    public NoteFolder Model { get; }

    public ListNodeVm List { get; }

    public override TreeNodeKind Kind => TreeNodeKind.Folder;

    public override bool CanHoldFolders => true;

    public override string NewItemText => "New note";

    public override string Path => $"{List.Path}/{Model.RelativePath}";

    public override string FolderPath => Model.Path;

    public override string Tooltip => $"Folder {Model.RelativePath}\n{Model.Path}";

    /// <summary>The notes and folders directly inside, for menus and prompts: "3 notes, 1 folder".</summary>
    public string ContentsText
    {
        get
        {
            int notes = Model.AllItems().Count();
            int folders = Model.Descendants().Count();
            string n = notes == 1 ? "1 note" : $"{notes} notes";
            return folders == 0 ? n : $"{n} and {(folders == 1 ? "1 folder" : $"{folders} folders")}";
        }
    }

    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = TreeGlyphs.NoteFolder;
        base.Refresh();
    }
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

    public override bool CanDrag => false;

    public override string NewItemText => Name;

    public override void Refresh()
    {
        Name = $"New {List.Noun}";
        Glyph = TreeGlyphs.NewItem;
        base.Refresh();
    }
}

/// <summary>
/// An item row. A milestone holds its tasks (<see cref="CanHoldItems"/>); issues, plain tasks and
/// notes are leaves (notes sit in folder nodes). <see cref="List"/> is the item's list whatever the node hangs off.
/// </summary>
public sealed class ItemNodeVm : TreeNodeViewModel
{
    private Item _model;

    public ItemNodeVm(MainViewModel owner, ListNodeVm list, TreeNodeViewModel parent, Item model)
        : base(owner, parent)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        List = list ?? throw new ArgumentNullException(nameof(list));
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

    /// <summary>A done milestone starts collapsed: its tasks are finished and only take room.</summary>
    protected override bool ComputeDefaultExpanded() => Model is not TaskItem { IsMilestone: true, Done: true };

    /// <summary>True when items can be nested under this node: a milestone.</summary>
    public override bool CanHoldItems => Model.CanHoldItems;

    /// <summary>"New task inside": the context-menu entry that creates a child (shown for milestones only).</summary>
    public override string NewChildText => $"New {List.Noun} inside";

    public override string ExplorerText => "Show in Explorer";

    public override string Path => $"{List.Path}/{Model.Id}";

    public override string FolderPath => List.Model.Path;

    public string FilePath => Model.FilePath;

    /// <summary><c>organizer://Project/List/12</c>.</summary>
    public string Link =>
        $"organizer://{Uri.EscapeDataString(List.Model.Project.Name)}/{Uri.EscapeDataString(List.Model.Name)}/{Model.Id}";

    public override string Tooltip => $"#{Model.Id} · {Model.Title}\n{Model.FilePath}";

    /// <summary>The item's tags, shown as chips after the name like on the list pages.</summary>
    public override IReadOnlyList<string> Tags => _tags;

    private IReadOnlyList<string> _tags = [];

    public override bool HasTags => _tags.Count > 0;

    public override string IdText => ItemTexts.NumberBesideName(Model);

    public override bool HasHistory => MainViewModel.HasHistory(Model);

    public override string IdToolTip => ItemTexts.NumberTooltip(Model);

    public override void Refresh()
    {
        Name = ItemTexts.Name(Model);
        Glyph = TreeGlyphs.ForItem(Model);
        _tags = Model.Tags.ToArray();
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(IdText));
        OnPropertyChanged(nameof(HasIdText));
        OnPropertyChanged(nameof(IdToolTip));
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(Link));
        OnPropertyChanged(nameof(CanHoldItems));
        base.Refresh();
    }
}
