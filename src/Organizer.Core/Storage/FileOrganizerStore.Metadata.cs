using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Organizer.Core.Markdown;
using Organizer.Core.Model;

namespace Organizer.Core.Storage;

/// <summary>
/// The metadata files (_project.md, _list.md, _folder.md): reading, with the project
/// index, and writing.
/// </summary>
public sealed partial class FileOrganizerStore
{
    // ---------------------------------------------------------------- metadata files

    /// <summary>
    /// Creates the default project when it is missing. A brand-new data folder also gets an empty
    /// <see cref="DefaultListName"/> list so the tree is not empty on first start; a pre-existing
    /// folder that only lacks its metadata is left as is (the user may have removed that list).
    /// </summary>
    private async Task EnsureDefaultProjectAsync(CancellationToken ct)
    {
        string path = Path.Combine(RootPath, Project.DefaultName);
        string metaPath = Path.Combine(path, Project.MetadataFileName);
        bool existed = Directory.Exists(path);
        if (existed && File.Exists(metaPath))
        {
            return;
        }

        SelfWrites.Mark(path);
        Directory.CreateDirectory(path);
        var project = new Project(Project.DefaultName, path) { IsDefault = true, Created = Now() };
        await WriteProjectMetadataAsync(project, new ProjectMetadata { IsDefault = true, Created = project.Created }, ct)
            .ConfigureAwait(false);

        if (!existed)
        {
            await CreateListAsync(project, DefaultListName, ListType.Notes, ct).ConfigureAwait(false);
        }
    }

    /// <summary>An index entry for a metadata file; <paramref name="more"/> fills the kind-specific fields.</summary>
    private static IndexedMetadata MetadataEntry(string description, DateTimeOffset created, Action<IndexedMetadata>? more)
    {
        var entry = new IndexedMetadata { Description = description };
        (entry.Created, entry.CreatedOffset) = IndexedTime.From(created);
        more?.Invoke(entry);
        return entry;
    }

    /// <summary>Reads <c>_project.md</c> (from <paramref name="index"/> when unchanged); null when it is missing or unreadable.</summary>
    private ProjectMetadata? ReadProjectMetadata(string metaPath, ProjectIndex? index)
    {
        var file = new FileInfo(metaPath);
        if (!file.Exists)
        {
            return null;
        }

        if (index?.TryGetMetadata(file, MetadataKind.Project) is { } cached)
        {
            return new ProjectMetadata { Description = cached.Description, Created = IndexedTime.To(cached.Created, cached.CreatedOffset), IsDefault = cached.IsDefault ?? false };
        }

        try
        {
            var meta = _mapper.ToProjectMetadata(FrontMatterSerializer.Parse(File.ReadAllText(metaPath)), Path.GetDirectoryName(metaPath));
            // The project keeps no extra fields, so the index can stand in for the file regardless of them.
            index?.RecordMetadata(file, MetadataKind.Project, MetadataEntry(meta.Description, meta.Created, e => e.IsDefault = meta.IsDefault));
            return meta;
        }
        catch (Exception ex) when (ex is FrontMatterSerializer.FrontMatterFormatException or IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Ignoring unreadable {File}", metaPath);
            return null;
        }
    }

    private Task WriteProjectMetadataAsync(Project project, ProjectMetadata meta, CancellationToken ct)
    {
        string path = Path.Combine(project.Path, Project.MetadataFileName);
        return WriteTextAsync(path, FrontMatterSerializer.Write(_mapper.ToDocument(meta)), ct);
    }

