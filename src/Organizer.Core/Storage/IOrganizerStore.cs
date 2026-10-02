using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// Persistence for projects, lists and items. The store keeps the object graph it is handed
/// consistent with disk: create/delete/move operations add to and remove from the parent's
/// collection and fix up <see cref="Project.Path"/>, <see cref="ItemList.Path"/>,
/// <see cref="Item.FilePath"/> and <see cref="Item.List"/>. It does not own the root collection
/// and raises no events; that is <see cref="IOrganizerRepository"/>'s job.
/// </summary>
/// <summary>An item file the store left out because it could not be read, and why.</summary>
public sealed record UnreadableFile(string Path, string Reason);

public interface IOrganizerStore
{
    /// <summary>Absolute path of the data folder.</summary>
    string RootPath { get; }

    /// <summary>Paths written by this store, for the file watcher to ignore.</summary>
    SelfWriteTracker SelfWrites { get; }

    /// <summary>
    /// Item files that could not be read when they were last loaded and are left out of their list
    /// (broken front matter, no access), by path. A file drops out when it is read successfully or
    /// is gone.
    /// </summary>
    IReadOnlyList<UnreadableFile> UnreadableFiles => [];

    /// <summary>
    /// Reads the whole tree. Creates the root folder and the default project when missing.
    /// Projects come back default-first, then by name; lists by order then name; items by order then id.
    /// </summary>
    Task<IReadOnlyList<Project>> LoadAllAsync(CancellationToken ct = default);

    /// <summary>Reads one project folder (with lists and items). Null if the folder does not exist.</summary>
    Task<Project?> LoadProjectAsync(string projectPath, CancellationToken ct = default);

    /// <summary>Reads one list folder (with items) and attaches it to <paramref name="project"/>. Null if the folder does not exist.</summary>
    Task<ItemList?> LoadListAsync(Project project, string listPath, CancellationToken ct = default);

    /// <summary>Reads one item file for <paramref name="list"/> without adding it to the list. Null if missing or unreadable.</summary>
    Task<Item?> LoadItemAsync(ItemList list, string filePath, CancellationToken ct = default);

    Task<Project> CreateProjectAsync(string name, CancellationToken ct = default);

    Task RenameProjectAsync(Project project, string newName, CancellationToken ct = default);

    Task DeleteProjectAsync(Project project, CancellationToken ct = default);

    /// <summary>
    /// The name a new list of <paramref name="type"/> gets in <paramref name="project"/> when the
    /// user did not choose one: "Issues", "Tasks" or "Notes", or "Notes 2", "Notes 3", ... when
    /// that list (or a folder of that name) already exists.
    /// </summary>
    string NextListName(Project project, ListType type);

    Task<ItemList> CreateListAsync(Project project, string name, ListType type, CancellationToken ct = default);

    Task RenameListAsync(ItemList list, string newName, CancellationToken ct = default);

    Task DeleteListAsync(ItemList list, CancellationToken ct = default);

    /// <summary>Moves a list folder into another project; item ids are unchanged, the list goes to the end of the target's order.</summary>
    Task MoveListAsync(ItemList list, Project target, CancellationToken ct = default);

    /// <summary>Applies a new manual order of the lists of <paramref name="project"/>. Only <c>_list.md</c> files whose order changed are rewritten.</summary>
    Task ReorderListsAsync(Project project, IReadOnlyList<ItemList> newOrder, CancellationToken ct = default);

    /// <summary>
    /// Persists a new item built from <paramref name="template"/> (converted to the list's type if
    /// needed). Assigns the next id, appends it to the end of the list, stamps created/updated.
    /// </summary>
    Task<Item> CreateItemAsync(ItemList list, Item template, CancellationToken ct = default);

    /// <summary>Writes an existing item; renames the file when the title's slug changed; stamps updated.</summary>
    Task SaveItemAsync(Item item, CancellationToken ct = default);

    Task DeleteItemAsync(Item item, CancellationToken ct = default);

    /// <summary>Moves an item to another list under a new id, converting its type when the lists differ. Returns the new item.</summary>
    Task<Item> MoveItemAsync(Item item, ItemList target, CancellationToken ct = default);

    /// <summary>Applies a new manual order (see <see cref="ManualOrder"/>). Only items whose order actually changed are rewritten.</summary>
    Task ReorderAsync(ItemList list, IReadOnlyList<Item> newOrder, CancellationToken ct = default);

    // ---------------------------------------------------------------- folders of notes lists

    /// <summary>"New folder", or "New folder 2", ... when that name is taken under <paramref name="parent"/> (null = the list's top level).</summary>
    string NextFolderName(ItemList list, NoteFolder? parent);

    /// <summary>Creates a sub-folder (directory + <c>_folder.md</c>) under <paramref name="parent"/> or at the top level of a notes list.</summary>
    Task<NoteFolder> CreateFolderAsync(ItemList list, NoteFolder? parent, string name, CancellationToken ct = default);

    /// <summary>Renames the directory; the folder's items and sub-folders keep their instances.</summary>
    Task RenameFolderAsync(NoteFolder folder, string newName, CancellationToken ct = default);

    /// <summary>Moves the directory under <paramref name="target"/> (null = the top level) within the same list.</summary>
    Task MoveFolderAsync(NoteFolder folder, NoteFolder? target, CancellationToken ct = default);

    /// <summary>Deletes the directory with everything in it (Recycle Bin); the items inside are detached.</summary>
    Task DeleteFolderAsync(NoteFolder folder, CancellationToken ct = default);

    /// <summary>Writes <c>_folder.md</c> (description, created).</summary>
    Task SaveFolderAsync(NoteFolder folder, CancellationToken ct = default);

    // ---------------------------------------------------------------- reloading after external changes

    /// <summary>
    /// Re-reads a project folder into the same instance after it changed on disk: metadata, folder
    /// name casing, lists added/removed/reloaded. Unchanged items keep their instances. Returns
    /// false, leaving the instance untouched, when the folder no longer exists.
    /// </summary>
    Task<bool> ReloadProjectAsync(Project project, CancellationToken ct = default);

    /// <summary>
    /// Re-reads a list folder after it changed on disk. Returns the same instance updated in place;
    /// a new instance (the old one removed from the project) when the list type changed; or null
    /// (list removed from the project, items detached) when the folder no longer exists.
    /// </summary>
    Task<ItemList?> ReloadListAsync(ItemList list, CancellationToken ct = default);

    /// <summary>Reconciles one item file with <paramref name="list"/>: adds, replaces or removes the matching item.</summary>
    Task<ItemReload> ReloadItemAsync(ItemList list, string filePath, CancellationToken ct = default);
}
