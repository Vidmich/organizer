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
    /// <summary><see cref="RepositoryChangedEventArgs.List"/> now belongs to <see cref="RepositoryChangedEventArgs.Project"/>; it came from <see cref="RepositoryChangedEventArgs.PreviousProject"/>. Item instances and ids are unchanged.</summary>
    ListMoved,
    ListsReordered,
    ItemAdded,
    ItemChanged,
    ItemRemoved,
    /// <summary><see cref="RepositoryChangedEventArgs.Item"/> is the new item, <see cref="RepositoryChangedEventArgs.PreviousItem"/> the detached original.</summary>
    ItemMoved,
    ItemsReordered,
    /// <summary>
    /// A project or list subtree was reloaded from disk after an external change; consumers should
    /// rebuild that node. <see cref="RepositoryChangedEventArgs.List"/> is null when the whole
    /// project was reloaded. Unchanged items keep their instances.
    /// </summary>
    StructureChanged,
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

    /// <summary>
    /// For <see cref="ChangeKind.ItemMoved"/>: the original item (already detached). For an external
    /// <see cref="ChangeKind.ItemChanged"/>: the instance that was replaced (still attached, see
    /// <see cref="IOrganizerStore.ReloadItemAsync"/>).
    /// </summary>
    public Item? PreviousItem { get; init; }

    /// <summary>For <see cref="ChangeKind.ItemMoved"/>: the list the item came from.</summary>
    public ItemList? PreviousList { get; init; }

    /// <summary>For <see cref="ChangeKind.ListMoved"/>: the project the list came from.</summary>
    public Project? PreviousProject { get; init; }

    /// <summary>For renames: the name before the change.</summary>
    public string? PreviousName { get; init; }

    /// <summary>True when the change was detected on disk (file watcher) rather than made through this repository.</summary>
    public bool IsExternal { get; init; }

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

    /// <summary>Default name for a new list of <paramref name="type"/> in <paramref name="project"/>; see <see cref="IOrganizerStore.NextListName"/>.</summary>
    string NextListName(Project project, ListType type);

    Task<ItemList> CreateListAsync(Project project, string name, ListType type, CancellationToken ct = default);

    Task RenameListAsync(ItemList list, string newName, CancellationToken ct = default);

    Task DeleteListAsync(ItemList list, CancellationToken ct = default);

    /// <summary>Moves a list (folder) to another project. Raises <see cref="ChangeKind.ListMoved"/>.</summary>
    Task MoveListAsync(ItemList list, Project target, CancellationToken ct = default);

    /// <summary>Sets the manual order of a project's lists. Raises <see cref="ChangeKind.ListsReordered"/>.</summary>
    Task ReorderListsAsync(Project project, IReadOnlyList<ItemList> newOrder, CancellationToken ct = default);

    Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default);

    Task SaveItemAsync(Item item, CancellationToken ct = default);

    Task DeleteItemAsync(Item item, CancellationToken ct = default);

    Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default);

    Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default);

    /// <summary>
    /// Reconciles the in-memory model with disk for paths reported by the file watcher (see
    /// <see cref="DataFolderWatcher"/>). Paths are classified with <see cref="DataPath.Classify"/>;
    /// unknown ones are ignored. Raises one event per detected change with
    /// <see cref="RepositoryChangedEventArgs.IsExternal"/> set, or <see cref="ChangeKind.Reset"/>
    /// when the default project folder disappeared.
    /// </summary>
    Task SyncAsync(IReadOnlyCollection<string> changedPaths, CancellationToken ct = default);
}
