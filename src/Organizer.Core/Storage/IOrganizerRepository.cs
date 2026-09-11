using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>What changed in the repository.</summary>
public enum ChangeKind
{
    /// <summary>Everything was (re)loaded from disk; consumers should rebuild.</summary>
    Reset,
    ProjectAdded,
    ProjectRenamed,
    ProjectRemoved,
    ListAdded,
    ListRenamed,
    ListRemoved,
    ItemAdded,
    ItemChanged,
    ItemRemoved,
    /// <summary><see cref="RepositoryChangedEventArgs.Item"/> is the new item, <see cref="RepositoryChangedEventArgs.PreviousItem"/> the detached original.</summary>
    ItemMoved,
    ItemsReordered,
}

public sealed class RepositoryChangedEventArgs : EventArgs
{
    public RepositoryChangedEventArgs(ChangeKind kind, Project? project = null, ItemList? list = null, Item? item = null)
    {
        Kind = kind;
        Project = project;
        List = list;
        Item = item;
    }

    public ChangeKind Kind { get; }

    /// <summary>The project involved, or the parent project of the list/item.</summary>
    public Project? Project { get; }

    /// <summary>The list involved, or the (new) parent list of the item.</summary>
    public ItemList? List { get; }

    public Item? Item { get; }

    /// <summary>For <see cref="ChangeKind.ItemMoved"/>: the original item (already detached).</summary>
    public Item? PreviousItem { get; init; }

    /// <summary>For <see cref="ChangeKind.ItemMoved"/>: the list the item came from.</summary>
    public ItemList? PreviousList { get; init; }

    /// <summary>For renames: the name before the change.</summary>
    public string? PreviousName { get; init; }

    public override string ToString() => $"{Kind} {Project?.Name}/{List?.Name}/{Item}";
}

/// <summary>
/// In-memory view of the data folder shared by the UI and the MCP server. Owns the root
/// <see cref="Projects"/> collection, forwards mutations to the <see cref="Store"/> one at a time,
/// and raises <see cref="Changed"/> after each successful change (on the calling thread; UI code
/// marshals to its dispatcher).
/// </summary>
public interface IOrganizerRepository
{
    IOrganizerStore Store { get; }

    /// <summary>Snapshot of the projects, default project first.</summary>
    IReadOnlyList<Project> Projects { get; }

    /// <summary>The built-in "No project"; null before <see cref="LoadAsync"/>.</summary>
    Project? DefaultProject { get; }

    bool IsLoaded { get; }

    event EventHandler<RepositoryChangedEventArgs>? Changed;

    /// <summary>Full (re)load from disk. Raises <see cref="ChangeKind.Reset"/>.</summary>
    Task LoadAsync(CancellationToken ct = default);

    Project? FindProject(string name);

    ItemList? FindList(Project project, string name);

    Item? FindItem(ItemList list, int id);

    Task<Project> CreateProjectAsync(string name, CancellationToken ct = default);

    Task RenameProjectAsync(Project project, string newName, CancellationToken ct = default);

    Task DeleteProjectAsync(Project project, CancellationToken ct = default);

    Task<ItemList> CreateListAsync(Project project, string name, ListType type, CancellationToken ct = default);

    Task RenameListAsync(ItemList list, string newName, CancellationToken ct = default);

    Task DeleteListAsync(ItemList list, CancellationToken ct = default);

    Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default);

    Task SaveItemAsync(Item item, CancellationToken ct = default);

    Task DeleteItemAsync(Item item, CancellationToken ct = default);

    Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default);

    Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default);
}
