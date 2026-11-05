using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Organizer.App.ViewModels;

public enum TreeNodeKind
{
    Project,
    List,

    /// <summary>A sub-folder of a notes list (<see cref="FolderNodeVm"/>).</summary>
    Folder,
    Item,

    /// <summary>The "+ New note" placeholder shown under a list that has no items.</summary>
    NewItem,

    /// <summary>"Archived Projects" at the bottom of the tree (<see cref="ArchivedProjectsNodeVm"/>).</summary>
    Archive,

    /// <summary>An archived project under <see cref="Archive"/> (<see cref="ArchivedProjectNodeVm"/>).</summary>
    ArchivedProject,
}

/// <summary>
/// One row of the navigation tree. Nodes wrap a Core model object, expose what the template
/// binds to (<see cref="Name"/>, <see cref="Glyph"/>, <see cref="Children"/>) and carry the
/// inline-rename state. Commands live on <see cref="Owner"/> and take the node as parameter.
/// </summary>
public abstract partial class TreeNodeViewModel : ObservableObject, IExpandableNode
{
    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string Glyph { get; set; } = "";

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditText { get; set; } = "";

    private bool _refreshed;

    protected TreeNodeViewModel(MainViewModel owner, TreeNodeViewModel? parent)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Parent = parent;
    }

    public MainViewModel Owner { get; }

    /// <summary>The parent node; changed by <see cref="MainViewModel"/> when a task moves into or out of a milestone.</summary>
    public TreeNodeViewModel? Parent { get; internal set; }

    public ObservableCollection<TreeNodeViewModel> Children { get; } = [];

    public abstract TreeNodeKind Kind { get; }

    /// <summary>
    /// How the node starts when nothing was recorded for it: open, except a done milestone (see
    /// <see cref="TreeExpansion"/>). Taken from the model on every <see cref="Refresh"/>, not live:
    /// the model is shared and changed in place (a milestone's Done follows its tasks before the
    /// change event arrives), so the value stays what the tree last showed until the node is told.
    /// </summary>
    public bool DefaultExpanded { get; private set; } = true;

    /// <summary>The model's current default (see <see cref="DefaultExpanded"/>).</summary>
    protected virtual bool ComputeDefaultExpanded() => true;

    /// <summary>Projects and lists always; a folder or milestone only while it holds something (see <see cref="TreeExpansion"/>).</summary>
    bool IExpandableNode.CanRecordCollapsed => Children.Count > 0 || Kind is TreeNodeKind.Project or TreeNodeKind.List or TreeNodeKind.Archive;

    /// <summary>Tree path used for persistence and links: <c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c> or <c>Project/List/Recipes/Sweet</c> (a folder).</summary>
    public abstract string Path { get; }

    /// <summary>Folder shown by "Open folder in Explorer".</summary>
    public abstract string FolderPath { get; }

    public abstract string Tooltip { get; }

    public virtual bool CanRename => true;

    public virtual bool CanDelete => true;

    // The tree has a single template for every kind of node (a template per kind with a selector
    // crashes WinUI when a recycled container meets another kind, microsoft-ui-xaml #9189), so the
    // template binds these and shows or hides its parts by them.

    public bool IsProject => Kind == TreeNodeKind.Project;

    public bool IsList => Kind == TreeNodeKind.List;

    public bool IsItem => Kind == TreeNodeKind.Item;

    public bool IsFolder => Kind == TreeNodeKind.Folder;

    public bool IsNewItem => Kind == TreeNodeKind.NewItem;

    /// <summary>An archived project: its menu offers "Unarchive" and nothing that changes it.</summary>
    public bool IsArchivedProject => Kind == TreeNodeKind.ArchivedProject;

    /// <summary>Rename and Delete in the context menu: not for the "+ New item" row and the archive.</summary>
    public bool HasEditActions => Kind is not (TreeNodeKind.NewItem or TreeNodeKind.Archive or TreeNodeKind.ArchivedProject);

    /// <summary>"Open folder in Explorer": every node with a folder of its own.</summary>
    public bool CanOpenFolder => Kind is not (TreeNodeKind.NewItem or TreeNodeKind.Archive);

    /// <summary>"Archive project": projects other than the default one.</summary>
    public virtual bool CanArchive => false;

    /// <summary>Folders, items, archived projects and the "+ New item" row draw their icon in the secondary colour; projects and lists in the text colour.</summary>
    public bool HasSecondaryIcon => Kind is TreeNodeKind.Folder or TreeNodeKind.Item or TreeNodeKind.NewItem or TreeNodeKind.ArchivedProject;

    /// <summary>The row can be picked up for drag and drop (everything but the "+ New item" row).</summary>
    public virtual bool CanDrag => true;

    /// <summary>"Open" in the context menu: folders, items and the archive have a page.</summary>
    public bool CanOpen => Kind is TreeNodeKind.Folder or TreeNodeKind.Item or TreeNodeKind.Archive or TreeNodeKind.ArchivedProject;

    /// <summary>"New item" in the context menu (see <see cref="NewItemText"/>): lists, folders and the "+ New item" row.</summary>
    public bool CanAddItem => Kind is TreeNodeKind.List or TreeNodeKind.Folder or TreeNodeKind.NewItem;

    /// <summary>Text of the "New item" entry: "New issue", "New note", ...</summary>
    public virtual string NewItemText => "New item";

    /// <summary>True when items can be nested under this node: a milestone.</summary>
    public virtual bool CanHoldItems => false;

    /// <summary>"New task inside": the context-menu entry that creates a child (milestones only).</summary>
    public virtual string NewChildText => "";

    /// <summary>True when the node can hold folders: a notes list or a folder.</summary>
    public virtual bool CanHoldFolders => false;

    /// <summary>"New list ▸" of a project node; null elsewhere.</summary>
    public virtual ICommand? CreateListCommand => null;

    /// <summary>The tags shown as chips after the name (items only).</summary>
    public virtual IReadOnlyList<string> Tags => [];

    public virtual bool HasTags => false;

    /// <summary>True for issue and task nodes: their context menu has "Show history".</summary>
    public virtual bool HasHistory => false;

    /// <summary>"#12" at the right of an item's row (empty elsewhere, and for an item without a title).</summary>
    public virtual string IdText => "";

    public bool HasIdText => IdText.Length > 0;

    /// <summary>Explains <see cref="IdText"/>: given by Organizer, cannot be changed.</summary>
    public virtual string IdToolTip => "";

    /// <summary>Text of the Explorer entry: a node's folder opens, an item's file is shown.</summary>
    public virtual string ExplorerText => "Open folder in Explorer";

    /// <summary>Re-reads <see cref="Name"/>, <see cref="Glyph"/> and the derived properties from the model.</summary>
    public virtual void Refresh()
    {
        OnPropertyChanged(nameof(Path));
        OnPropertyChanged(nameof(FolderPath));
        OnPropertyChanged(nameof(Tooltip));

        bool current = ComputeDefaultExpanded();
        bool flipped = _refreshed && current != DefaultExpanded;
        _refreshed = true;
        DefaultExpanded = current;
        if (flipped)
        {
            Owner.OnNodeDefaultExpansionChanged(this);
        }
    }

    public IEnumerable<TreeNodeViewModel> Ancestors()
    {
        for (TreeNodeViewModel? node = Parent; node is not null; node = node.Parent)
        {
            yield return node;
        }
    }

    public IEnumerable<TreeNodeViewModel> Descendants()
    {
        foreach (TreeNodeViewModel child in Children)
        {
            yield return child;
            foreach (TreeNodeViewModel grandChild in child.Descendants())
            {
                yield return grandChild;
            }
        }
    }

    public bool IsAncestorOf(TreeNodeViewModel node) => node.Ancestors().Contains(this);

    public void BeginEdit()
    {
        if (!CanRename)
        {
            return;
        }

        EditText = Name;
        IsEditing = true;
    }

    public void CancelEdit()
    {
        IsEditing = false;
        EditText = Name;
    }

    /// <summary>Ends inline editing and asks the owner to apply the new name when it changed.</summary>
    public Task CommitEditAsync()
    {
        if (!IsEditing)
        {
            return Task.CompletedTask;
        }

        IsEditing = false;
        string newName = EditText.Trim();
        return newName.Length == 0 || newName == Name ? Task.CompletedTask : Owner.RenameNodeAsync(this, newName);
    }

    partial void OnIsExpandedChanged(bool value) => Owner.OnNodeExpansionChanged(this);

    public override string ToString() => $"{Kind} {Path}";
}
