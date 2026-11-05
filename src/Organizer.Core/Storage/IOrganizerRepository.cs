using Organizer.Core.History;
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
    /// <summary><see cref="RepositoryChangedEventArgs.Folder"/> was created in <see cref="RepositoryChangedEventArgs.List"/>.</summary>
    FolderAdded,
    FolderRenamed,
    /// <summary><see cref="RepositoryChangedEventArgs.Folder"/> now sits under <see cref="RepositoryChangedEventArgs.Folder"/>'s parent; it came from <see cref="RepositoryChangedEventArgs.PreviousFolder"/> (null = the top level).</summary>
    FolderMoved,
    /// <summary><see cref="RepositoryChangedEventArgs.Folder"/> was deleted with everything in it.</summary>
    FolderRemoved,
    /// <summary>The description of <see cref="RepositoryChangedEventArgs.Folder"/> changed.</summary>
    FolderChanged,
    /// <summary>
    /// A project or list subtree was reloaded from disk after an external change; consumers should
    /// rebuild that node. <see cref="RepositoryChangedEventArgs.List"/> is null when the whole
    /// project was reloaded. Unchanged items keep their instances.
    /// </summary>
    StructureChanged,
    /// <summary>
    /// <see cref="IOrganizerStore.UnreadableFiles"/> changed without any other change to report: an
    /// item file changed on disk and could not be read (its item, if any, keeps its last good state
    /// and is <see cref="RepositoryChangedEventArgs.Item"/>), or a broken file was fixed back to what
    /// its item already holds.
    /// </summary>
    UnreadableFilesChanged,
    /// <summary>
    /// <see cref="IOrganizerRepository.ArchivedProjects"/> changed: <see cref="RepositoryChangedEventArgs.Project"/>
    /// was archived (it follows its <see cref="ProjectRemoved"/>) or unarchived (it follows its
    /// <see cref="ProjectAdded"/>, with the loaded instance).
    /// </summary>
    ArchivedProjectsChanged,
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

    /// <summary>For the folder kinds: the folder involved.</summary>
    public NoteFolder? Folder { get; init; }

    /// <summary>For <see cref="ChangeKind.FolderMoved"/>: the parent folder it came from (null = the top level of the list).</summary>
    public NoteFolder? PreviousFolder { get; init; }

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

    /// <summary>
    /// True for an <see cref="ChangeKind.ItemChanged"/> the repository made on its own: a milestone
    /// whose Done followed its tasks (see <see cref="MilestoneState"/>). Nothing but Done and Updated changed.
    /// </summary>
    public bool IsDerived { get; init; }

    public override string ToString() => $"{Kind} {Project?.Name}/{List?.Name}/{(Folder is null ? Item?.ToString() : Folder.RelativePath)}";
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

    /// <summary>
    /// The archived projects, most recently archived first: listed, not loaded, and not part of
    /// <see cref="Projects"/> (so neither the search nor the MCP server sees them).
    /// </summary>
    IReadOnlyList<ArchivedProject> ArchivedProjects { get; }

    bool IsLoaded { get; }

    event EventHandler<RepositoryChangedEventArgs>? Changed;

    /// <summary>Full (re)load from disk. Raises <see cref="ChangeKind.Reset"/>.</summary>
    Task LoadAsync(CancellationToken ct = default);

    Project? FindProject(string name);

    ItemList? FindList(Project project, string name);

    Item? FindItem(ItemList list, int id);

    /// <summary>
    /// Creates a project (or takes over a folder of that name that is no project yet, see
    /// <see cref="IOrganizerStore.CreateProjectAsync"/>). With <paramref name="standardLists"/> it
    /// also gets the <see cref="OrganizerRepository.StandardLists"/> it does not have yet, and <see cref="ChangeKind.ProjectAdded"/>
    /// is raised once with them in place. A list that cannot be created is logged and left out: the
    /// project exists either way.
    /// </summary>
    Task<Project> CreateProjectAsync(string name, bool standardLists = false, CancellationToken ct = default);

    Task RenameProjectAsync(Project project, string newName, CancellationToken ct = default);

    Task DeleteProjectAsync(Project project, CancellationToken ct = default);

    /// <summary>
    /// Puts a project away: it leaves <see cref="Projects"/> and joins <see cref="ArchivedProjects"/>;
    /// its folder stays. Raises <see cref="ChangeKind.ProjectRemoved"/>, then
    /// <see cref="ChangeKind.ArchivedProjectsChanged"/>. The default project cannot be archived.
    /// </summary>
    Task<ArchivedProject> ArchiveProjectAsync(Project project, CancellationToken ct = default);

    /// <summary>
    /// Loads an archived project back into <see cref="Projects"/>. Raises <see cref="ChangeKind.ProjectAdded"/>,
    /// then <see cref="ChangeKind.ArchivedProjectsChanged"/>.
    /// </summary>
    Task<Project> UnarchiveProjectAsync(ArchivedProject project, CancellationToken ct = default);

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

    /// <summary>The versions of an issue or task, newest first; see <see cref="IOrganizerStore.ReadHistoryAsync"/>.</summary>
    Task<IReadOnlyList<HistoryEntry>> ReadHistoryAsync(Item item, CancellationToken ct = default);

    /// <summary>
    /// Brings <paramref name="item"/> back to <paramref name="version"/> (one of its history
    /// entries): title, body, tags and the fields both kinds share (see <see cref="HistoryRestore"/>),
    /// saved as a new <see cref="HistoryKind.Restored"/> version. Raises <see cref="ChangeKind.ItemChanged"/>.
    /// </summary>
    Task RestoreVersionAsync(Item item, HistoryEntry version, CancellationToken ct = default);

    /// <summary>Default name for a new folder under <paramref name="parent"/>; see <see cref="IOrganizerStore.NextFolderName"/>.</summary>
    string NextFolderName(ItemList list, NoteFolder? parent);

    /// <summary>Creates a folder in a notes list. Raises <see cref="ChangeKind.FolderAdded"/>.</summary>
    Task<NoteFolder> CreateFolderAsync(ItemList list, NoteFolder? parent, string name, CancellationToken ct = default);

    Task RenameFolderAsync(NoteFolder folder, string newName, CancellationToken ct = default);

    /// <summary>Moves a folder under another folder of the same list (null = the top level). Raises <see cref="ChangeKind.FolderMoved"/>.</summary>
    Task MoveFolderAsync(NoteFolder folder, NoteFolder? target, CancellationToken ct = default);

    /// <summary>Deletes a folder with its notes and sub-folders. Raises <see cref="ChangeKind.FolderRemoved"/>.</summary>
    Task DeleteFolderAsync(NoteFolder folder, CancellationToken ct = default);

    /// <summary>Writes a folder's description. Raises <see cref="ChangeKind.FolderChanged"/>.</summary>
    Task SaveFolderAsync(NoteFolder folder, CancellationToken ct = default);

    /// <summary>
    /// Reconciles the in-memory model with disk for paths reported by the file watcher (see
    /// <see cref="DataFolderWatcher"/>). Paths are classified with <see cref="DataPath.Classify"/>;
    /// unknown ones are ignored. Raises one event per detected change with
    /// <see cref="RepositoryChangedEventArgs.IsExternal"/> set, or <see cref="ChangeKind.Reset"/>
    /// when the default project folder disappeared.
    /// </summary>
    Task SyncAsync(IReadOnlyCollection<string> changedPaths, CancellationToken ct = default);
}
