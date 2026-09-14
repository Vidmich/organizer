using System.Collections.ObjectModel;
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
}

/// <summary>
/// One row of the navigation tree. Nodes wrap a Core model object, expose what the template
/// binds to (<see cref="Name"/>, <see cref="Glyph"/>, <see cref="Children"/>) and carry the
/// inline-rename state. Commands live on <see cref="Owner"/> and take the node as parameter.
/// </summary>
public abstract partial class TreeNodeViewModel : ObservableObject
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

    /// <summary>Tree path used for persistence and links: <c>Project</c>, <c>Project/List</c>, <c>Project/List/12</c> or <c>Project/List/Recipes/Sweet</c> (a folder).</summary>
    public abstract string Path { get; }

    /// <summary>Folder shown by "Open folder in Explorer".</summary>
    public abstract string FolderPath { get; }

    public abstract string Tooltip { get; }

    public virtual bool CanRename => true;

    public virtual bool CanDelete => true;

    public bool IsProject => Kind == TreeNodeKind.Project;

    public bool IsList => Kind == TreeNodeKind.List;

    public bool IsItem => Kind == TreeNodeKind.Item;

    public bool IsFolder => Kind == TreeNodeKind.Folder;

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
