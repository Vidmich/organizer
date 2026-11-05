using Microsoft.Extensions.Logging;
using Organizer.Core.History;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// The history of issues and tasks (see <see cref="ItemHistoryFile"/>): every create, save, move
/// and change picked up from disk adds an entry with the whole new version; notes have none. A
/// history that cannot be written is logged and never fails the change itself.
/// </summary>
public sealed partial class FileOrganizerStore
{
    /// <summary>Saves of one item from one source this close together are one entry (autosave while typing).</summary>
    public static readonly TimeSpan HistoryMergeWindow = TimeSpan.FromMinutes(2);

    public async Task<IReadOnlyList<HistoryEntry>> ReadHistoryAsync(Item item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.List is not { } list || !KeepsHistory(list))
        {
            return [];
        }

        string path = ItemHistoryFile.PathFor(list.Path, item.Id);
        PathGuard.EnsureUnder(RootPath, path);
        var entries = (await ItemHistoryFile.ReadAllAsync(path, ct).ConfigureAwait(false)).ToList();

        // The file may have changed while Organizer did not watch (or the item predates history):
        // its current state is shown as the newest version, and recorded by the next change.
        HistoryEntry? last = entries.Count == 0 ? null : entries[^1];
        Item? previous = last is null ? null : SafeToItem(last);
        if (previous is null || !HistoryDiff.SameContent(previous, item))
        {
            var (changes, body) = previous is null ? ([], false) : HistoryDiff.Compare(previous, item, list);
            entries.Add(new HistoryEntry(
                item.Updated,
                last is null ? HistorySource.Unknown : HistorySource.Outside,
                last is null ? HistoryKind.Recorded : HistoryKind.Edited,
                list.Type,
                changes,
                body,
                TextOf(item)) { IsUnrecorded = true });
        }

        entries.Reverse();
        return entries;
    }

    private static bool KeepsHistory(ItemList list) => list.Type is ListType.Issues or ListType.Tasks;

    private string TextOf(Item item) => FrontMatterSerializer.Write(_mapper.ToDocument(item));

    private Item? SafeToItem(HistoryEntry entry)
    {
        try
        {
            return entry.ToItem(_mapper);
        }
        catch (FrontMatterSerializer.FrontMatterFormatException)
        {
            return null;
        }
    }

    /// <summary>The item file as it is on disk now, parsed (null when missing or unreadable): the version before a save.</summary>
    private Item? ReadSavedVersion(ItemList list, string filePath)
    {
        try
        {
            return filePath.Length > 0 && File.Exists(filePath)
                ? _mapper.ToItem(FrontMatterSerializer.Parse(File.ReadAllText(filePath)), list.Type, filePath)
                : null;
        }
        catch (Exception ex) when (ex is FrontMatterSerializer.FrontMatterFormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds the entry for <paramref name="after"/>, the version just written. <paramref name="before"/>
    /// is the version it replaced; when the history does not end with it (the file changed unseen,
    /// or there is no history yet) that version is recorded first, so nothing is lost. An edit
    /// that changes nothing is not recorded; one shortly after an edit or creation from the same
    /// source is merged into it.
    /// </summary>
    private async Task RecordHistoryAsync(ItemList list, Item? before, Item after, HistoryKind kind, HistorySource source, IReadOnlyList<FieldChange>? changes = null, CancellationToken ct = default)
    {
        if (!KeepsHistory(list))
        {
            return;
        }

        string path = ItemHistoryFile.PathFor(list.Path, after.Id);
        try
        {
            PathGuard.EnsureUnder(RootPath, path);
            var last = ItemHistoryFile.ReadLast(path);
            Item? lastVersion = last is { } l ? SafeToItem(l.Entry) : null;
            DateTimeOffset now = Now();

            if (before is not null && (lastVersion is null || !HistoryDiff.SameContent(lastVersion, before)))
            {
                var (gapChanges, gapBody) = lastVersion is null ? ([], false) : HistoryDiff.Compare(lastVersion, before, list);
                var gap = new HistoryEntry(
                    before.Updated == default ? now : before.Updated,
                    last is null ? HistorySource.Unknown : HistorySource.Outside,
                    last is null ? HistoryKind.Recorded : HistoryKind.Edited,
                    list.Type,
                    gapChanges,
                    gapBody,
                    TextOf(before));
                await ItemHistoryFile.WriteAsync(path, gap, ct: ct).ConfigureAwait(false);
                last = null; // nothing to merge into: the gap entry is of its own
                lastVersion = before;
            }

            IReadOnlyList<FieldChange> fieldChanges;
            bool bodyChanged;
            if (changes is not null)
            {
                (fieldChanges, bodyChanged) = (changes, false);
            }
            else if (before is null)
            {
                (fieldChanges, bodyChanged) = ([], false);
            }
            else
            {
                (fieldChanges, bodyChanged) = HistoryDiff.Compare(before, after, list);
                if (kind == HistoryKind.Edited && fieldChanges.Count == 0 && !bodyChanged)
                {
                    return; // only the time or the order changed
                }
            }

            var entry = new HistoryEntry(now, source, kind, list.Type, fieldChanges, bodyChanged, TextOf(after));
            if (kind == HistoryKind.Edited && last is { } previous
                && previous.Entry.Source == source
                && previous.Entry.Kind is HistoryKind.Edited or HistoryKind.Created
                && now - previous.Entry.At <= HistoryMergeWindow)
            {
                entry = entry with
                {
                    Kind = previous.Entry.Kind,
                    Changes = HistoryDiff.Combine(previous.Entry.Changes, fieldChanges),
                    BodyChanged = previous.Entry.BodyChanged || bodyChanged,
                };
                await ItemHistoryFile.WriteAsync(path, entry, previous.Offset, ct).ConfigureAwait(false);
                return;
            }

            await ItemHistoryFile.WriteAsync(path, entry, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not write the history of #{Id} in '{List}'", after.Id, list);
        }
    }

    /// <summary>Takes the history of a moved item to its new list and number, and records the move.</summary>
    private async Task MoveHistoryAsync(Item item, ItemList from, Item moved, ItemList to, CancellationToken ct)
    {
        string source = ItemHistoryFile.PathFor(from.Path, item.Id);
        string target = ItemHistoryFile.PathFor(to.Path, moved.Id);
        try
        {
            PathGuard.EnsureUnder(RootPath, source);
            PathGuard.EnsureUnder(RootPath, target);
            ItemHistoryFile.Move(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not move the history of #{Id} from '{From}' to '{To}'", item.Id, from, to);
        }

        var changes = new[] { new FieldChange(HistoryDiff.List, $"{from.Project.Name}/{from.Name} #{item.Id}", $"{to.Project.Name}/{to.Name} #{moved.Id}") };
        Item? before = KeepsHistory(from) && from.Type == to.Type ? item : null; // a version of another kind is no "before" here
        await RecordHistoryAsync(to, before, moved, HistoryKind.Moved, HistoryContext.Source, changes, ct).ConfigureAwait(false);
    }

    /// <summary>Removes the history of a deleted item the way the item went (the Recycle Bin by default).</summary>
    private void DeleteHistory(ItemList list, int id)
    {
        string path = ItemHistoryFile.PathFor(list.Path, id);
        try
        {
            PathGuard.EnsureUnder(RootPath, path);
            if (File.Exists(path))
            {
                _deleter.DeleteFile(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not delete the history of #{Id} in '{List}'", id, list);
        }
    }
}
