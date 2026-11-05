using System.Collections.Concurrent;
using Organizer.Core.History;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// Reloading after external changes: one item, a list or a project read again from disk
/// and reconciled with the objects in memory.
/// </summary>
public sealed partial class FileOrganizerStore
{
    // ---------------------------------------------------------------- reloading after external changes

    public async Task<bool> ReloadProjectAsync(Project project, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        PathGuard.EnsureUnder(RootPath, project.Path);
        string? actual = ActualPath(project.Path);
        if (actual is null)
        {
            return false;
        }

        if (!actual.Equals(project.Path, StringComparison.Ordinal))
        {
            project.Name = Path.GetFileName(actual);
            Rebase(project, actual);
        }

        var meta = ReadProjectMetadata(Path.Combine(actual, Project.MetadataFileName), index: null);
        project.Description = meta?.Description ?? "";
        project.Created = meta?.Created ?? default;
        project.IsDefault = (meta?.IsDefault ?? false) || project.Name.Equals(Project.DefaultName, PathGuard.PathComparison);

        var seen = new HashSet<string>(PathGuard.PathComparer);
        foreach (string dir in Directory.EnumerateDirectories(actual))
        {
            ct.ThrowIfCancellationRequested();
            if (IsIgnoredFolder(dir))
            {
                continue;
            }

            seen.Add(dir);
            var existing = project.Lists.FirstOrDefault(l => l.Path.Equals(dir, PathGuard.PathComparison));
            if (existing is null)
            {
                await LoadListAsync(project, dir, ct).ConfigureAwait(false);
            }
            else
            {
                await ReloadListAsync(existing, ct).ConfigureAwait(false);
            }
        }

        foreach (var gone in project.Lists.Where(l => !seen.Contains(l.Path)).ToList())
        {
            RemoveList(gone);
        }

        SortLists(project);
        return true;
    }

    public async Task<ItemList?> ReloadListAsync(ItemList list, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        PathGuard.EnsureUnder(RootPath, list.Path);
        string? actual = ActualPath(list.Path);
        if (actual is null)
        {
            RemoveList(list);
            return null;
        }

        var meta = ReadListMetadata(actual, index: null);
        if (meta.Type != list.Type)
        {
            // The type is immutable and the items are of another class: rebuild the list from scratch.
            RemoveList(list);
            return await LoadListAsync(list.Project, actual, ct).ConfigureAwait(false);
        }

        if (!actual.Equals(list.Path, StringComparison.Ordinal))
        {
            list.Name = Path.GetFileName(actual);
            Rebase(list, actual);
        }

        list.NextId = meta.NextId;
        list.Order = meta.Order;
        list.Created = meta.Created;

        if (list.Type == ListType.Notes)
        {
            await ReloadFoldersAsync(list, null, actual, ct).ConfigureAwait(false);
        }

        var seen = new HashSet<string>(PathGuard.PathComparer);
        foreach (string file in ItemFiles(list).Select(f => f.FullName).ToList())
        {
            ct.ThrowIfCancellationRequested();
            seen.Add(file);
            await ReloadItemCoreAsync(list, file, ct).ConfigureAwait(false);
        }

        foreach (var gone in list.Items.Where(i => !seen.Contains(i.FilePath)).ToList())
        {
            Detach(gone);
        }

        list.NextId = Math.Max(list.NextId, MaxItemId(list) + 1);
        SortItems(list);
        return list;
    }

    /// <summary>
    /// Brings the folders under <paramref name="parent"/> (null = the list's top level) in step with
    /// the directories in <paramref name="dirPath"/>: new directories get folders, vanished folders
    /// are removed with their items, the rest keep their instances (name casing and metadata re-read).
    /// </summary>
    private async Task ReloadFoldersAsync(ItemList list, NoteFolder? parent, string dirPath, CancellationToken ct)
    {
        IList<NoteFolder> level = parent?.Folders ?? list.Folders;
        var seen = new HashSet<NoteFolder>(ReferenceEqualityComparer.Instance);
        foreach (string dir in Directory.EnumerateDirectories(dirPath))
        {
            ct.ThrowIfCancellationRequested();
            if (IsIgnoredFolder(dir))
            {
                continue;
            }

            NoteFolder? existing = level.FirstOrDefault(f => f.Path.Equals(dir, PathGuard.PathComparison));
            if (existing is null)
            {
                existing = await LoadFolderAsync(list, parent, dir, index: null, ct).ConfigureAwait(false);
            }
            else
            {
                if (!existing.Path.Equals(dir, StringComparison.Ordinal))
                {
                    existing.Name = Path.GetFileName(dir);
                    Rebase(existing, dir);
                }

                ReadFolderMetadataInto(existing, index: null);
                await ReloadFoldersAsync(list, existing, dir, ct).ConfigureAwait(false);
            }

            seen.Add(existing);
        }

        foreach (NoteFolder gone in level.Where(f => !seen.Contains(f)).ToList())
        {
            RemoveFolder(gone);
        }

        SortFolders(level);
    }

