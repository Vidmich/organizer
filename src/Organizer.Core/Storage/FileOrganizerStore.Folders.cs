using System.Collections.Concurrent;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// Note folders: creating, renaming, moving and deleting the sub-folders of a notes list.
/// </summary>
public sealed partial class FileOrganizerStore
{
    // ---------------------------------------------------------------- folders

    public string NextFolderName(ItemList list, NoteFolder? parent)
    {
        ArgumentNullException.ThrowIfNull(list);
        IList<NoteFolder> level = parent?.Folders ?? list.Folders;
        string parentPath = parent?.Path ?? list.Path;
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? "New folder" : $"New folder {n}";
            bool taken = level.Any(f => f.Name.Equals(candidate, PathGuard.PathComparison))
                || Directory.Exists(PathGuard.Combine(parentPath, candidate));
            if (!taken)
            {
                return candidate;
            }
        }
    }

    public async Task<NoteFolder> CreateFolderAsync(ItemList list, NoteFolder? parent, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        RequireFolderList(list, parent);
        string folderName = ToFolderName(name);
        IList<NoteFolder> level = parent?.Folders ?? list.Folders;
        string path = PathGuard.Combine(parent?.Path ?? list.Path, folderName);
        if (Directory.Exists(path) || level.Any(f => f.Name.Equals(folderName, PathGuard.PathComparison)))
        {
            throw new InvalidOperationException($"A folder named '{folderName}' already exists in '{(parent is null ? list.ToString() : parent.ToString())}'.");
        }

        var folder = new NoteFolder(list, parent, folderName, path) { Created = Now() };
        SelfWrites.Mark(path);
        Directory.CreateDirectory(path);
        await WriteFolderMetadataAsync(folder, ct).ConfigureAwait(false);
        level.Add(folder);
        SortFolders(level);
        return folder;
    }

    public Task RenameFolderAsync(NoteFolder folder, string newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string folderName = ToFolderName(newName);
        if (folderName.Equals(folder.Name, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        IList<NoteFolder> level = folder.Parent?.Folders ?? folder.List.Folders;
        string newPath = PathGuard.Combine(folder.Parent?.Path ?? folder.List.Path, folderName);
        bool caseOnly = folderName.Equals(folder.Name, PathGuard.PathComparison);
        if (!caseOnly && (Directory.Exists(newPath) || level.Any(f => !ReferenceEquals(f, folder) && f.Name.Equals(folderName, PathGuard.PathComparison))))
        {
            throw new InvalidOperationException($"A folder named '{folderName}' already exists next to '{folder.Name}'.");
        }

        MoveDirectory(folder.Path, newPath);
        folder.Name = folderName;
        Rebase(folder, newPath);
        SortFolders(level);
        return Task.CompletedTask;
    }

    public Task MoveFolderAsync(NoteFolder folder, NoteFolder? target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (ReferenceEquals(folder.Parent, target))
        {
            return Task.CompletedTask;
        }

        if (target is not null)
        {
            if (!ReferenceEquals(target.List, folder.List))
            {
                throw new InvalidOperationException("A folder cannot be moved to another list.");
            }

            if (target.IsOrIsUnder(folder))
            {
                throw new InvalidOperationException($"Cannot move folder '{folder.Name}' into itself.");
            }
        }

        IList<NoteFolder> level = target?.Folders ?? folder.List.Folders;
        string newPath = PathGuard.Combine(target?.Path ?? folder.List.Path, folder.Name);
        if (Directory.Exists(newPath) || level.Any(f => f.Name.Equals(folder.Name, PathGuard.PathComparison)))
        {
            throw new InvalidOperationException($"A folder named '{folder.Name}' already exists in '{(target is null ? folder.List.ToString() : target.ToString())}'.");
        }

        MoveDirectory(folder.Path, newPath);
        (folder.Parent?.Folders ?? folder.List.Folders).Remove(folder);
        folder.Parent = target;
        Rebase(folder, newPath);
        level.Add(folder);
        SortFolders(level);
        return Task.CompletedTask;
    }

    public Task DeleteFolderAsync(NoteFolder folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        PathGuard.EnsureUnder(RootPath, folder.Path);
        SelfWrites.Mark(folder.Path);
        if (Directory.Exists(folder.Path))
        {
            _deleter.DeleteDirectory(folder.Path);
        }

        RemoveFolder(folder);
        return Task.CompletedTask;
    }

    public Task SaveFolderAsync(NoteFolder folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Directory.CreateDirectory(folder.Path);
        return WriteFolderMetadataAsync(folder, ct);
    }

    private static void RequireFolderList(ItemList list, NoteFolder? parent)
    {
        if (list.Type != ListType.Notes)
        {
            throw new InvalidOperationException($"List '{list}' holds {list.Type.ToString().ToLowerInvariant()}; only note lists have folders.");
        }

        if (parent is not null && !ReferenceEquals(parent.List, list))
        {
            throw new ArgumentException($"Folder '{parent}' does not belong to list '{list}'.", nameof(parent));
        }
    }

    /// <summary>Takes a folder (with everything below it) out of the model: its items are detached, it leaves its parent's collection.</summary>
    private static void RemoveFolder(NoteFolder folder)
    {
        foreach (Item item in folder.AllItems().ToList())
        {
            Detach(item);
        }

        (folder.Parent?.Folders ?? folder.List.Folders).Remove(folder);
    }

    private static void SortFolders(IList<NoteFolder> level)
    {
        var sorted = level.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        level.Clear();
        foreach (NoteFolder f in sorted)
        {
            level.Add(f);
        }
    }
}
