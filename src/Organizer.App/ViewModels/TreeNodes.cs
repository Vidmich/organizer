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
        var x = (ItemNodeVm)a;
        var y = (ItemNodeVm)b;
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

    /// <summary>Rebuilds the list nodes from the model, keeping expansion state of lists that still exist.</summary>
    public void Rebuild()
    {
        var expanded = Children.Where(c => c.IsExpanded).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
        Children.Clear();
        foreach (ItemList list in Model.Lists.OrderBy(l => l.Order).ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var node = new ListNodeVm(Owner, this, list);
            node.Rebuild();
            node.IsExpanded = expanded.Contains(node.Path);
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

    public override void Refresh()
    {
        Name = Model.Name;
        Glyph = TreeGlyphs.ForList(Model.Type);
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

        base.Refresh();
    }

    public ItemNodeVm? FindItem(Item item) =>
        Children.OfType<ItemNodeVm>().FirstOrDefault(n => ReferenceEquals(n.Model, item))
        ?? FindItem(item.Id);

    public ItemNodeVm? FindItem(int id) => Children.OfType<ItemNodeVm>().FirstOrDefault(n => n.Model.Id == id);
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