    /// <summary>
    /// Reads <c>_list.md</c> (from <paramref name="index"/> when unchanged; only a load may pass one,
    /// the rewrites need the extra fields the index does not keep); when it is missing, infers type
    /// from the folder name and nextId from the files.
    /// </summary>
    private ListMetadata ReadListMetadata(string listPath, ProjectIndex? index)
    {
        string metaPath = Path.Combine(listPath, ItemList.MetadataFileName);
        string folderName = Path.GetFileName(listPath);
        var file = new FileInfo(metaPath);
        if (file.Exists)
        {
            if (index?.TryGetMetadata(file, MetadataKind.List) is { } cached)
            {
                return new ListMetadata
                {
                    Description = cached.Description,
                    Created = IndexedTime.To(cached.Created, cached.CreatedOffset),
                    Type = EnumNames.TryParse(cached.Type, out ListType type) ? type : ItemMapper.InferListType(folderName),
                    NextId = cached.NextId ?? 1,
                    Order = cached.Order ?? 0,
                };
            }

            try
            {
                var meta = _mapper.ToListMetadata(FrontMatterSerializer.Parse(File.ReadAllText(metaPath)), folderName);
                index?.RecordMetadata(file, MetadataKind.List, MetadataEntry(meta.Description, meta.Created, e =>
                {
                    e.Type = EnumNames.ToName(meta.Type);
                    e.NextId = meta.NextId;
                    e.Order = meta.Order;
                }));
                return meta;
            }
            catch (Exception ex) when (ex is FrontMatterSerializer.FrontMatterFormatException or IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Ignoring unreadable {File}; inferring list metadata", metaPath);
            }
        }

        return new ListMetadata
        {
            Type = ItemMapper.InferListType(folderName),
            NextId = MaxItemIdOnDisk(listPath) + 1,
        };
    }

    private Task WriteListMetadataAsync(ItemList list, ListMetadata meta, CancellationToken ct)
    {
        string path = Path.Combine(list.Path, ItemList.MetadataFileName);
        return WriteTextAsync(path, FrontMatterSerializer.Write(_mapper.ToDocument(meta)), ct);
    }

    private static ListMetadata MetadataFor(ItemList list) => new()
    {
        Type = list.Type,
        NextId = list.NextId,
        Order = list.Order,
        Created = list.Created,
    };

    /// <summary>Reads <c>_folder.md</c> into the folder (from <paramref name="index"/> when unchanged; a folder with extra fields is always read).</summary>
    private void ReadFolderMetadataInto(NoteFolder folder, ProjectIndex? index)
    {
        string metaPath = Path.Combine(folder.Path, NoteFolder.MetadataFileName);
        FolderMetadata? meta = null;
        var file = new FileInfo(metaPath);
        if (file.Exists)
        {
            if (index?.TryGetMetadata(file, MetadataKind.Folder) is { } cached)
            {
                meta = new FolderMetadata { Description = cached.Description, Created = IndexedTime.To(cached.Created, cached.CreatedOffset) };
            }
            else
            {
                try
                {
                    meta = _mapper.ToFolderMetadata(FrontMatterSerializer.Parse(File.ReadAllText(metaPath)), folder.Path);
                    index?.RecordMetadata(file, MetadataKind.Folder, meta.ExtraFields.Count > 0 ? null : MetadataEntry(meta.Description, meta.Created, null));
                }
                catch (Exception ex) when (ex is FrontMatterSerializer.FrontMatterFormatException or IOException or UnauthorizedAccessException)
                {
                    _logger.LogError(ex, "Ignoring unreadable {File}", metaPath);
                }
            }
        }

        folder.Description = meta?.Description ?? "";
        folder.Created = meta?.Created ?? default;
        folder.ExtraFields.Clear();
        if (meta is not null)
        {
            foreach (var kv in meta.ExtraFields)
            {
                folder.ExtraFields[kv.Key] = kv.Value;
            }
        }
    }

    private Task WriteFolderMetadataAsync(NoteFolder folder, CancellationToken ct)
    {
        var meta = new FolderMetadata { Created = folder.Created, Description = folder.Description };
        foreach (var kv in folder.ExtraFields)
        {
            meta.ExtraFields[kv.Key] = kv.Value;
        }

        string path = Path.Combine(folder.Path, NoteFolder.MetadataFileName);
        return WriteTextAsync(path, FrontMatterSerializer.Write(_mapper.ToDocument(meta)), ct);
    }
}
