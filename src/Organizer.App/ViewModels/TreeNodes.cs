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

    /// <summary>Number of item nodes (the placeholder does not count).</summary>
    public int ItemCount => Children.Count(c => c is ItemNodeVm);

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

    /// <summary>Rebuilds the item nodes from the model.</summary>
    public void Rebuild()
    {
        Children.Clear();
        foreach (Item item in Model.Items.OrderBy(i => i.Order).ThenBy(i => i.Id))
        {
            Children.Add(new ItemNodeVm(Owner, this, item));
        }

        Refresh();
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
        Children.OfType<ItemNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, item))
        ?? FindItem(item.Id);

    public ItemNodeVm? FindItem(int id) => Children.OfType<ItemNodeVm>().FirstOrDefault(n => n.Model.Id == id);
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

public sealed class ItemNodeVm : TreeNodeViewModel
{
    private Item _model;

    public ItemNodeVm(MainViewModel owner, ListNodeVm parent, Item model)
        : base(owner, parent)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        List = parent;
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
        Glyph = TreeGlyphs.ForItem(Model);
        OnPropertyChanged(nameof(FilePath));
        OnPropertyChanged(nameof(Link));
        base.Refresh();
    }
}