    public async Task<ItemReload> ReloadItemAsync(ItemList list, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        filePath = PathGuard.EnsureUnder(list.Path, PathGuard.Normalize(filePath));
        var result = await ReloadItemCoreAsync(list, filePath, ct).ConfigureAwait(false);
        if (result.Kind is ItemReloadKind.Added or ItemReloadKind.Changed)
        {
            list.NextId = Math.Max(list.NextId, MaxItemId(list) + 1);
            SortItems(list);
        }

        return result;
    }

    /// <summary>
    /// A file written by hand may have no <c>created</c> / <c>updated</c> (or an unreadable one): take
    /// them from the file system rather than showing (and sorting by) year 1. The file is not
    /// rewritten; the next save writes the times. Created is the earlier of the file's creation and
    /// last-write time (a copied file is "created" when copied); updated is the last write, never
    /// before created.
    /// </summary>
    private static void FillMissingTimes(Item item, MarkdownDocument doc, FileInfo file)
    {
        DateTime createdLocal = file.CreationTime < file.LastWriteTime ? file.CreationTime : file.LastWriteTime;
        var written = new DateTimeOffset(file.LastWriteTime);
        if (item.Created == default)
        {
            item.Created = new DateTimeOffset(createdLocal);
        }

        if (item.Updated == default || !doc.FrontMatter.ContainsKey(FrontMatterKeys.Updated))
        {
            item.Updated = written > item.Created ? written : item.Created;
        }
    }

    /// <summary>
    /// Reconciles one file with the list without re-sorting. A replaced instance keeps its
    /// <see cref="Item.List"/> and <see cref="Item.FilePath"/> so a caller still holding it (an open
    /// editor) can save it and thereby take the file back; a removed instance is detached.
    /// </summary>
    private async Task<ItemReload> ReloadItemCoreAsync(ItemList list, string filePath, CancellationToken ct)
    {
        var existing = list.Items.FirstOrDefault(i => i.FilePath.Equals(filePath, PathGuard.PathComparison));
        if (!File.Exists(filePath))
        {
            if (existing is null)
            {
                return ItemReload.Unchanged();
            }

            Detach(existing);
            return new ItemReload(ItemReloadKind.Removed, null, existing);
        }

        var fresh = await LoadItemAsync(list, filePath, ct).ConfigureAwait(false);
        if (fresh is null)
        {
            return new ItemReload(ItemReloadKind.Unreadable, existing, null);
        }

        // A file renamed on disk keeps its id: replace the item whose file went away instead of adding a twin.
        existing ??= list.Items.FirstOrDefault(i => i.Id == fresh.Id && !File.Exists(i.FilePath));
        if (existing is null)
        {
            list.Items.Add(fresh);
            if (!File.Exists(ItemHistoryFile.PathFor(list.Path, fresh.Id)))
            {
                await RecordHistoryAsync(list, null, fresh, HistoryKind.Created, HistorySource.Outside, ct: ct).ConfigureAwait(false);
            }

            return new ItemReload(ItemReloadKind.Added, fresh, null);
        }

        if (existing.FilePath.Equals(filePath, StringComparison.Ordinal) && SameContent(existing, fresh))
        {
            return ItemReload.Unchanged(existing);
        }

        list.Items[list.Items.IndexOf(existing)] = fresh;
        await RecordHistoryAsync(list, existing, fresh, HistoryKind.Edited, HistorySource.Outside, ct: ct).ConfigureAwait(false);
        return new ItemReload(ItemReloadKind.Changed, fresh, existing);
    }

    private bool SameContent(Item a, Item b) =>
        a.LineEnding.Equals(b.LineEnding, StringComparison.Ordinal)
        && FrontMatterSerializer.Write(_mapper.ToDocument(a)).Equals(FrontMatterSerializer.Write(_mapper.ToDocument(b)), StringComparison.Ordinal);

    private void RemoveList(ItemList list)
    {
        _listLocks.TryRemove(list.Path, out _);
        list.Project.Lists.Remove(list);
        foreach (var item in list.Items)
        {
            item.List = null;
        }
    }

    /// <summary>The path of an existing directory with the casing the file system reports, or null when it does not exist.</summary>
    private static string? ActualPath(string path)
    {
        if (!Directory.Exists(path))
        {
            return null;
        }

        string? parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return path;
        }

        string name = Path.GetFileName(path);
        foreach (string dir in Directory.EnumerateDirectories(parent))
        {
            if (Path.GetFileName(dir).Equals(name, PathGuard.PathComparison))
            {
                return dir;
            }
        }

        return path;
    }
}
